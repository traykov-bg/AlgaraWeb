using System.Security.Claims;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Identity.Models;
using Algara.Web.Services.Email;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Algara.Web.Services.Checkout;

public sealed class GuestOrderLinkService(ShopDbContext db, TimeProvider clock)
{
    // Both callers have already verified the private order token. The POST repeats
    // this check inside the transaction, even if the form was previously displayed.
    internal static async Task<ApplicationUser?> EligibleOwnerAsync(ShopDbContext db, IdentityDbContext identity,
        Order order, ClaimsPrincipal actor, CancellationToken ct)
    {
        if (order.UserN.HasValue) return null;
        var user = await StaffAccessService.FindAuthenticatedUserAsync(identity, actor, ct);
        if (user == null || !user.EmailConfirmed ||
            !string.Equals(order.ContactEmail, user.Email, StringComparison.OrdinalIgnoreCase)) return null;
        if (order.PartnerN.HasValue && !await db.ActivePartnerLinks().AnyAsync(l => l.UserN == user.N && l.PartnerN == order.PartnerN, ct)) return null;
        return user;
    }

    public async Task<bool> LinkAsync(int n, string? token, ClaimsPrincipal actor, CancellationToken ct)
    {
        if (actor.Identity?.IsAuthenticated != true || !AccountEmailRules.TryParse(token, out var submission, out var secret)) return false;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("""
            DECLARE @r int;
            EXEC @r=sys.sp_getapplock @Resource=N'Algara.AccessManagement',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
            IF @r<0 THROW 51004,'Order busy.',1;
            """, ct);
        await using var identity = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>().UseSqlServer(db.Database.GetDbConnection()).Options);
        await identity.Database.UseTransactionAsync(tx.GetDbTransaction(), ct);
        var order = await db.Orders.SingleOrDefaultAsync(o => o.N == n && o.SubmissionId == submission, ct);
        if (order?.GuestTokenHash == null || !AccountEmailRules.MatchesHash(secret, order.GuestTokenHash)) return false;
        var user = await EligibleOwnerAsync(db, identity, order, actor, ct);
        if (user == null) return false;
        var now = clock.GetUtcNow().UtcDateTime;
        order.UserN = user.N;
        order.RecordUpdate(user.Id, now);
        db.Set<OrderEvent>().Add(new OrderEvent { OrderN = n, Action = "ClaimedByVerifiedOwner", ActorId = user.Id, Status = order.Status, OccurredAtUtc = now });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
