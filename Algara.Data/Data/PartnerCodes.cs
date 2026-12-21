using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace Algara.Data.Data;

public static class PartnerCodes
{
    // Both partner and warehouse creation hold Algara.PartnerCatalog.
    public static async Task<string> NextAsync(ShopDbContext db, CancellationToken ct)
    {
        string code;
        do
        {
            var values = await db.Database.SqlQueryRaw<long>("SELECT NEXT VALUE FOR [PartnerCodeNumbers] AS [Value]").ToListAsync(ct);
            code = values.Single().ToString("D6", CultureInfo.InvariantCulture);
        } while (await db.Partners.AnyAsync(p => p.Code == code, ct));
        return code;
    }
}
