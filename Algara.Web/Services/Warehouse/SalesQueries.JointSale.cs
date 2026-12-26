using System.Text.RegularExpressions;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    internal async Task<bool> CanChooseBuyerAsync(Order order, CancellationToken ct) =>
        order.PartnerN == null || await db.CustomerPartners().AnyAsync(p =>
            p.N == order.PartnerN && p.CompanyPartnerN == null, ct);

    // Free text is a hint, never a link or an instruction to switch the customer.
    // Offer a shortcut only for a unique titular with an exact number or full name.
    private async Task<WarehouseOption?> RequestedPartnerAsync(int companyN, string details, CancellationToken ct)
    {
        var key = PartnerCatalogRules.Key(details);
        var ids = RegistrationInRequest().Matches(details).Select(m => m.Value).Distinct().Take(2).ToArray();
        if (ids.Length > 1) return null;
        var number = ids.FirstOrDefault();
        var matches = await Customers(companyN).Where(p => p.N == p.CompanyPartnerN &&
            (number != null ? p.RegistrationNumber == number : p.NormalizedSiteName == key))
            .Take(2).Select(p => new WarehouseOption(p.N, p.SiteName)).ToListAsync(ct);
        return matches.Count == 1 ? matches[0] : null;
    }

    [GeneratedRegex(@"(?<![0-9])(?:[0-9]{13}|[0-9]{9})(?![0-9])")]
    private static partial Regex RegistrationInRequest();
}
