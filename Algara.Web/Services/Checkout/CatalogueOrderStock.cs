using Algara.Data.Data;
using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Checkout;

// Before warehouse activation the catalogue stores physical quantities. An older
// confirmation may already have taken units out of that total (DeductedQuantity).
internal static class CatalogueOrderStock
{
    internal static IEnumerable<OrderItem> Goods(Order order) =>
        order.OrderItems.Where(i => !i.IsService && !i.IndividualManufacture &&
            (order.SubmissionId != null || i.ReservedQuantity > 0 || i.DeductedQuantity > 0));

    internal static async Task<bool> ApplyAsync(ShopDbContext db, Order order, OrderStatus target, DateTime now, CancellationToken ct)
    {
        foreach (var group in Goods(order).GroupBy(i => (i.ProductN, i.VariantN))
                     .OrderBy(g => g.Key.ProductN).ThenBy(g => g.Key.VariantN))
        {
            var (productN, variantN) = group.Key;
            var rows = group.OrderBy(i => i.N).ToArray();
            // A discontinued variant need not exist to release a hold or finish
            // a legacy handover that took its entire quantity at confirmation.
            if (target == OrderStatus.Cancelled ? rows.All(i => i.DeductedQuantity == 0) :
                rows.All(i => i.DeductedQuantity == i.Quantity))
            {
                if (!TryChange(rows, target, null, 0, out _)) return false;
                continue;
            }
            var product = await db.Products.SingleAsync(p => p.N == productN, ct);
            var variant = variantN == null ? null : await db.ProductVariants
                .SingleOrDefaultAsync(v => v.N == variantN && v.ProductN == productN, ct);
            if (variantN != null && variant == null) return false;
            var stock = variant == null ? product.StockQuantity : variant.StockQuantity;
            var otherHeld = target == OrderStatus.Cancelled ? 0 :
                await WarehouseAvailability.CatalogueReservations(db, now, order.N)
                    .Where(i => i.ProductN == productN && i.VariantN == variantN)
                    .SumAsync(i => i.ReservedQuantity - i.DeductedQuantity, ct);
            if (!TryChange(rows, target, stock, otherHeld, out var updated)) return false;
            if (updated == stock) continue;
            if (variant == null) product.StockQuantity = updated;
            else
            {
                variant.StockQuantity = updated;
                db.Entry(product).Property(p => p.StockQuantity).IsModified = true;
            }
        }
        return true;
    }

    // Work on a whole product/variant at once. Several lines can refer to the
    // same stock, including a partial build and a fully reserved line.
    internal static bool TryChange(OrderItem[] rows, OrderStatus target, int? stock, int otherHeld, out int? updated)
    {
        updated = stock;
        if (target == OrderStatus.Cancelled)
        {
            var restore = rows.Sum(i => i.DeductedQuantity);
            if (restore > 0 && (stock == null || stock > DeliveryPolicy.MaxStockQuantity - restore)) return false;
            updated += restore;
            foreach (var row in rows) row.ReservedQuantity = row.DeductedQuantity = 0;
            return true;
        }
        var available = Math.Max(0, stock.GetValueOrDefault() - otherHeld);
        if (target == OrderStatus.Confirmed)
        {
            static int Required(OrderItem i) => i.RequiresManufacturing
                ? Math.Max(i.ReservedQuantity, i.DeductedQuantity) : i.Quantity;
            var minimum = rows.Sum(i => Required(i) - i.DeductedQuantity);
            if (available < minimum) return false;
            var spare = available - minimum;
            foreach (var row in rows)
            {
                var required = Required(row);
                var extra = Math.Min(spare, row.Quantity - required);
                row.ReservedQuantity = required + extra;
                spare -= extra;
            }
            return true;
        }
        if (target is not (OrderStatus.Shipped or OrderStatus.Delivered)) return false;
        var outstanding = rows.Sum(i => i.Quantity - i.DeductedQuantity);
        if (available < outstanding) return false;
        updated -= outstanding;
        foreach (var row in rows)
        {
            row.ReservedQuantity = 0;
            row.DeductedQuantity = row.Quantity;
        }
        return true;
    }

    // Edits can release part of an old deduction. New units only add a hold,
    // even on confirmed orders. Keep the old deduction on its original line.
    internal static int Edit(OrderItem[] originals, OrderItem[] targets, int stock, int otherHeld)
    {
        foreach (var row in targets)
        {
            var old = originals.SingleOrDefault(i => i.N == row.N);
            row.DeductedQuantity = Math.Min(old?.DeductedQuantity ?? 0, row.Quantity);
        }
        var updated = stock + originals.Sum(i => i.DeductedQuantity) - targets.Sum(i => i.DeductedQuantity);
        var available = Math.Max(0, updated - otherHeld);
        foreach (var row in targets)
        {
            var added = Math.Min(available, row.Quantity - row.DeductedQuantity);
            row.ReservedQuantity = row.DeductedQuantity + added;
            row.RequiresManufacturing = row.ReservedQuantity < row.Quantity;
            available -= added;
        }
        return updated;
    }
}
