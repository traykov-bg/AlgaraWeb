using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.Services.Cart;
using Algara.Web.Services.Payments;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Algara.Web.Services.Scheduling;

public sealed class VisitSchedulingService(ShopDbContext db, TimeProvider clock)
{
    private static readonly JsonSerializerOptions AuditJson = new() { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    public Task<VisitResult> SaveAsync(VisitForm form, ClaimsPrincipal actor, CancellationToken ct) =>
        WriteAsync(actor, (access, actorId) => SaveLockedAsync(form, actor, actorId, access, ct), ct);

    public Task<VisitResult> StateAsync(int visitN, string version, bool complete, string? reason,
        ClaimsPrincipal actor, CancellationToken ct) =>
        WriteAsync(actor, (_, actorId) => StateLockedAsync(visitN, version, complete, reason, actorId, ct), ct);

    private async Task<VisitResult> WriteAsync(ClaimsPrincipal actor,
        Func<StaffAccessService, string, Task<VisitResult>> write, CancellationToken ct)
    {
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await ScheduleWriteLock.AcquireAsync(db, ct);
            await using var identity = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
                .UseSqlServer(db.Database.GetDbConnection()).Options);
            await identity.Database.UseTransactionAsync(tx.GetDbTransaction(), ct);
            var access = new StaffAccessService(identity);
            var actorId = actor.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(actorId) || !await access.HasPermissionAsync(actor, PermissionCatalog.Orders.View, ct) ||
                !await access.HasPermissionAsync(actor, PermissionCatalog.Scheduling.View, ct) ||
                !await access.HasPermissionAsync(actor, PermissionCatalog.Scheduling.Manage, ct))
                return VisitResult.Invalid("ScheduleDenied");

