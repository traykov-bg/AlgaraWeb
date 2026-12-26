using System.Text.Json;
using Algara.Data.Data;
using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

// Callers own the transaction, authorize the action and serialize access to orders and stock.
// The catalogue remains a historical reference once receipt posting has been enabled.
public static class WarehouseReservations
{
    private const string InvalidLine = "Изберете потвърдена поръчка със същия артикул и вариант.";
    private const string InvalidQuantity = "Проверете свободната наличност и оставащото количество по реда на поръчката.";

    public static bool Matches(StoreStock stock, OrderItem? item) =>
        item is { IsService: false, Order.Status: OrderStatus.Confirmed } &&
        item.ProductN == stock.ProductN && item.VariantN == stock.VariantN;

    public static bool CanReserve(StoreStock stock, OrderItem item, long allocated, int quantity) =>
        Matches(stock, item) && quantity > 0 && allocated >= 0 &&
        quantity <= item.Quantity - allocated && quantity <= stock.Quantity - stock.ReservedQuantity;

    // At confirmation, exchange floating holds for real store reservations. Editing an
    // already confirmed order retains its existing positions, including transferred units.
    public static async Task<bool> AllocateAsync(ShopDbContext db, int companyN, Order order, bool confirming,
        string actorId, DateTime now, CancellationToken ct)
    {
        var lines = order.OrderItems.Where(i => !i.IsService && !i.IndividualManufacture).OrderBy(i => i.N).ToArray();
        if (lines.Length == 0) return true;
        var ids = lines.Select(i => i.ProductN).Distinct().ToArray();
        var stocks = await WarehouseAvailability.Included(db, companyN).Where(s => ids.Contains(s.ProductN))
            .OrderByDescending(s => s.Store.StoreType == StoreType.Shop).ThenBy(s => s.StoreN).ToListAsync(ct);
        var held = await db.StoreReservations.Where(r => r.OrderItem.OrderN == order.N).ToListAsync(ct);
        var free = await WarehouseAvailability.FreeAsync(db, companyN, ids, now, ct, order.N);
        // Several specifications can share a SKU. Protect each pending line's
        // promised minimum before filling any backorders from newly available stock.
        var promised = lines.GroupBy(i => (i.ProductN, i.VariantN)).ToDictionary(g => g.Key, g => g.Sum(i => i.ReservedQuantity));
        foreach (var item in lines)
        {
            var key = (item.ProductN, item.VariantN);
            var allocations = held.Where(r => r.OrderItemN == item.N).ToList();
            var existing = allocations.Sum(r => r.Quantity);
            var available = free.GetValueOrDefault(key);
            promised[key] -= item.ReservedQuantity;
            var target = confirming ? Math.Min(item.Quantity, available - promised[key]) : item.ReservedQuantity;
            if (target < existing || target - existing > available ||
                confirming && (target < item.ReservedQuantity || target < item.Quantity && !item.RequiresManufacturing))
                return false;
            var needed = target - existing;
            free[key] = available - needed;
            foreach (var stock in stocks.Where(s => s.ProductN == item.ProductN && s.VariantN == item.VariantN)
                         .OrderByDescending(s => s.Quantity - s.ReservedQuantity >= needed))
            {
                if (needed == 0) break;
                var quantity = Math.Min(needed, stock.Quantity - stock.ReservedQuantity);
                if (quantity == 0) continue;
                Add(db, allocations, item, stock, quantity, actorId, now);
                Record(db, item, "WarehouseReserved", stock.StoreN, quantity, actorId, now);
                needed -= quantity;
            }
            if (needed != 0) return false;
            item.ReservedQuantity = target;
            item.DeductedQuantity = 0;
        }
        return true;
    }

