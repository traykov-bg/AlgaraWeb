using Algara.Identity.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Identity.Data;

public static class AccountEmailAvailability
{
    // Callers assigning an address hold the shared access-management write lock.
    public static Task<bool> IsReservedAsync(IdentityDbContext db, string email, DateTime now, CancellationToken ct = default)
        => db.AccountEmailTokens.AnyAsync(t => t.Email == email && t.Purpose == AccountEmailPurpose.EmailChangeUndo &&
            t.ExpiresAtUtc > now && t.ConsumedAtUtc == null && t.RevokedAtUtc == null, ct);
}
