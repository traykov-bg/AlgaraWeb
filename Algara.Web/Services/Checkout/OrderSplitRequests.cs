using System.Data;
using System.Security.Claims;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.Services.Email;
using Algara.Web.Services.Warehouse;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Algara.Web.Services.Checkout;

public enum SplitRequestState { Unavailable, Available, Pending }
public enum SplitRequestResult { Denied, Stale, Saved }

// A request only asks the team to contact the customer. OrderSplitService remains
// the sole operation that can move goods, payments or delivery charges.
public sealed class OrderSplitRequests(ShopDbContext db, IdentityDbContext identity, TimeProvider clock)
{
    public const string Requested = "SplitRequested";
    public const string Withdrawn = "SplitWithdrawn";
    public const string NotNeeded = "SplitNotNeeded";

    // Customers can give notice before confirmation. Staff may perform a split
    // only after confirmation, still guarded by OrderSplitService.CanSplit.
    public static bool CanRequest(Order order) => OrderSplitService.CanSplit(order) ||
        order.Status == OrderStatus.Pending && order.SubmissionId.HasValue && string.IsNullOrEmpty(order.WaybillNumber);

    // Use the event key even when two changes share a timestamp. An actual split
    // resolves the request, including when the original order is still mixed.
    public static IQueryable<int> PendingOrders(IQueryable<OrderEvent> events) =>
        events.Where(e => e.Action == Requested && !events.Any(later =>
            later.OrderN == e.OrderN && later.N > e.N &&
            (later.Action == Requested || later.Action == Withdrawn || later.Action == NotNeeded || later.Action == "Split")))
            .Select(e => e.OrderN);

    public static bool Pending(Order order, IEnumerable<OrderEvent> history) =>
        CanRequest(order) && history
            .Where(e => e.OrderN == order.N && e.Action is Requested or Withdrawn or NotNeeded or "Split")
            .MaxBy(e => e.N)?.Action == Requested;

    // A site membership permits viewing other orders, never a request on their behalf.
    // A private link stops granting write access as soon as the order is claimed.
    internal static bool ValidGuest(Order order, string? token) =>
        order.UserN == null && order.GuestTokenHash != null &&
        AccountEmailRules.TryParse(token, out var submission, out var secret) &&
        submission == order.SubmissionId && AccountEmailRules.MatchesHash(secret, order.GuestTokenHash);

    private static async Task<string?> ActorAsync(Order order, ClaimsPrincipal actor, IRequestCookieCollection cookies,
        IdentityDbContext users, CancellationToken ct)
    {
        if (order.SubmissionId is not Guid submission) return null;
        if (!order.UserN.HasValue)
            return ValidGuest(order, cookies[$"AlgaraOrder_{submission:N}"]) ? "guest" : null;
        var user = await StaffAccessService.FindAuthenticatedUserAsync(users, actor, ct);
        return user != null && user.N == order.UserN ? user.Id : null;
    }

    // At checkout item keys are still zero. Match each promised product and
    // variant exactly once against the order's own provisional reservation.
    internal static bool MatchesPending(Order order, LeadEstimate timing)
    {
        if (order.Status != OrderStatus.Pending || !CanRequest(order) || !timing.CanSplit ||
            timing.ConfirmedOn.HasValue || order.InquiryOfferN.HasValue) return false;
        var goods = order.OrderItems.Where(i => !i.IsService).ToList();
        if (goods.Count != timing.Lines.Count) return false;
        foreach (var line in timing.Lines)
        {
            var index = goods.FindIndex(i => !i.IndividualManufacture && (line.ItemN == 0 || line.ItemN == i.N) &&
                i.ProductN == line.ProductN && i.VariantN == line.VariantN && i.Quantity == line.Quantity &&
                OrderSplitService.ReadyQuantity(i) == line.ReadyQuantity);
            if (index < 0) return false;
            goods.RemoveAt(index);
        }
        return true;
    }

    internal static bool CanMoveReadyUnits(Order order, LeadEstimate timing, IReadOnlyDictionary<int, long> holds, bool active)
    {
        if (!OrderSplitService.CanSplit(order) || !timing.CanSplit || !timing.ConfirmedOn.HasValue) return false;
        var goods = order.OrderItems.Where(i => !i.IsService).ToDictionary(i => i.N);
        if (goods.Count != timing.Lines.Count || !goods.Values.Any(i => i.Quantity > OrderSplitService.ReadyQuantity(i)))
            return false;

        // Before warehouse activation a hold must stay on the original line.
        // Afterwards only held units may move. Check every advertised line.
        foreach (var line in timing.Lines)
        {
            if (!goods.Remove(line.ItemN, out var item) || item.ProductN != line.ProductN || item.VariantN != line.VariantN ||
                item.Quantity != line.Quantity || OrderSplitService.ReadyQuantity(item) < line.ReadyQuantity)
                return false;
            var held = holds.GetValueOrDefault(item.N);
            if (line.ReadyQuantity > (active ? held : item.Quantity - held)) return false;
        }
        return true;
    }