    // Splitting changes ownership of holds, never stock quantities or valuation.
    public static async Task SplitAsync(ShopDbContext db, OrderItem source, OrderItem child, string actorId,
        DateTime now, CancellationToken ct)
    {
        var remaining = child.Quantity;
        var holds = await db.StoreReservations.Where(r => r.OrderItemN == source.N).OrderBy(r => r.StoreStockN).ToListAsync(ct);
        foreach (var hold in holds)
        {
            if (remaining == 0) break;
            var quantity = Math.Min(remaining, hold.Quantity);
            if (quantity == hold.Quantity) hold.OrderItem = child;
            else
            {
                hold.Quantity -= quantity;
                db.StoreReservations.Add(new StoreReservation
                {
                    StoreStockN = hold.StoreStockN, OrderItem = child, Quantity = quantity, ActorId = actorId, CreatedAtUtc = now
                });
            }
            remaining -= quantity;
        }
    }

    public static async Task<string?> ReserveAsync(ShopDbContext db, StoreStock stock, int orderItemN, int quantity,
        string actorId, DateTime now, CancellationToken ct)
    {
        var item = await db.OrderItems.Include(i => i.Order).SingleOrDefaultAsync(i => i.N == orderItemN, ct);
        if (item == null || !Matches(stock, item)) return InvalidLine;
        // Count all sites, including previous owners if the selected company has changed.
        var allocations = await ForItemAsync(db, item.N, ct);
        if (!CanReserve(stock, item, allocations.Sum(r => (long)r.Quantity), quantity)) return InvalidQuantity;
        Add(db, allocations, item, stock, quantity, actorId, now);
        if (!item.IndividualManufacture && await WarehouseCutover.ActiveCompanyAsync(db, ct) != null)
        {
            item.ReservedQuantity += quantity;
            item.Order.RecordUpdate(actorId, now);
        }
        Record(db, item, "WarehouseReserved", stock.StoreN, quantity, actorId, now);
        return null;
    }

    // Posting has already moved the physical units between these two positions.
    public static async Task<string?> MoveAsync(ShopDbContext db, StoreStock source, StoreStock target, int orderItemN,
        int quantity, string actorId, DateTime now, CancellationToken ct)
    {
        var item = await db.OrderItems.Include(i => i.Order).SingleOrDefaultAsync(i => i.N == orderItemN, ct);
        if (item == null || source.StoreN == target.StoreN || !Matches(source, item) || !Matches(target, item))
            return InvalidLine;
        var allocations = await ForItemAsync(db, item.N, ct);
        var from = Find(allocations, source);
        if (from == null || quantity <= 0 || from.Quantity < quantity || source.ReservedQuantity < quantity ||
            target.Quantity - target.ReservedQuantity < quantity || source.ReservedQuantity - quantity > source.Quantity)
            return "В изходния склад няма такава резервация за избрания ред или количеството е променено.";
        Remove(db, from, source, quantity);
        Add(db, allocations, item, target, quantity, actorId, now);
        Record(db, item, "WarehouseMoved", source.StoreN, quantity, actorId, now, target.StoreN);
        return null;
    }

    public static async Task<string?> ReleaseAsync(ShopDbContext db, StoreStock stock, int orderItemN, int quantity,
        string actorId, DateTime now, CancellationToken ct)
    {
        var allocation = await db.StoreReservations.Include(r => r.OrderItem).ThenInclude(i => i.Order)
            .SingleOrDefaultAsync(r => r.OrderItemN == orderItemN && r.StoreStockN == stock.N, ct);
        if (allocation == null || quantity <= 0 || allocation.Quantity < quantity || stock.ReservedQuantity < quantity)
            return "Резервацията е променена. Проверете запазените бройки.";
        Record(db, allocation.OrderItem, "WarehouseReleased", stock.StoreN, quantity, actorId, now);
        if (!allocation.OrderItem.IndividualManufacture && await WarehouseCutover.ActiveCompanyAsync(db, ct) != null)
        {
            allocation.OrderItem.ReservedQuantity -= quantity;
            allocation.OrderItem.Order.RecordUpdate(actorId, now);
        }
        Remove(db, allocation, stock, quantity);
        return null;
    }

