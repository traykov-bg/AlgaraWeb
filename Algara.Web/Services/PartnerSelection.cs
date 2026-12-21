using Algara.Data.Data;
using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services;

public static class PartnerSelection
{
    public static IQueryable<Partner> AvailableForLinking(ShopDbContext db, int[] linkedIds, bool hasPersonalLink)
    {
        var retail = RetailPartnerRegistry.Assigned(db);
        return db.CustomerPartners().AsNoTracking().Where(p => p.IsActive && !linkedIds.Contains(p.N) &&
            !retail.Any(r => r.N == p.N) && (p.CompanyPartnerN != null || !hasPersonalLink));
    }

    // Apply this to an already scoped set. A matching company can identify its sites, but
    // never adds them to the caller's allowed choices or changes which row was selected.
    public static IQueryable<Partner> Matching(IQueryable<Partner> partners, string search)
    {
        var key = PartnerCatalogRules.Key(search);
        if (key == null) return partners;
        var code = PartnerCatalogRules.SearchCode(search)!;
        var identifier = PartnerCatalogRules.SearchIdentifier(search)!;
        return partners.Where(p => p.Code.Contains(code) || p.NormalizedSiteName.Contains(key) ||
            p.Company != null && (p.Company.NormalizedSiteName.Contains(key) ||
                p.Company.RegistrationNumber != null && p.Company.RegistrationNumber.Contains(identifier) ||
                p.Company.VatNumber != null && p.Company.VatNumber.Contains(identifier)));
    }
}
