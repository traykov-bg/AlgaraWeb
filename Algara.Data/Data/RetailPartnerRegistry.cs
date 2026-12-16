using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Data.Data;

public static class RetailPartnerRegistry
{
    public const string DefaultName = "Клиент на дребно";

    public static IQueryable<Partner> Eligible(ShopDbContext db)
    {
        var activeLinks = db.ActivePartnerLinks();
        return db.Partners.Where(p => p.IsActive && p.Kind == PartnerKind.Person && p.CompanyN == null &&
            !activeLinks.Any(link => link.PartnerN == p.N));
    }

    public static Task<Partner?> ResolveAsync(ShopDbContext db, CancellationToken ct = default)
    {
        var defaultKey = PartnerCatalogRules.Key(DefaultName);
        // Resolve in one query. A disabled or linked selection must never silently switch to another partner.
        return Eligible(db).AsNoTracking()
            .Where(p => db.RetailPartnerRegisters.Any(r => r.N == RetailPartnerRegister.SingletonN &&
                (r.PartnerN == p.N || (r.PartnerN == null && p.NormalizedSiteName == defaultKey))))
            .SingleOrDefaultAsync(ct);
    }
}
