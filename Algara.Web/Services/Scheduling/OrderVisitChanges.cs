using Algara.Data.Data;
using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Scheduling;

internal static class OrderVisitChanges
{
    // The caller holds the order write transaction and the AccessManagement lock.
    public static async Task ReconcileAsync(ShopDbContext db, Order order, string actorId,
        DateTime now, string? reason, CancellationToken ct, bool deliveryAddressChanged = false)
    {
        await ScheduleWriteLock.AcquireAsync(db, ct);
        var visits = await db.ScheduleVisits.Include(v => v.Members)
            .Where(v => v.OrderN == order.N && (v.Status == VisitStatus.Provisional || v.Status == VisitStatus.Confirmed))
            .ToListAsync(ct);
        var cancelled = order.Status == OrderStatus.Cancelled;
        var delivery = !cancelled && VisitRules.NeedsDelivery(order);
        var assembly = !cancelled && VisitRules.NeedsAssembly(order);
        foreach (var visit in visits)
        {
            if (deliveryAddressChanged && delivery && visit.Delivery && visit.Status == VisitStatus.Confirmed)
            {
                var agreed = VisitSchedulingService.Snapshot(visit);
                visit.Status = VisitStatus.Provisional;
                visit.UpdatedAtUtc = now;
                VisitSchedulingService.AddEvent(visit, "OrderAddressChanged", actorId, agreed, reason);
            }
            if ((!visit.Delivery || delivery) && (!visit.Assembly || assembly)) continue;
            var before = VisitSchedulingService.Snapshot(visit);
            if ((visit.Delivery && delivery) || (visit.Assembly && assembly))
            {
                visit.Delivery &= delivery;
                visit.Assembly &= assembly;
                visit.Status = VisitStatus.Provisional;
            }
            else visit.Status = VisitStatus.Cancelled;
            visit.UpdatedAtUtc = now;
            VisitSchedulingService.AddEvent(visit, cancelled ? "OrderCancelled" : "OrderScopeChanged", actorId, before, reason);
        }
    }
}