    private async Task<SplitRequestState> StateAsync(Order order, CancellationToken ct)
    {
        if (!CanRequest(order)) return SplitRequestState.Unavailable;
        if (await PendingOrders(db.Set<OrderEvent>()).ContainsAsync(order.N, ct)) return SplitRequestState.Pending;
        if (LeadTimes.Read(order) is not { CanSplit: true } timing) return SplitRequestState.Unavailable;
        if (order.Status == OrderStatus.Pending)
        {
            if (!MatchesPending(order, timing)) return SplitRequestState.Unavailable;
            if (order.ExpiresAtUtc <= clock.GetUtcNow().UtcDateTime &&
                (await db.OrderPayments.Where(p => p.OrderN == order.N).SumAsync(p => (decimal?)p.Amount, ct) ?? 0m) <= 0m)
                return SplitRequestState.Unavailable;
            return SplitRequestState.Available;
        }
        var holds = await WarehouseReservations.ReservedByLineAsync(db, order.N, ct);
        var active = await WarehouseCutover.ActiveCompanyAsync(db, ct) != null;
        return CanMoveReadyUnits(order, timing, holds, active) ? SplitRequestState.Available : SplitRequestState.Unavailable;
    }

    public async Task<SplitRequestState> ForCustomerAsync(Order order, ClaimsPrincipal actor,
        IRequestCookieCollection cookies, CancellationToken ct)
    {
        if (!CanRequest(order) || await ActorAsync(order, actor, cookies, identity, ct) == null)
            return SplitRequestState.Unavailable;
        return await StateAsync(order, ct);
    }

    // Called in the same transaction as the new timing snapshot. Stock may
    // now cover the whole order, or an edit may have removed the ready items.
    internal static async Task<bool> ReconcileAsync(ShopDbContext db, Order order, string actorId,
        DateTime now, CancellationToken ct)
    {
        if (!CanRequest(order) || !await PendingOrders(db.Set<OrderEvent>()).ContainsAsync(order.N, ct))
            return false;
        if (LeadTimes.Read(order) is { CanSplit: true }) return true;

        db.Set<OrderEvent>().Add(new OrderEvent
        {
            OrderN = order.N, Action = NotNeeded, Status = order.Status, ActorId = actorId, OccurredAtUtc = now
        });
        return false;
    }

    internal static bool CanApply(SplitRequestState current, string? command) =>
        (current, command) is (SplitRequestState.Available, "request") or (SplitRequestState.Pending, "withdraw");

    public async Task<SplitRequestResult> ChangeAsync(int n, string? version, string? command, ClaimsPrincipal actor,
        IRequestCookieCollection cookies, CancellationToken ct)
    {
        if (n <= 0 || version?.Length != 12 || command is not ("request" or "withdraw")) return SplitRequestResult.Denied;
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var order = await db.Orders.FromSqlInterpolated($"SELECT * FROM [Orders] WITH (UPDLOCK) WHERE [N]={n}")
                .Include(o => o.OrderItems).SingleOrDefaultAsync(ct);
            if (order == null) return SplitRequestResult.Denied;
            await using var users = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
                .UseSqlServer(db.Database.GetDbConnection()).Options);
            await users.Database.UseTransactionAsync(tx.GetDbTransaction(), ct);
            var actorId = await ActorAsync(order, actor, cookies, users, ct);
            if (actorId == null) return SplitRequestResult.Denied;
            if (!string.Equals(version, Convert.ToBase64String(order.RowVersion), StringComparison.Ordinal) ||
                !CanApply(await StateAsync(order, ct), command)) return SplitRequestResult.Stale;

            var now = clock.GetUtcNow().UtcDateTime;
            // Invalidate any staff split preview that predates a request/withdrawal.
            order.RecordUpdate(actorId, now);
            db.Entry(order).Property(o => o.UpdatedAt).IsModified = true;
            db.Set<OrderEvent>().Add(new OrderEvent
            {
                OrderN = n, Status = order.Status, ActorId = actorId, OccurredAtUtc = now,
                Action = command == "request" ? Requested : Withdrawn
            });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return SplitRequestResult.Saved;
        }
        catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); return SplitRequestResult.Stale; }
        catch (SqlException ex) when (ex.Number is 1205 or 1222) { db.ChangeTracker.Clear(); return SplitRequestResult.Stale; }
    }
}
