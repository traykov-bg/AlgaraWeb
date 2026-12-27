using System.Security.Cryptography;
using System.Text.Json;
using Algara.Data.Data;
using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed record WarehouseReview(DateOnly? Since, string Version, string? Error, int[] MissingOrders,
    int[] Handoffs, long Physical, long Reserved, long Pending, long LegacyDeducted)
{
    public bool CanActivate => Error == null && MissingOrders.Length == 0;
}

public static class WarehouseCutover
{
    public static Task<int?> ActiveCompanyAsync(ShopDbContext db, CancellationToken ct) =>
        WarehouseAvailability.ActiveCompanyAsync(db, ct);

    public static Task<int> PendingAsync(ShopDbContext db, int productN, int? variantN, DateTime now, CancellationToken ct) =>
        WarehouseAvailability.Pending(db, now).Where(i => i.ProductN == productN && i.VariantN == variantN)
            .SumAsync(i => i.ReservedQuantity, ct);

    public static bool Covered(OrderItem line, long held) => held <= line.Quantity &&
        held >= (line.IndividualManufacture ? line.ReadyQuantity : Math.Max(line.ReservedQuantity, line.DeductedQuantity));

    // Take the same snapshot at preview and under the posting locks. Staff verify
    // physical counts and legacy handovers which SQL cannot infer from a stock figure.
    public static async Task<WarehouseReview> ReviewAsync(ShopDbContext db, int companyN, DateTime now, CancellationToken ct)
    {
        var stores = await db.Stores.Where(s => s.Partner.CompanyPartnerN == companyN && s.Partner.IsActive)
            .OrderBy(s => s.N).Select(s => new { s.N, s.IncludeInAvailability }).ToListAsync(ct);
        var included = stores.Where(s => s.IncludeInAvailability).Select(s => s.N).ToHashSet();
        var stocks = await db.StoreStocks.AsNoTracking().Where(s => s.Store.Partner.CompanyPartnerN == companyN && s.Store.Partner.IsActive)
            .OrderBy(s => s.N).ToListAsync(ct);
        var positions = stocks.ToDictionary(s => s.N);
        var holds = await db.StoreReservations.AsNoTracking().OrderBy(r => r.N).ToListAsync(ct);
        var byStock = holds.ToLookup(r => r.StoreStockN);
        var byLine = holds.ToLookup(r => r.OrderItemN);
        var confirmed = await db.OrderItems.AsNoTracking().Where(i => !i.IsService && i.Order.Status == OrderStatus.Confirmed)
            .OrderBy(i => i.N).ToListAsync(ct);
        var lines = confirmed.ToDictionary(i => i.N);
        var missing = confirmed.Where(i => !Covered(i, byLine[i.N].Sum(r => (long)r.Quantity)))
            .Select(i => i.OrderN).Distinct().ToArray();
        var pending = await WarehouseReconciliationQuery.OpenLines(db.OrderItems, now).Where(i => i.Order.Status == OrderStatus.Pending)
            .OrderBy(i => i.N)
            .Select(i => new { i.N, i.ProductN, i.VariantN, i.ReservedQuantity, i.DeductedQuantity }).ToListAsync(ct);
        var free = stocks.Where(s => included.Contains(s.StoreN)).ToLookup(s => (s.ProductN, s.VariantN));
        string? error = null;
        if (included.Count == 0 || stocks.Count == 0)
            error = "Въведете физическите наличности и включете поне един активен склад за сайта.";
        else if (holds.Any(r => !positions.TryGetValue(r.StoreStockN, out var s) ||
                              !lines.TryGetValue(r.OrderItemN, out var i) || !SameProduct(s, i)) ||
                 stocks.Any(s => s.ReservedQuantity != byStock[s.N].Sum(r => (long)r.Quantity)))
            error = "Има несъответствие между резервациите, складовете и потвърдените редове. Проверете и резервите на други фирми.";
        else if (pending.Any(i => i.DeductedQuantity != 0) || pending.GroupBy(i => (i.ProductN, i.VariantN))
                     .Any(g => g.Sum(i => (long)i.ReservedQuantity) > free[g.Key].Sum(s => (long)s.Quantity - s.ReservedQuantity)))
            error = "Проверете чакащите поръчки. За техните резерви трябва да има свободни бройки във включените складове.";

        var since = await db.ActiveDocuments.Where(d => d.Store.Partner.CompanyPartnerN == companyN)
            .MinAsync(d => (DateOnly?)d.DocumentDate, ct);
        var start = OrderTime.StartUtc(since ?? OrderTime.Day(now));
        var handoffs = await db.Orders.Where(o => (o.Status == OrderStatus.Shipped || o.Status == OrderStatus.Delivered) &&
                (o.DeliveredOn >= since || (o.UpdatedAt ?? o.CreatedAt) >= start) &&
                !db.ActiveDocuments.Any(d => d.OrderN == o.N && d.DocumentTypeN == DocumentType.Receipt &&
                    d.Direction == DocumentDirection.Outgoing))
            .OrderBy(o => o.N).Select(o => new { o.N, o.RowVersion }).ToListAsync(ct);
        var products = await db.Products.Where(p => !p.IsService && p.OptionKind == ProductOptionKind.None)
            .OrderBy(p => p.N).Select(p => new { p.N, p.StockQuantity }).ToListAsync(ct);
        var variants = await db.ProductVariants.OrderBy(v => v.N)
            .Select(v => new { v.N, v.ProductN, v.StockQuantity }).ToListAsync(ct);
        var version = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            companyN, since, stores, products, variants, Stocks = stocks.Select(s => new { s.N, s.RowVersion }),
            Holds = holds.Select(r => new { r.N, r.RowVersion }), pending, handoffs,
            Confirmed = confirmed.Select(i => new { i.N, i.Quantity, i.ProductN, i.VariantN, i.ReservedQuantity, i.DeductedQuantity, i.ReadyQuantity })
        })));
        return new(since, version, error, missing, handoffs.Select(o => o.N).ToArray(),
            stocks.Sum(s => (long)s.Quantity), stocks.Sum(s => (long)s.ReservedQuantity),
            pending.Sum(i => (long)i.ReservedQuantity), confirmed.Sum(i => (long)i.DeductedQuantity));
    }

    private static bool SameProduct(StoreStock stock, OrderItem item) =>
        stock.ProductN == item.ProductN && stock.VariantN == item.VariantN;

    internal static async Task ActivateAsync(ShopDbContext db, int companyN, WarehouseReview review, string note,
        string actorId, DateTime now, CancellationToken ct)
    {
        var confirmed = await db.OrderItems.Include(i => i.Order)
            .Where(i => !i.IsService && !i.IndividualManufacture && i.Order.Status == OrderStatus.Confirmed)
            .ToListAsync(ct);
        var held = await db.StoreReservations.GroupBy(r => r.OrderItemN)
            .Select(g => new { Item = g.Key, Quantity = g.Sum(r => r.Quantity) })
            .ToDictionaryAsync(r => r.Item, r => r.Quantity, ct);
        foreach (var group in confirmed.GroupBy(i => i.Order))
        {
            var before = group.Select(i => new { i.N, i.ReservedQuantity, i.DeductedQuantity, Held = held.GetValueOrDefault(i.N) }).ToList();
            // Legacy imports may exceed the current order line limit and the 4000-character event column.
            foreach (var lines in before.Chunk(30))
                db.Set<OrderEvent>().Add(new OrderEvent
                {
                    OrderN = group.Key.N, Action = "WarehouseActivated", Status = group.Key.Status,
                    ActorId = actorId, OccurredAtUtc = now, Details = JsonSerializer.Serialize(new { companyN, Lines = lines })
                });
            group.Key.RecordUpdate(actorId, now);
            foreach (var item in group)
            {
                item.DeductedQuantity = 0;
                item.ReservedQuantity = held.GetValueOrDefault(item.N);
            }
        }
        db.WarehouseActivations.Add(new WarehouseActivation
        {
            CompanyN = companyN, ActorId = actorId, ActivatedAtUtc = now,
            ReconciliationJson = JsonSerializer.Serialize(new { Review = review, Note = note })
        });
    }
}
