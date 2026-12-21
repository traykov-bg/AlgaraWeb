using Algara.Data.Data;
using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Cart;

public interface IStockReservationReader
{
    Task<int> ReservedAsync(int productN, int? variantN);
    async Task<CartStock> ReadAsync(int productN, int? variantN) => new(await ReservedAsync(productN, variantN));
}

public readonly record struct CartStock(int Reserved, int? WarehouseFree = null)
{
    public int Free(int? catalog) => WarehouseFree ?? Math.Max(0, catalog.GetValueOrDefault() - Reserved);
}

public sealed class StockReservationReader(ShopDbContext db, TimeProvider clock) : IStockReservationReader
{
    public async Task<CartStock> ReadAsync(int productN, int? variantN)
    {
        if (await WarehouseAvailability.ActiveCompanyAsync(db, default) is not int companyN)
            return new(await ReservedAsync(productN, variantN));
        var free = await WarehouseAvailability.FreeAsync(db, companyN, [productN], clock.GetUtcNow().UtcDateTime, default);
        return new(0, free.GetValueOrDefault((productN, variantN)));
    }

    public Task<int> ReservedAsync(int productN, int? variantN)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return db.OrderItems.Where(i => !i.IsService && i.ProductN == productN && i.VariantN == variantN &&
            (i.Order.Status == OrderStatus.Confirmed ||
             (i.Order.Status == OrderStatus.Pending && (i.Order.ExpiresAtUtc == null || i.Order.ExpiresAtUtc > now ||
                 (i.Order.Payments.Sum(p => (decimal?)p.Amount) ?? 0m) > 0m))))
            .SumAsync(i => i.ReservedQuantity > i.DeductedQuantity ? i.ReservedQuantity - i.DeductedQuantity : 0);
    }
}
