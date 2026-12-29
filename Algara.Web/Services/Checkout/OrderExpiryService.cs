using Algara.Identity.Data;
using Algara.Web.Services.Email;
using Microsoft.EntityFrameworkCore.Storage;
using Algara.Data.Data;
using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Checkout;

public sealed class OrderExpiryService(ShopDbContext db, TimeProvider clock, EmailOutboxFactory outbox)
{
    public const string Reminder = "ExpiryReminder";

    public async Task<int> ExpireAsync(CancellationToken ct)
    {
        // A reminder problem must never roll back an already due cancellation.
        var expired = await CancelExpiredAsync(ct);
        var policy = await OrderAutomation.SettingsAsync(db, ct);
        if (policy.ReminderHours > 0) await QueueRemindersAsync(policy.ReminderHours, ct);
        return expired;
    }

    private async Task<int> CancelExpiredAsync(CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await using var identity = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>().UseSqlServer(db.Database.GetDbConnection()).Options);
        await identity.Database.UseTransactionAsync(tx.GetDbTransaction(), ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var expired = await db.Orders.FromSqlInterpolated($"""
            SELECT TOP(100) * FROM Orders WITH (UPDLOCK,READPAST,ROWLOCK)
            WHERE Status=0 AND ExpiresAtUtc <= {now}
            AND COALESCE((SELECT SUM(p.Amount) FROM OrderPayments p WHERE p.OrderN=Orders.N),0)<=0 ORDER BY N
            """).ToListAsync(ct);
        foreach (var order in expired)
        {
            order.Status = OrderStatus.Cancelled;
            order.RecordUpdate("system", now);
            var message = OrderStatusEmail.Create(outbox, order, expired: true);
            if (message != null) identity.EmailOutboxMessages.Add(message);
            db.Set<OrderEvent>().Add(new OrderEvent { OrderN = order.N, Action = "Expired", ActorId = "system", Status = OrderStatus.Cancelled, OccurredAtUtc = now });
        }
        await db.SaveChangesAsync(ct);
        await identity.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return expired.Count;
    }

    // The deadline belongs to the order. The current policy controls the reminder
    // window only. Read the net ledger both when queuing and before each SMTP attempt.
    internal static IQueryable<Order> AwaitingExpiry(IQueryable<Order> orders, DateTime now) =>
        orders.Where(o => o.Status == OrderStatus.Pending && o.ExpiresAtUtc > now &&
            o.ContactEmail != null && (o.Payments.Sum(p => (decimal?)p.Amount) ?? 0m) <= 0m);

    internal static IQueryable<Order> ReminderCandidates(IQueryable<Order> orders,
        IQueryable<OrderEvent> events, DateTime now, int hours)
    {
        var until = now.AddHours(hours);
        return AwaitingExpiry(orders, now).Where(o => o.ExpiresAtUtc <= until &&
            !events.Any(e => e.OrderN == o.N && e.Action == Reminder))
            .OrderBy(o => o.ExpiresAtUtc).ThenBy(o => o.N);
    }

    private async Task QueueRemindersAsync(int hours, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var locked = db.Orders.FromSqlRaw("SELECT * FROM [Orders] WITH (UPDLOCK, READPAST, ROWLOCK)").AsNoTracking();
        var pending = ReminderCandidates(locked, db.Set<OrderEvent>(), now, hours);
        var selected = new List<Order>();
        await foreach (var order in pending.AsAsyncEnumerable().WithCancellation(ct))
        {
            if (EmailOutboxFactory.IsMailbox(order.ContactEmail)) selected.Add(order);
            if (selected.Count == 100) break;
        }
        if (selected.Count == 0) return;

        await using var identity = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
            .UseSqlServer(db.Database.GetDbConnection()).Options);
        await identity.Database.UseTransactionAsync(tx.GetDbTransaction(), ct);
        // All selected orders are unpaid. Resolve the contractual minimum in
        // one batch without loading or sending bank details in these notices.
        var terms = await OrderAutomation.AssessManyAsync(db, selected, new Dictionary<int, decimal>(), ct);
        foreach (var order in selected)
        {
            var message = OrderStatusEmail.ExpiryReminder(outbox, order, terms[order.N], clock.GetUtcNow().UtcDateTime);
            if (message == null) continue;
            identity.EmailOutboxMessages.Add(message);
            db.Set<OrderEvent>().Add(new OrderEvent
            {
                OrderN = order.N, Action = Reminder, ActorId = "system",
                Status = OrderStatus.Pending, OccurredAtUtc = now
            });
        }
        await db.SaveChangesAsync(ct);
        await identity.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }
}
