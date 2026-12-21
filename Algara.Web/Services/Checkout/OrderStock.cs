using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Cart;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Checkout;

// A preview of free units for the selector. The write transaction always rechecks stock.
public sealed class OrderStock
{
    private readonly Dictionary<(int Product, int? Variant), int> adjustments = [];
    private Dictionary<(int Product, int? Variant), int>? warehouse;

    public static async Task<OrderStock> LoadAsync(ShopDbContext db, IEnumerable<int> products, int? editingOrder,
        DateTime now, CancellationToken ct)
    {
        var result = new OrderStock();
        var ids = products.Distinct().ToArray();
        if (ids.Length == 0) return result;
        if (await WarehouseAvailability.ActiveCompanyAsync(db, ct) is int companyN)
        {
            result.warehouse = await WarehouseAvailability.FreeAsync(db, companyN, ids, now, ct, editingOrder);
            if (editingOrder.HasValue)
            {
                var existing = await db.StoreReservations.Where(r => r.OrderItem.OrderN == editingOrder &&
                        !r.OrderItem.IndividualManufacture && ids.Contains(r.OrderItem.ProductN))
                    .Select(r => new { r.OrderItem.ProductN, r.OrderItem.VariantN, r.Quantity }).ToListAsync(ct);
                foreach (var row in existing)
                {
                    var key = (row.ProductN, row.VariantN);
                    result.warehouse[key] = (int)Math.Min(int.MaxValue, (long)result.warehouse.GetValueOrDefault(key) + row.Quantity);
                }
            }
            return result;
        }
        var rows = await db.OrderItems.AsNoTracking().Where(i => !i.IsService && ids.Contains(i.ProductN) &&
            (i.Order.Status == OrderStatus.Confirmed ||
             i.Order.Status == OrderStatus.Pending && (i.Order.ExpiresAtUtc == null || i.Order.ExpiresAtUtc > now ||
                 (i.Order.Payments.Sum(p => (decimal?)p.Amount) ?? 0m) > 0m)))
            .GroupBy(i => new { i.ProductN, i.VariantN })
            .Select(g => new { g.Key.ProductN, g.Key.VariantN, Adjustment = g.Sum(i => i.OrderN == editingOrder
                ? i.DeductedQuantity : i.ReservedQuantity > i.DeductedQuantity ? i.DeductedQuantity - i.ReservedQuantity : 0) })
            .ToListAsync(ct);
        foreach (var row in rows) result.adjustments[(row.ProductN, row.VariantN)] = row.Adjustment;
        return result;
    }

    public int? Available(Product? product, int? variantN)
    {
        if (product == null) return null;
        if (product.OptionKind == ProductOptionKind.None && variantN.HasValue) return null;
        if (product.OptionKind != ProductOptionKind.None && !variantN.HasValue) return null;
        if (warehouse != null) return warehouse.GetValueOrDefault((product.N, variantN));
        var stock = variantN.HasValue ? product.Variants.SingleOrDefault(v => v.N == variantN)?.StockQuantity : product.StockQuantity;
        return stock.HasValue ? Math.Max(0, stock.Value + adjustments.GetValueOrDefault((product.N, variantN))) : null;
    }

    public static string Describe(CartLineIssue issue, int? available) => issue switch
    {
        CartLineIssue.None => "",
        CartLineIssue.InvalidQuantity => "Въведете количество от 1 до 99 броя.",
        CartLineIssue.InvalidVariant => "Вариантът вече не се предлага. Изберете активен вариант от каталога.",
        CartLineIssue.MissingProduct => "Артикулът липсва в каталога.",
        CartLineIssue.InactiveProduct => "Артикулът не е активен за стандартна продажба.",
        CartLineIssue.InvalidPrice => "Проверете каталожната цена на избрания артикул.",
        CartLineIssue.UnknownStock => "Наличността е неизвестна. Проверете я преди стандартна продажба.",
        CartLineIssue.InquiryRequired => "Няма свободна наличност за стандартна продажба.",
        CartLineIssue.InsufficientStock => $"Недостатъчна наличност. След резервите са свободни {available} бр.",
        _ => "Проверете артикула и количеството."
    };
}