            db.ChangeTracker.Clear();
            var result = await write(access, actorId);
            if (result.Success) await tx.CommitAsync(ct);
            return result;
        }
        catch (DbUpdateException) { return VisitResult.Invalid("ScheduleStale"); }
        catch (SqlException ex) when (ex.Number is 1205 or 1222 or 51004) { return VisitResult.Invalid("ScheduleStale"); }
        finally { db.ChangeTracker.Clear(); }
    }

    private async Task<VisitResult> SaveLockedAsync(VisitForm form, ClaimsPrincipal actor, string actorId,
        StaffAccessService access, CancellationToken ct)
    {
        string? requestHash = null;
        if (form.VisitN == null)
        {
            // An identical retry after local midnight still refers to the visit already saved.
            requestHash = CreateHash(form, actorId);
            var existing = await db.ScheduleVisits.Where(v => v.SubmissionId == form.SubmissionId)
                .Select(v => new { v.N, v.OrderN, Event = v.Events.Where(e => e.Action == "Created")
                    .Select(e => e.Details).FirstOrDefault() }).SingleOrDefaultAsync(ct);
            if (existing != null)
                return existing.OrderN == form.OrderN && MatchesRequest(existing.Event, requestHash)
                    ? new VisitResult(existing.N) : VisitResult.Invalid("ScheduleStale");
        }

        var invalid = VisitRules.Validate(form, PaymentRules.Today(clock));
        if (invalid != null) return invalid;
        var order = await db.Orders.AsNoTracking().Include(o => o.OrderItems).SingleOrDefaultAsync(o => o.N == form.OrderN, ct);
        if (order == null) return VisitResult.Invalid("ScheduleOrderUnavailable");
        if (Convert.ToBase64String(order.RowVersion) != form.OrderVersion) return VisitResult.Invalid("ScheduleStale");

        var visit = form.VisitN.HasValue
            ? await db.ScheduleVisits.Include(v => v.Members).SingleOrDefaultAsync(v => v.N == form.VisitN && v.OrderN == order.N, ct)
            : new ScheduleVisit { OrderN = order.N, SubmissionId = form.SubmissionId };
        if (visit == null || form.VisitN.HasValue && Convert.ToBase64String(visit.RowVersion) != form.Version)
            return VisitResult.Invalid("ScheduleStale");
        if (visit.Status is VisitStatus.Cancelled or VisitStatus.Completed)
            return VisitResult.Invalid("ScheduleStateInvalid");
        if (!VisitRules.AllowedStatus(order, form.Delivery, visit.Delivery))
            return VisitResult.Invalid("ScheduleOrderUnavailable");
        if (form.Delivery && !VisitRules.NeedsDelivery(order))
            return VisitResult.Invalid("ScheduleWorkUnavailable", nameof(form.Delivery));
        if (form.Assembly && !VisitRules.NeedsAssembly(order))
            return VisitResult.Invalid("ScheduleWorkUnavailable", nameof(form.Assembly));
        var otherWork = db.ScheduleVisits.Where(v => v.OrderN == order.N && v.N != visit.N && v.Status != VisitStatus.Cancelled);
        if (await otherWork.AnyAsync(v => v.Delivery && form.Delivery || v.Assembly && form.Assembly, ct))
            return VisitResult.Invalid("ScheduleWorkCovered");
        if (form.Confirmed && !await GoodsReadyAsync(order, ct))
            return VisitResult.Invalid("ScheduleGoodsNotReady", nameof(form.Confirmed));

        var teamName = form.TeamN.HasValue ? await db.ScheduleTeams.Where(t => t.N == form.TeamN && t.IsActive)
            .Select(t => t.Name).SingleOrDefaultAsync(ct) : null;
        if (form.TeamN.HasValue && teamName == null)
            return VisitResult.Invalid("ScheduleTeamInactive", nameof(form.TeamN));
        var people = form.MemberNs.Count == 0 ? new Dictionary<int, string>() :
            await db.SchedulePeople.Where(p => p.IsActive && form.MemberNs.Contains(p.N)).ToDictionaryAsync(p => p.N, p => p.Name, ct);
        if (people.Count != form.MemberNs.Count)
            return VisitResult.Invalid("ScheduleMembersInactive", nameof(form.MemberNs));

        List<int> conflicts = [];
        if (form.Confirmed)
        {
            conflicts = await ConflictingVisits(form, visit.N).Select(v => v.N).OrderBy(n => n).ToListAsync(ct);
            if (conflicts.Count > 0)
            {
                if (!await access.HasPermissionAsync(actor, PermissionCatalog.Scheduling.Override, ct))
                    return VisitResult.Invalid("ScheduleConflict") with { Conflicts = conflicts };
                if (string.IsNullOrWhiteSpace(form.OverrideReason))
                    return VisitResult.Invalid("ScheduleConflictReason", nameof(form.OverrideReason)) with { Conflicts = conflicts };
            }
        }

        var before = form.VisitN.HasValue ? Snapshot(visit) : null;
        if (form.VisitN == null) db.Add(visit);
        visit.Delivery = form.Delivery;
        visit.Assembly = form.Assembly;
        visit.Date = form.Date!.Value;
        visit.ArrivalFrom = form.ArrivalFrom;
        visit.ArrivalTo = form.ArrivalTo;
        visit.TeamN = form.TeamN;
        visit.TeamName = teamName;
        visit.Note = Clean(form.Note);
        visit.Status = form.Confirmed ? VisitStatus.Confirmed : VisitStatus.Provisional;
        visit.UpdatedAtUtc = clock.GetUtcNow().UtcDateTime;
        if (form.VisitN.HasValue) db.Entry(visit).Property(v => v.UpdatedAtUtc).IsModified = true;
        foreach (var member in visit.Members.ToList())
        {
            if (people.Remove(member.PersonN, out var name)) member.PersonName = name;
            else
            {
                db.ScheduleVisitMembers.Remove(member);
                visit.Members.Remove(member);
            }
        }
        foreach (var (personN, name) in people)
            visit.Members.Add(new ScheduleVisitMember { Visit = visit, PersonN = personN, PersonName = name });

        var overrideReason = conflicts.Count > 0 ? Clean(form.OverrideReason) : null;
        AddEvent(visit, before == null ? "Created" : "Changed", actorId, before, overrideReason,
            form.Confirmed && form.CustomerAgreed, conflicts, requestHash);
        await db.SaveChangesAsync(ct);
        return new VisitResult(visit.N) { Conflicts = conflicts };
    }

    internal IQueryable<ScheduleVisit> ConflictingVisits(VisitForm form, int excludeN) =>
        db.ScheduleVisits.Where(v => v.N != excludeN && v.Status == VisitStatus.Confirmed &&
            v.Date == form.Date && v.ArrivalFrom < form.ArrivalTo && form.ArrivalFrom < v.ArrivalTo &&
            (v.TeamN == form.TeamN || v.Members.Any(m => form.MemberNs.Contains(m.PersonN))));

    public async Task<bool> GoodsReadyAsync(Order order, CancellationToken ct)
    {
        if (order.Status == OrderStatus.Confirmed && await WarehouseAvailability.ActiveCompanyAsync(db, ct) != null)
        {
            var held = await Warehouse.WarehouseReservations.ReservedByLineAsync(db, order.N, ct);
            return order.OrderItems.Where(i => !i.IsService).All(i => held.GetValueOrDefault(i.N) >= i.Quantity &&
                (!i.IndividualManufacture || i.ReadyQuantity >= i.Quantity));
        }
        if (VisitRules.IsReady(order)) return true;
        if (order.OrderItems.Any(i => !i.IsService && i.IndividualManufacture && i.ReadyQuantity < i.Quantity)) return false;

        // The same stock can cover multiple lines only once. Exclude this order's reservations
        // before comparing the grouped outstanding quantities with currently available stock.
        var groups = order.OrderItems.Where(i => !i.IsService && !i.IndividualManufacture)
            .GroupBy(i => (i.ProductN, i.VariantN));
        var reservations = new StockReservationReader(db, clock);
        foreach (var group in groups)
        {
            var remaining = group.Sum(i => Math.Max(0, i.Quantity - i.DeductedQuantity));
            if (remaining == 0) continue;
            var (productN, variantN) = group.Key;
            var stock = variantN.HasValue
                ? await db.ProductVariants.Where(v => v.N == variantN && v.ProductN == productN).Select(v => v.StockQuantity).SingleOrDefaultAsync(ct)
                : await db.Products.Where(p => p.N == productN).Select(p => p.StockQuantity).SingleOrDefaultAsync(ct);
            var reserved = await reservations.ReservedAsync(productN, variantN);
            var own = group.Sum(i => Math.Max(0, i.ReservedQuantity - i.DeductedQuantity));
            if ((stock ?? 0) - Math.Max(0, reserved - own) < remaining) return false;
        }
        return true;
    }

    private async Task<VisitResult> StateLockedAsync(int n, string version, bool complete, string? reason,
        string actorId, CancellationToken ct)
    {
        if (reason?.Length > 1000) return VisitResult.Invalid("ScheduleReasonTooLong", "Reason");
        if (!complete && string.IsNullOrWhiteSpace(reason)) return VisitResult.Invalid("ScheduleReasonRequired", "Reason");
        var visit = await db.ScheduleVisits.Include(v => v.Members).Include(v => v.Order).ThenInclude(o => o.OrderItems)
            .AsSplitQuery().SingleOrDefaultAsync(v => v.N == n, ct);
        if (visit == null || Convert.ToBase64String(visit.RowVersion) != version)
            return VisitResult.Invalid("ScheduleStale");
        if (visit.Status is VisitStatus.Completed or VisitStatus.Cancelled || complete && visit.Status != VisitStatus.Confirmed)
            return VisitResult.Invalid("ScheduleStateInvalid");
        if (complete)
        {
            if (visit.Date > PaymentRules.Today(clock)) return VisitResult.Invalid("ScheduleFutureCompletion");
            if (!VisitRules.AllowedStatus(visit.Order, visit.Delivery, existingDelivery: true) ||
                visit.Delivery && !VisitRules.NeedsDelivery(visit.Order) || visit.Assembly && !VisitRules.NeedsAssembly(visit.Order))
                return VisitResult.Invalid("ScheduleWorkUnavailable");
            if (!await GoodsReadyAsync(visit.Order, ct)) return VisitResult.Invalid("ScheduleGoodsNotReady");
        }

        var before = Snapshot(visit);
        visit.Status = complete ? VisitStatus.Completed : VisitStatus.Cancelled;
        visit.UpdatedAtUtc = clock.GetUtcNow().UtcDateTime;
        AddEvent(visit, complete ? "Completed" : "Cancelled", actorId, before, Clean(reason));
        await db.SaveChangesAsync(ct);
        return new(visit.N);
    }

    internal static object Snapshot(ScheduleVisit visit) => new
    {
        visit.Delivery, visit.Assembly, visit.Date, visit.ArrivalFrom, visit.ArrivalTo, visit.TeamN, visit.TeamName,
        Members = visit.Members.OrderBy(m => m.PersonN).Select(m => new { m.PersonN, m.PersonName }).ToArray(),
        Status = visit.Status.ToString(), visit.Note
    };

    internal static void AddEvent(ScheduleVisit visit, string action, string actorId, object? before,
        string? reason, bool customerAgreed = false, List<int>? conflicts = null, string? requestHash = null)
    {
        visit.Events.Add(new ScheduleVisitEvent
        {
            Visit = visit, Action = action, AtUtc = visit.UpdatedAtUtc, ActorId = actorId, Reason = reason,
            Details = JsonSerializer.Serialize(new
            {
                Before = before, After = Snapshot(visit), CustomerAgreed = customerAgreed,
                ConflictVisitNs = conflicts ?? [], OverrideReason = conflicts?.Count > 0 ? reason : null, RequestHash = requestHash
            }, AuditJson)
        });
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string CreateHash(VisitForm form, string actorId)
    {
        var request = JsonSerializer.Serialize(new
        {
            actorId, form.OrderN, form.Delivery, form.Assembly, form.Date, form.ArrivalFrom, form.ArrivalTo, form.TeamN,
            Members = form.MemberNs?.Order().ToArray(), form.Confirmed, form.CustomerAgreed, Note = Clean(form.Note),
            OverrideReason = Clean(form.OverrideReason)
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request)));
    }

    private static bool MatchesRequest(string? json, string expected)
    {
        if (string.IsNullOrEmpty(json)) return false;
        using var audit = JsonDocument.Parse(json);
        return audit.RootElement.TryGetProperty("RequestHash", out var hash) && hash.GetString() == expected;
    }
}