    // On cancellation or handover a warehouse hold must not outlive its order.
    public static async Task ReleaseOrderAsync(ShopDbContext db, Order order, string actorId, DateTime now, CancellationToken ct)
    {
        var allocations = await db.StoreReservations.Include(r => r.StoreStock).Include(r => r.OrderItem)
            .Where(r => r.OrderItem.OrderN == order.N).ToListAsync(ct);
        foreach (var allocation in allocations)
        {
            var quantity = allocation.Quantity;
            Record(db, allocation.OrderItem, "WarehouseReleased", allocation.StoreStock.StoreN, quantity, actorId, now);
            Remove(db, allocation, allocation.StoreStock, quantity);
        }
        if (await WarehouseCutover.ActiveCompanyAsync(db, ct) != null)
            foreach (var item in order.OrderItems.Where(i => !i.IsService && !i.IndividualManufacture))
                item.ReservedQuantity = 0;
    }

    public static bool CanRetain(OrderItem original, OrderItem? target, long allocated) =>
        allocated == 0 || target != null && target.N == original.N && target.ProductN == original.ProductN &&
        target.VariantN == original.VariantN && target.Quantity >= allocated &&
        target.IndividualManufacture == original.IndividualManufacture &&
        string.Equals(target.ExecutionComment?.Trim() ?? "", original.ExecutionComment?.Trim() ?? "", StringComparison.Ordinal);

    public static async Task<bool> CanEditAsync(ShopDbContext db, Order order, IEnumerable<OrderItem> targets, CancellationToken ct)
    {
        var allocated = await ReservedByLineAsync(db, order.N, ct);
        if (allocated.Count == 0) return true;
        var retained = targets.Where(t => t.N > 0).ToDictionary(t => t.N);
        return order.OrderItems.All(i => CanRetain(i, retained.GetValueOrDefault(i.N), allocated.GetValueOrDefault(i.N)));
    }

    public static Task<Dictionary<int, long>> ReservedByLineAsync(ShopDbContext db, int orderN, CancellationToken ct) =>
        db.StoreReservations.Where(r => r.OrderItem.OrderN == orderN)
            .GroupBy(r => r.OrderItemN).Select(g => new { ItemN = g.Key, Quantity = g.Sum(r => (long)r.Quantity) })
            .ToDictionaryAsync(row => row.ItemN, row => row.Quantity, ct);

    private static async Task<List<StoreReservation>> ForItemAsync(ShopDbContext db, int itemN, CancellationToken ct)
    {
        // A multi-line posting may already have tracked changes not yet saved to SQL.
        await db.StoreReservations.Where(r => r.OrderItemN == itemN).LoadAsync(ct);
        return db.StoreReservations.Local.Where(r => r.OrderItemN == itemN).ToList();
    }

    private static StoreReservation? Find(List<StoreReservation> allocations, StoreStock stock) =>
        allocations.SingleOrDefault(r => stock.N > 0 ? stock.N == r.StoreStockN : ReferenceEquals(stock, r.StoreStock));

    private static void Add(ShopDbContext db, List<StoreReservation> allocations, OrderItem item, StoreStock stock,
        int quantity, string actorId, DateTime now)
    {
        var existing = Find(allocations, stock);
        if (existing != null) existing.Quantity += quantity;
        else db.StoreReservations.Add(new StoreReservation
        {
            StoreStock = stock, OrderItemN = item.N, Quantity = quantity, ActorId = actorId, CreatedAtUtc = now
        });
        stock.ReservedQuantity += quantity;
    }

    private static void Remove(ShopDbContext db, StoreReservation reservation, StoreStock stock, int quantity)
    {
        if (quantity == reservation.Quantity) db.StoreReservations.Remove(reservation);
        else reservation.Quantity -= quantity;
        stock.ReservedQuantity -= quantity;
    }

    private static void Record(ShopDbContext db, OrderItem item, string action, int storeN, int quantity,
        string actorId, DateTime now, int? destination = null)
    {
        db.Set<OrderEvent>().Add(new OrderEvent
        {
            OrderN = item.OrderN, Status = item.Order.Status, ActorId = actorId, Action = action, OccurredAtUtc = now,
            Details = JsonSerializer.Serialize(new { ItemN = item.N, item.ProductN, item.VariantN, StoreN = storeN,
                Destination = destination, Quantity = quantity })
        });
    }
}
