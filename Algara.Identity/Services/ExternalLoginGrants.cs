using Algara.Identity.Data;
using Microsoft.EntityFrameworkCore;

namespace Algara.Identity.Services;

public static class ExternalLoginGrants
{
    public static Task<bool> IsCurrentAsync(IdentityDbContext identity, Guid id, CancellationToken ct) =>
        identity.ExternalLoginGrants.AnyAsync(g => g.Id == id && g.ExpiresAtUtc > DateTime.UtcNow, ct);

    public static async Task<bool> ConsumeAsync(IdentityDbContext identity, Guid id, CancellationToken ct) =>
        await identity.ExternalLoginGrants.Where(g => g.Id == id && g.ExpiresAtUtc > DateTime.UtcNow)
            .ExecuteDeleteAsync(ct) == 1;
}
