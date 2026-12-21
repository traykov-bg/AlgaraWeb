using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Shipping;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services;

public static class AdminOrderRead
{
    // Method is a JSON number. Older orders may have no snapshot at all.
    public static IQueryable<int> WithMethod(ShopDbContext db, DeliveryMethod method) =>
        db.Database.SqlQuery<int>($"""
            SELECT o.N AS [Value] FROM Orders AS o
            WHERE EXISTS (
                SELECT 1 FROM OPENJSON(CASE WHEN ISJSON(o.DeliverySnapshot) = 1 THEN o.DeliverySnapshot ELSE N'[]' END) j
                WHERE j.[key] = 'Method' AND j.[type] = 2 AND j.[value] = {((int)method).ToString(System.Globalization.CultureInfo.InvariantCulture)})
            """);

    public static IQueryable<int> InCity(ShopDbContext db, string city) =>
        db.Database.SqlQuery<int>($"""
            SELECT o.N AS [Value] FROM Orders AS o
            WHERE CHARINDEX({city}, JSON_VALUE(CASE WHEN ISJSON(o.DeliverySnapshot) = 1 THEN o.DeliverySnapshot ELSE NULL END, '$.City')) > 0
            """);

    public static async Task<Dictionary<int, string?>> ImagesAsync(ShopDbContext db, IEnumerable<int> ids, CancellationToken ct)
    {
        var keys = ids.Distinct().ToArray();
        if (keys.Length == 0) return [];
        return await db.Products.AsNoTracking().Where(p => keys.Contains(p.N))
            .Select(p => new { p.N, Url = p.Images.OrderBy(i => i.DisplayOrder).ThenBy(i => i.N)
                .Select(i => i.ImageUrl).FirstOrDefault() ?? p.ImageUrl }).ToDictionaryAsync(p => p.N, p => p.Url, ct);
    }

    // Load only the two visible lines per order. Retired and staff-only goods
    // must keep their snapshot names and remain visible in the back office.
    public static async Task<Dictionary<int, (string Name, string? ImageUrl)[]>> PreviewsAsync(
        ShopDbContext db, IEnumerable<Order> orders, CancellationToken ct)
    {
        var previews = orders.ToDictionary(o => o.N, o => o.OrderItems.Where(i => !i.IsService)
            .OrderBy(i => i.N).Take(2).ToArray());
        var ids = previews.Values.SelectMany(items => items).Select(i => i.ProductN).Distinct().ToArray();
        var variants = previews.Values.SelectMany(items => items).Select(i => i.VariantN).OfType<int>().Distinct().ToArray();
        var products = await db.Products.AsNoTracking().Where(p => ids.Contains(p.N))
            .Select(p => new { p.N, p.Name, Cover = p.Images.OrderBy(i => i.DisplayOrder).ThenBy(i => i.N)
                .Select(i => i.ImageUrl).FirstOrDefault() ?? p.ImageUrl }).ToDictionaryAsync(p => p.N, ct);
        Dictionary<(int, int), string> images = variants.Length == 0 ? [] :
            await db.Set<ProductVariant>().AsNoTracking().Where(v => variants.Contains(v.N) && v.Image != null && v.Image.ProductN == v.ProductN)
                .Select(v => new { v.ProductN, v.N, v.Image!.ImageUrl }).ToDictionaryAsync(v => (v.ProductN, v.N), v => v.ImageUrl, ct);
        return previews.ToDictionary(pair => pair.Key, pair => pair.Value.Select(item =>
        {
            var product = products.GetValueOrDefault(item.ProductN);
            var name = item.ProductName ?? product?.Name ?? $"Артикул № {item.ProductN}";
            var photo = item.VariantN is int v ? images.GetValueOrDefault((item.ProductN, v)) : null;
            return (name, photo ?? product?.Cover);
        }).ToArray());
    }

    public static string Label(DeliveryMethod? method) => method switch
    {
        DeliveryMethod.OwnTransport => "Собствен транспорт",
        DeliveryMethod.EcontOffice => "Еконт до офис",
        DeliveryMethod.EcontAddress => "Еконт до адрес",
        DeliveryMethod.SpeedyOffice => "Спиди до офис",
        DeliveryMethod.SpeedyAddress => "Спиди до адрес",
        DeliveryMethod.Pickup => "Вземане от магазина",
        _ => "Без данни"
    };

    public static string Status(OrderStatus status) => status switch
    {
        OrderStatus.Pending => "Чакаща",
        OrderStatus.Confirmed => "Потвърдена",
        OrderStatus.Shipped => "Изпратена",
        OrderStatus.Delivered => "Доставена",
        OrderStatus.Cancelled => "Отказана",
        _ => status.ToString()
    };

    public static string Tone(OrderStatus status) => status switch
    {
        OrderStatus.Confirmed or OrderStatus.Delivered => "good",
        OrderStatus.Cancelled => "muted",
        _ => ""
    };

    public static (string Label, decimal? Amount) Balance(Order order, decimal paid, bool tracked)
    {
        if (!tracked) return ("Без история", null);
        var cancelled = order.Status == OrderStatus.Cancelled;
        var due = (cancelled ? 0 : order.AmountDue) - paid;
        if (due == 0) return (cancelled ? "Няма остатък" : "Платена", null);
        return (due > 0 ? "Остатък" : cancelled || order.CreditedAmount > 0 ? "За връщане" : "Надплатено", Math.Abs(due));
    }
}
