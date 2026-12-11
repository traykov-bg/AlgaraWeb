using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Data.Data;

public static class PartnerMembershipQueries
{
    public static IQueryable<PartnerAccountLink> ActivePartnerLinks(this ShopDbContext db) =>
        db.PartnerAccountLinks.Where(link => link.IsActive);

    public static async Task<int?> UnambiguousPartnerAsync(this ShopDbContext db, int userN, CancellationToken ct = default)
    {
        var numbers = await db.ActivePartnerLinks().Where(link => link.UserN == userN)
            .Select(link => link.PartnerN).Take(2).ToListAsync(ct);
        return numbers.Count == 1 ? numbers[0] : null;
    }
}
