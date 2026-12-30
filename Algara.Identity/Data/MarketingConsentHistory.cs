using Algara.Identity.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Identity.Data;

public static class MarketingConsentHistory
{
    // The caller saves the preference and its history together. Never assign a current
    // policy version to a legacy subscription for which there is no recorded grant.
    public static async Task WithdrawAsync(IdentityDbContext db, ApplicationUser user, string? ipAddress,
        string? userAgent, CancellationToken ct)
    {
        if (!user.MarketingConsent) return;
        var version = await db.UserConsents
            .Where(c => c.UserN == user.N && c.ConsentType == ConsentTypes.Marketing)
            .OrderByDescending(c => c.ConsentedAt).ThenByDescending(c => c.Id)
            .Select(c => c.Granted ? c.PolicyVersion : null).FirstOrDefaultAsync(ct);

        user.MarketingConsent = false;
        db.UserConsents.Add(new UserConsent
        {
            UserN = user.N, ConsentType = ConsentTypes.Marketing, Granted = false, PolicyVersion = version,
            ConsentedAt = DateTime.UtcNow, IpAddress = ipAddress, UserAgent = userAgent
        });
    }
}
