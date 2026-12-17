using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Data.Data;

public static class RetailPartnerRegistry
{
    public const string DefaultName = "Клиент на дребно";

    public static IQueryable<Partner> Eligible(ShopDbContext db)
    {
        var activeLinks = db.ActivePartnerLinks();
        return db.Partners.Where(p => p.IsActive && p.CompanyPartnerN == null &&
            !activeLinks.Any(link => link.PartnerN == p.N));
    }

    public static IQueryable<Partner> Assigned(ShopDbContext db)
    {
        var defaultKey = PartnerCatalogRules.Key(DefaultName);
        return db.Partners.Where(p => db.RetailPartnerRegisters.Any(r => r.N == RetailPartnerRegister.SingletonN &&
            (r.PartnerN == p.N || (r.PartnerN == null && p.NormalizedSiteName == defaultKey && p.CompanyPartnerN == null))));
    }

    // Resolve in one query. A disabled or linked selection must never silently switch to another partner.
    public static Task<Partner?> ResolveAsync(ShopDbContext db, CancellationToken ct = default)
    {
        var assigned = Assigned(db);
        return Eligible(db).AsNoTracking().Where(p => assigned.Any(a => a.N == p.N)).SingleOrDefaultAsync(ct);
    }
}
