using Algara.Data.Models;
using Algara.Data.Repositories;

namespace Algara.Web.Services.Cart;

public sealed class CartService(IProductRepository products, ICartStore store, TimeProvider clock, IStockReservationReader? reservations = null)
{
    public const int MaxLines = 30;
    public const int MaxQuantity = 99;

    public Task<CartSnapshot> GetAsync() => LoadAsync(store.Read());

    private async Task<CartSnapshot> LoadAsync(IReadOnlyList<CartEntry> entries)
    {
        if (!AccountCartStore.ValidIdentities(entries)) return new CartSnapshot();
        var lines = new List<CartLine>(entries.Count);
        var loaded = new Dictionary<int, Product?>();
        var now = clock.GetLocalNow().DateTime;
        foreach (var entry in entries)
        {
            if (!loaded.TryGetValue(entry.ProductN, out var product))
            {
                product = await products.GetByNAsync(entry.ProductN);
                loaded[entry.ProductN] = product;
            }
            lines.Add(await EvaluateAsync(entry, product, now));
        }
        return new CartSnapshot { Lines = lines };
    }

    public async Task<CartChangeResult> AddAsync(int productN, int? variantN, int quantity)
    {
        if (quantity is < 1 or > MaxQuantity) return new(CartLineIssue.InvalidQuantity);
        var entries = store.Read().ToList();
        var existing = entries.FindIndex(entry => entry.ProductN == productN && entry.VariantN == variantN);
        if (existing < 0 && entries.Count >= MaxLines) return new(CartLineIssue.LineLimit);
        var combinedQuantity = quantity + (existing < 0 ? 0 : entries[existing].Quantity);
        if (combinedQuantity > MaxQuantity) return new(CartLineIssue.InvalidQuantity);
        var entry = new CartEntry(productN, variantN, combinedQuantity);
        var line = await EvaluateAsync(entry, productN > 0 ? await products.GetByNAsync(productN) : null, clock.GetLocalNow().DateTime);
        if (line.Issue != CartLineIssue.None) return new(line.Issue);
        if (existing < 0) entries.Add(entry); else entries[existing] = entry;
        store.Write(entries);
        return new(CartLineIssue.None);
    }

    public async Task<CartChangeResult> UpdateAsync(int productN, int? variantN, int quantity)
    {
        if (quantity is < 1 or > MaxQuantity) return new(CartLineIssue.InvalidQuantity);
        var entries = store.Read().ToList();
        var existing = entries.FindIndex(entry => entry.ProductN == productN && entry.VariantN == variantN);
        if (existing < 0) return new(CartLineIssue.MissingLine);
        var entry = new CartEntry(productN, variantN, quantity);
        var line = await EvaluateAsync(entry, await products.GetByNAsync(productN), clock.GetLocalNow().DateTime);
        if (line.Issue != CartLineIssue.None) return new(line.Issue);
        entries[existing] = entry;
        store.Write(entries);
        return new(CartLineIssue.None);
    }

    public void Remove(int productN, int? variantN)
        => store.Write(store.Read().Where(entry => entry.ProductN != productN || entry.VariantN != variantN).ToList());

    public void Clear() => store.Write([]);

    public async Task<CartChangeResult> RestoreAsync(IReadOnlyList<CartEntry> removed, int position)
    {
        if (removed.Count > MaxLines) return new(CartLineIssue.LineLimit);
        if (removed.Count == 0 || !ProtectedCookieCartStore.IsValid(removed))
            return new(CartLineIssue.InvalidQuantity);

        // A replay, or adding the same variant in another tab, must not double its quantity.
        var current = store.Read().ToList();
        var existing = current.Select(item => (item.ProductN, item.VariantN)).ToHashSet();
        var missing = removed.Where(item => !existing.Contains((item.ProductN, item.VariantN))).ToList();
        if (missing.Count == 0) return new(CartLineIssue.None);
        if (missing.Count + current.Count > MaxLines) return new(CartLineIssue.LineLimit);

        // Recheck the whole batch against current prices and stock before one store write.
        var snapshot = await LoadAsync(missing);
        var invalid = snapshot.Lines.FirstOrDefault(line => line.Issue != CartLineIssue.None);
        if (invalid != null) return new(invalid.Issue);

        current.InsertRange(Math.Clamp(position, 0, current.Count), missing);
        store.Write(current);
        return new(CartLineIssue.None);
    }

    private async Task<CartLine> EvaluateAsync(CartEntry entry, Product? product, DateTime now)
    {
        var availability = reservations == null ? default : await reservations.ReadAsync(entry.ProductN, entry.VariantN);
        return Evaluate(entry, product, now, availability.Reserved, availability.WarehouseFree);
    }

    public static CartLine Evaluate(CartEntry entry, Product? product, DateTime now, int reserved = 0, int? warehouseFree = null)
    {
        CartLine Invalid(CartLineIssue issue) => new() { Entry = entry, Product = product, Issue = issue };
        if (entry.Quantity is < 1 or > MaxQuantity) return Invalid(CartLineIssue.InvalidQuantity);
        if (product == null || product.N != entry.ProductN) return Invalid(CartLineIssue.MissingProduct);
        if (!product.IsActive || product.IsStaffOnly || product.IsService) return Invalid(CartLineIssue.InactiveProduct);
        ProductVariant? variant = null;
        if (product.OptionKind == ProductOptionKind.None)
        {
            if (entry.VariantN.HasValue) return Invalid(CartLineIssue.InvalidVariant);
        }
        else
        {
            variant = product.GetSelectableVariants().SingleOrDefault(candidate => candidate.N == entry.VariantN);
            if (variant == null) return Invalid(CartLineIssue.InvalidVariant);
        }
        var price = variant == null ? product.GetDiscountedPrice(now) : product.GetVariantPrice(variant, now);
        if (price <= 0 || price > 99_999_999m) return Invalid(CartLineIssue.InvalidPrice);
        var catalog = variant == null ? product.StockQuantity : variant.StockQuantity;
        var stock = warehouseFree ?? (catalog.HasValue ? Math.Max(0, catalog.Value - reserved) : (int?)null);
        var availability = DeliveryPolicy.GetAvailability(stock is < 0 ? null : stock, product.OrderMode, entry.Quantity);
        var issue = availability switch
        {
            ProductAvailability.Inquiry => CartLineIssue.InquiryRequired,
            ProductAvailability.Unknown => CartLineIssue.UnknownStock,
            ProductAvailability.OutOfStock => CartLineIssue.InsufficientStock,
            ProductAvailability.InStock when stock < entry.Quantity => CartLineIssue.InsufficientStock,
            _ => CartLineIssue.None
        };
        return new CartLine
        {
            Entry = entry, Product = product, Variant = variant, UnitPrice = price,
            OriginalUnitPrice = product.GetActivePromotion(now) is { DiscountAmount: > 0 } promo
                ? price + promo.DiscountAmount : null,
            Availability = availability, Issue = issue,
            AvailableQuantity = issue == CartLineIssue.None ? Math.Min(entry.Quantity, stock.GetValueOrDefault()) : 0
        };
    }
}
