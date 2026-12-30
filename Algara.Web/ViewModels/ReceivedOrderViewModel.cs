using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services;
using Algara.Web.Services.Checkout;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.ViewModels;

public sealed class ReceivedOrderViewModel
{
    private sealed record CatalogLinks(string Detail, string? Image, string? Swatch);
    private readonly Dictionary<OrderItem, CatalogLinks> _links = [];

    public Order Order { get; }
    public IReadOnlyList<OrderItem> Goods { get; }
    public IReadOnlyList<OrderItem> Services { get; }
    public int ItemCount { get; }
    public decimal GoodsTotal { get; }
    public bool ShowSeparateDelivery { get; }
    public ProfileOrderDelivery? Delivery { get; }
    public CustomerPaymentSummary? Payment { get; private init; }
    public CustomerExpiryNotice? Expiry { get; private init; }
    public string? OfferTerms { get; private init; }
    public string? OfferDescription { get; private init; }
    public ReceiptAccountState Account { get; set; }

    public string ImageUrlFor(OrderItem item) => _links.GetValueOrDefault(item)?.Image ?? string.Empty;
    public string? ProductUrlFor(OrderItem item) => _links.GetValueOrDefault(item)?.Detail;
    public string? SwatchUrlFor(OrderItem item) => _links.GetValueOrDefault(item)?.Swatch;

    // Pickup and older orders can omit the delivery line. Never add a
    // second fee or infer free delivery when the saved amounts disagree.
    public static bool ShouldShowSeparateDelivery(Order order, ProfileOrderDelivery? delivery) =>
        (order.DeliveryAmount > 0 || (order.DeliveryAmount == 0 && delivery != null))
        && !order.OrderItems.Any(i => i.IsService && OrderServiceLines.IsDelivery(i))
        && order.OrderItems.Sum(i => i.UnitPrice * i.Quantity) + order.DeliveryAmount == order.TotalAmount;

    public ReceivedOrderViewModel(Order order, IReadOnlyDictionary<int, Product> products, PathString pathBase)
    {
        Order = order;
        Delivery = ProfileOrderDelivery.Read(order.DeliverySnapshot);
        Goods = order.OrderItems.Where(i => !i.IsService).OrderBy(i => i.N).ToArray();
        Services = order.OrderItems.Where(i => i.IsService).OrderBy(OrderServiceLines.IsDelivery).ThenBy(i => i.N).ToArray();
        ItemCount = Goods.Sum(i => i.Quantity);
        GoodsTotal = Goods.Sum(i => i.UnitPrice * i.Quantity);
        ShowSeparateDelivery = ShouldShowSeparateDelivery(order, Delivery);

        // Only navigation and artwork come from today's public catalogue.
        foreach (var item in Goods)
        {
            if (!products.TryGetValue(item.ProductN, out var product) || product.N != item.ProductN ||
                !product.IsActive || product.IsStaffOnly || product.IsService) continue;

            var variant = product.Variants.SingleOrDefault(v => v.N == item.VariantN && product.IsSelectableVariant(v));
            var detail = $"{pathBase}/Product/Detail?n={product.N}";
            if (variant != null) detail += $"&variant={variant.N}";
            var color = variant?.Color;
            _links[item] = new CatalogLinks(detail, PublicProductImages.Resolve(product, variant, pathBase),
                LocalImage(color?.ImageUrl) ?? LocalImage(color?.Fabric?.ImageUrl));
        }

        string? LocalImage(string? source)
        {
            var url = StorefrontLink.Resolve(source, pathBase);
            return url?.StartsWith('/') == true ? url : null;
        }
    }

    // Called only for an order the visitor is allowed to see in full.
    public static async Task<ReceivedOrderViewModel> CreateAsync(ShopDbContext db, Order order, PathString pathBase, CancellationToken ct)
    {
        var goods = order.OrderItems.Where(i => !i.IsService);
        var products = await PublicProductImages.LoadAsync(db,
            goods.Select(i => i.ProductN).Distinct().ToArray(),
            goods.Where(i => i.VariantN.HasValue).Select(i => i.VariantN!.Value).Distinct().ToArray(), ct);
        var offer = order.InquiryN is int inquiryId && order.InquiryOfferN is int offerId
            ? await db.Set<InquiryOffer>().AsNoTracking()
                .Where(o => o.N == offerId && o.InquiryN == inquiryId)
                .Select(o => new { o.Terms, o.Description }).SingleOrDefaultAsync(ct)
            : null;
        var payment = await CustomerPaymentSummary.LoadAsync(db, order, ct);
        return new ReceivedOrderViewModel(order, products, pathBase)
        {
            Payment = payment,
            Expiry = await CustomerExpiryNotice.LoadAsync(db, order, payment, ct),
            OfferTerms = offer?.Terms,
            OfferDescription = offer?.Description
        };
    }
}
