using System.Linq.Expressions;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.ViewModels;

namespace Algara.Web.Services.Checkout;

public sealed class ProfileOrderQuery
{
    public const int PageSize = 20;
    public const int SearchLimit = 120;
    public string Search { get; }
    public string Filter { get; }
    public int RequestedPage { get; }
    private readonly string _needle;
    private readonly Expression<Func<OrderItem, bool>> _matches;

    public ProfileOrderQuery(string? search, string? filter, int page)
    {
        var term = search?.Trim() ?? string.Empty;
        Search = term.Length <= SearchLimit ? term : term[..(char.IsHighSurrogate(term[SearchLimit - 1]) ? SearchLimit - 1 : SearchLimit)];
        Filter = filter is "active" or "done" ? filter : "all";
        RequestedPage = Math.Max(1, page);
        _needle = Search.TrimStart('№', '#').TrimStart().ToUpperInvariant();

        // The same SQL predicate finds the order and promotes a matching line
        // into its two-line preview, even when it is the last item in the order.
        var needle = _needle;
        _matches = line => !line.IsService && (needle == "" ||
            (line.ProductName ?? line.Product.Name).ToUpper().Contains(needle) ||
            (line.VariantName ?? "").ToUpper().Contains(needle) ||
            (line.Sku != null && line.Sku.ToUpper().Contains(needle)) ||
            (line.Sku == null && line.Product.Sku.ToUpper().Contains(needle)));
    }

    public IQueryable<Order> SearchVisible(IQueryable<Order> visible) =>
        _needle.Length == 0 ? visible : visible.Where(o =>
            o.N.ToString().Contains(_needle) || o.OrderItems.AsQueryable().Any(_matches));

    public (int All, int Active, int Done, int PageCount, int Page) Pages(IReadOnlyDictionary<OrderStatus, int> counts)
    {
        var all = counts.Values.Sum();
        var done = counts.GetValueOrDefault(OrderStatus.Delivered) + counts.GetValueOrDefault(OrderStatus.Cancelled);
        var count = Filter switch { "active" => all - done, "done" => done, _ => all };
        var pageCount = Math.Max(1, (int)Math.Ceiling(count / (double)PageSize));
        return (all, all - done, done, pageCount, Math.Min(RequestedPage, pageCount));
    }

    public IQueryable<ProfileOrderRowViewModel> Rows(IQueryable<Order> matching, IQueryable<Partner> partners,
        int userN, int page)
    {
        if (Filter != "all")
        {
            var done = Filter == "done";
            matching = matching.Where(o => (o.Status == OrderStatus.Delivered || o.Status == OrderStatus.Cancelled) == done);
        }
        return matching.OrderByDescending(o => o.CreatedAt).ThenByDescending(o => o.N)
            .Skip((page - 1) * PageSize).Take(PageSize)
            .Select(o => new ProfileOrderRowViewModel
            {
                N = o.N, Status = o.Status, TotalAmount = o.TotalAmount + o.DebitedAmount - o.CreditedAmount, CreatedAt = o.CreatedAt, UpdatedAt = o.UpdatedAt,
                IsShared = o.UserN != userN,
                IsCustom = o.UserN == userN && o.InquiryN != null,
                SiteName = partners.Where(p => p.N == o.PartnerN && p.CompanyPartnerN != null)
                    .Select(p => p.SiteName).FirstOrDefault(),
                ItemCount = o.OrderItems.Where(i => !i.IsService).Sum(i => i.Quantity),
                LineCount = o.OrderItems.Count(i => !i.IsService),
                Lines = o.OrderItems.AsQueryable().Where(i => !i.IsService)
                    .OrderByDescending(_matches).ThenBy(i => i.N).Take(2)
                    .Select(i => new ProfileOrderLineViewModel
                    {
                        ProductN = i.ProductN, VariantN = i.VariantN, Quantity = i.Quantity,
                        ProductName = i.ProductName ?? i.Product.Name, VariantName = i.VariantName,
                        // The snapshot and catalogue SKU columns have different SQL collations.
                        // Keep them separate both here and in the search predicate.
                        SnapshotSku = i.Sku, CatalogSku = i.Sku == null ? i.Product.Sku : null
                    }).ToList()
            });
    }

    public static async Task<Dictionary<(int, int?), string>> ImagesAsync(ShopDbContext db,
        IEnumerable<(int ProductN, int? VariantN)> items, PathString pathBase, CancellationToken ct)
    {
        var keys = items.Distinct().ToArray();
        var products = await PublicProductImages.LoadAsync(db, keys.Select(k => k.ProductN).Distinct().ToArray(),
            keys.Where(k => k.VariantN.HasValue).Select(k => k.VariantN!.Value).Distinct().ToArray(), ct);
        var images = new Dictionary<(int, int?), string>();
        foreach (var key in keys)
        {
            if (!products.TryGetValue(key.ProductN, out var product)) continue;
            var variant = product.Variants.SingleOrDefault(v => v.N == key.VariantN);
            if (PublicProductImages.Resolve(product, variant, pathBase) is { } url) images.Add(key, url);
        }
        return images;
    }

    // Sharing covers the order's contents, status and price. Keep private
    // snapshots, delivery details and fabrication notes out of the shared model.
    public static Order SharedDetails(Order source) => new()
    {
        N = source.N, Status = source.Status, TotalAmount = source.TotalAmount,
        DebitedAmount = source.DebitedAmount, CreditedAmount = source.CreditedAmount,
        CreatedAt = source.CreatedAt, UpdatedAt = source.UpdatedAt,
        OrderItems = source.OrderItems.Select(i => new OrderItem
        {
            N = i.N, OrderN = i.OrderN, ProductN = i.ProductN, VariantN = i.VariantN,
            ProductName = i.ProductName ?? i.Product.Name, VariantName = i.VariantName,
            Sku = i.Sku ?? i.Product.Sku, IsService = i.IsService, ServiceRole = i.ServiceRole,
            Quantity = i.Quantity, UnitPrice = i.UnitPrice
        }).ToList()
    };
}
