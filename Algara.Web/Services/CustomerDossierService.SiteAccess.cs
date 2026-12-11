using System.Security.Claims;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Identity.Models;
using Algara.Web.Services.Checkout;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Algara.Web.Services;

public sealed partial class CustomerDossierService
{
    public Task<CustomerDossierResult> SetSiteAccessAsync(ClaimsPrincipal actor, int userN, int siteN,
        string? expectedAccountVersion, string? expectedLinkVersion, bool viewAll, bool manageAccess, CancellationToken ct)
    {
        if (siteN <= 0 || !CustomerDossierVersions.IsRowVersion(expectedLinkVersion))
            return Task.FromResult(CustomerDossierResult.Reject("Презаредете досието и опитайте отново."));

        return ExecuteAsync(actor, userN, expectedAccountVersion, PermissionCatalog.Users.ManagePartnerLinks,
            async (identity, target, staff) =>
            {
                if (!target.IsActive || await CustomerOrderAccess.IsStaffAsync(identity, userN, ct))
                    return CustomerDossierResult.Reject("Изберете активен клиентски профил.");
                var link = await FindSiteLinkAsync(userN, siteN, ct);
                return await SaveSiteAccessAsync(link, staff, expectedLinkVersion, viewAll, manageAccess, ct);
            }, ct);
    }

    public async Task<CustomerDossierResult> SetDelegatedSiteAccessAsync(ClaimsPrincipal actor, int userN, int siteN,
        string? expectedLinkVersion, bool viewAll, CancellationToken ct)
    {
        if (siteN <= 0 || userN <= 0 || !CustomerDossierVersions.IsRowVersion(expectedLinkVersion))
            return CustomerDossierResult.Reject("Презаредете страницата и опитайте отново.");

        try
        {
            await using var tx = await AcquireAsync(ct);
            await using var identity = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
                .UseSqlServer(shop.Database.GetDbConnection()).Options);
            await identity.Database.UseTransactionAsync(tx.GetDbTransaction(), ct);
            var customer = await StaffAccessService.FindAuthenticatedUserAsync(identity, actor, ct);
            if (customer == null || customer.N == userN || await CustomerOrderAccess.IsStaffAsync(identity, customer.N, ct) ||
                !await CustomerOrderAccess.SiteMemberships(shop).AnyAsync(link =>
                    link.UserN == customer.N && link.PartnerN == siteN && link.CanManageSiteOrderAccess, ct))
                return CustomerDossierResult.Reject("Нямате право да променяте видимостта за този профил.");

            if (!await identity.Users.AnyAsync(user => user.N == userN && user.IsActive, ct) ||
                await CustomerOrderAccess.IsStaffAsync(identity, userN, ct))
                return CustomerDossierResult.Reject("Профилът вече не е наличен.");

            var link = await FindSiteLinkAsync(userN, siteN, ct);
            var result = await SaveSiteAccessAsync(link, customer, expectedLinkVersion, viewAll, link?.CanManageSiteOrderAccess ?? false, ct);
            if (result.Success) await tx.CommitAsync(ct);
            return result;
        }
        catch (DbUpdateException)
        {
            shop.ChangeTracker.Clear();
            return CustomerDossierResult.Reject("Видимостта е променена междувременно. Презаредете страницата.");
        }
        catch (SqlException ex) when (ex.Number is 1205 or 1222 or 51004)
        {
            shop.ChangeTracker.Clear();
            return CustomerDossierResult.Reject("Данните се обработват от друго действие. Опитайте отново.");
        }
    }

    private Task<PartnerAccountLink?> FindSiteLinkAsync(int userN, int siteN, CancellationToken ct) =>
        CustomerOrderAccess.SiteMemberships(shop).Include(link => link.Partner)
            .SingleOrDefaultAsync(link => link.UserN == userN && link.PartnerN == siteN, ct);

    private async Task<CustomerDossierResult> SaveSiteAccessAsync(PartnerAccountLink? link, ApplicationUser actor,
        string? expectedLinkVersion, bool viewAll, bool manageAccess, CancellationToken ct)
    {
        if (link == null || CustomerDossierVersions.Link(link) != expectedLinkVersion)
            return CustomerDossierResult.Reject("Връзката е променена или прекратена. Презаредете страницата.");
        if (link.CanViewSiteOrders == viewAll && link.CanManageSiteOrderAccess == manageAccess)
            return new(true);

        var before = Snapshot(link.Partner, true, link.CanViewSiteOrders, link.CanManageSiteOrderAccess);
        link.CanViewSiteOrders = viewAll;
        link.CanManageSiteOrderAccess = manageAccess;
        AddEvent(actor, link.UserN, "SiteOrderAccessChanged", "Променена видимост на поръчките за обекта.",
            before: before, after: Snapshot(link.Partner, true, viewAll, manageAccess));
        await shop.SaveChangesAsync(ct);
        return new(true);
    }
}
