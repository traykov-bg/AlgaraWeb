using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Data.Data;

public static class PartnerMembershipQueries
{
    // Store sites remain visible in the directory and for stock transfers only.
    // Match the exact site, never its titular or other sites of the same company.
    public static IQueryable<Partner> CustomerPartners(this ShopDbContext db) =>
        db.Partners.Where(p => !db.Stores.Any(store => store.N == p.N));

    public static IQueryable<PartnerAccountLink> ActivePartnerLinks(this ShopDbContext db) =>
        db.PartnerAccountLinks.Where(link => link.IsActive && !db.Stores.Any(store => store.N == link.PartnerN));

    public static async Task<int?> UnambiguousPartnerAsync(this ShopDbContext db, int userN, CancellationToken ct = default)
    {
        var numbers = await db.ActivePartnerLinks().Where(link => link.UserN == userN)
            .Select(link => link.PartnerN).Take(2).ToListAsync(ct);
        return numbers.Count == 1 ? numbers[0] : null;
    }
}
