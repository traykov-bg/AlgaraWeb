using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Data.Data;

public partial class ShopDbContext
{
    public DbSet<WarehouseActivation> WarehouseActivations { get; set; }
}

public static class WarehouseAvailability
{
    public static Task<int?> ActiveCompanyAsync(ShopDbContext db, CancellationToken ct) =>
        db.WarehouseActivations.Where(a => db.OwnCompanyRegisters.Any(r => r.CompanyN == a.CompanyN))
            .Select(a => (int?)a.CompanyN).SingleOrDefaultAsync(ct);

    // Before confirmation a hold floats between eligible stores. Confirmed orders own
    // explicit StoreReservations and have already reduced the free quantity at the store.
    public static IQueryable<OrderItem> Pending(ShopDbContext db, DateTime now, int? exceptOrder = null) =>
        db.OrderItems.Where(i => !i.IsService && i.OrderN != exceptOrder && i.ReservedQuantity > 0 &&
            i.Order.Status == OrderStatus.Pending && (i.Order.ExpiresAtUtc == null || i.Order.ExpiresAtUtc > now ||
                (i.Order.Payments.Sum(p => (decimal?)p.Amount) ?? 0m) > 0m));

    // In the catalogue, older confirmations already removed some or all of the
    // reserved units. Count only the part still included in physical stock.
    public static IQueryable<OrderItem> CatalogueOrders(ShopDbContext db, DateTime now) =>
        db.OrderItems.Where(i => !i.IsService && !i.IndividualManufacture &&
            (i.Order.Status == OrderStatus.Confirmed ||
             i.Order.Status == OrderStatus.Pending && (i.Order.ExpiresAtUtc == null || i.Order.ExpiresAtUtc > now ||
                 (i.Order.Payments.Sum(p => (decimal?)p.Amount) ?? 0m) > 0m)));

    public static IQueryable<OrderItem> CatalogueReservations(ShopDbContext db, DateTime now, int? exceptOrder = null) =>
        CatalogueOrders(db, now).Where(i => i.OrderN != exceptOrder && i.ReservedQuantity > i.DeductedQuantity);

    public static IQueryable<StoreStock> Included(ShopDbContext db, int companyN) =>
        db.StoreStocks.Where(s => s.Store.IncludeInAvailability && s.Store.Partner.IsActive &&
            s.Store.Partner.CompanyPartnerN == companyN && s.Store.Partner.Company!.IsActive);

    public static async Task<Dictionary<(int Product, int? Variant), int>> FreeAsync(ShopDbContext db,
        int companyN, int[] products, DateTime now, CancellationToken ct, int? exceptOrder = null)
    {
        var physical = await Included(db, companyN).Where(s => products.Contains(s.ProductN))
            .GroupBy(s => new { s.ProductN, s.VariantN })
            .Select(g => new { g.Key.ProductN, g.Key.VariantN, Free = g.Sum(s => (long)s.Quantity - s.ReservedQuantity) })
            .ToDictionaryAsync(r => (r.ProductN, r.VariantN), r => r.Free, ct);
        var pending = await Pending(db, now, exceptOrder).Where(i => products.Contains(i.ProductN))
            .GroupBy(i => new { i.ProductN, i.VariantN })
            .Select(g => new { g.Key.ProductN, g.Key.VariantN, Held = g.Sum(i => (long)i.ReservedQuantity) })
            .ToDictionaryAsync(r => (r.ProductN, r.VariantN), r => r.Held, ct);
        return physical.ToDictionary(p => p.Key, p => (int)Math.Clamp(p.Value - pending.GetValueOrDefault(p.Key), 0L, int.MaxValue));
    }

    // Only the detached public projections are overwritten. Product edits and exports
    // retain the historical StockQuantity fields for reconciliation.
    internal static async Task ApplyToCatalogAsync(ShopDbContext db, IReadOnlyList<Product> products, DateTime now)
    {
        if (products.Count == 0) return;
        var ids = products.Select(p => p.N).ToArray();
        if (await ActiveCompanyAsync(db, default) is not int companyN)
        {
            var held = await CatalogueReservations(db, now).Where(i => ids.Contains(i.ProductN))
                .GroupBy(i => new { i.ProductN, i.VariantN })
                .Select(g => new { g.Key.ProductN, g.Key.VariantN, Quantity = g.Sum(i => i.ReservedQuantity - i.DeductedQuantity) })
                .ToDictionaryAsync(r => (r.ProductN, r.VariantN), r => r.Quantity);
            foreach (var product in products)
            {
                if (product.OptionKind == ProductOptionKind.None && product.StockQuantity is int stock)
                    product.StockQuantity = Math.Max(0, stock - held.GetValueOrDefault((product.N, null)));
                foreach (var variant in product.Variants)
                    if (variant.StockQuantity is int quantity)
                        variant.StockQuantity = Math.Max(0, quantity - held.GetValueOrDefault((product.N, variant.N)));
            }
            return;
        }
        var free = await FreeAsync(db, companyN, ids, now, default);
        foreach (var product in products)
        {
            if (product.OptionKind == ProductOptionKind.None)
                product.StockQuantity = free.GetValueOrDefault((product.N, null));
            foreach (var variant in product.Variants)
                variant.StockQuantity = free.GetValueOrDefault((product.N, variant.N));
        }
    }
}
