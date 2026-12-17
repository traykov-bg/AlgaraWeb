using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Data;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Checkout;

public sealed record CustomerSite(int N, string Name, string? City, string? Address)
{
    public string Label => string.Join(" · ", new[] { Name, City, Address }
        .Where(value => !string.IsNullOrWhiteSpace(value)));
}

public static class CustomerOrderAccess
{
    public static Task<bool> IsStaffAsync(IdentityDbContext identity, int userN, CancellationToken ct) =>
        identity.StaffMemberships().AnyAsync(role => role.UserN == userN, ct);

    // Both the titular partner and its sites qualify. Access always follows the exact linked PartnerN.
    public static IQueryable<PartnerAccountLink> SiteMemberships(ShopDbContext db) =>
        db.ActivePartnerLinks().Where(link => link.Partner.CompanyPartnerN != null &&
            link.Partner.IsActive && link.Partner.AllowAccountLinks);

    public static Task<List<CustomerSite>> SitesAsync(ShopDbContext db, int userN, CancellationToken ct,
        bool managedOnly = false) =>
        SiteMemberships(db).Where(link => link.UserN == userN && (!managedOnly || link.CanManageSiteOrderAccess))
            .OrderBy(link => link.Partner.SiteName).ThenBy(link => link.PartnerN)
            .Select(link => new CustomerSite(link.PartnerN, link.Partner.SiteName,
                link.Partner.City, link.Partner.Address)).ToListAsync(ct);

    public static Task<bool> HasSharedSiteOrdersAsync(ShopDbContext db, int userN, CancellationToken ct) =>
        SharedSites(db, SiteMemberships(db).Where(link => link.UserN == userN), userN).AnyAsync(ct);

    public static IQueryable<Order> OrderList(ShopDbContext db, int userN, bool mine, int? siteN)
    {
        var orders = db.Orders.AsNoTracking();
        if (mine) return orders.Where(order => order.UserN == userN);

        var sites = SiteMemberships(db).Where(link => link.UserN == userN);
        if (siteN.HasValue) sites = sites.Where(link => link.PartnerN == siteN.Value);
        var sharedSites = SharedSites(db, sites, userN);
        return orders.Where(order => sites.Any(link => link.PartnerN == order.PartnerN) &&
            (order.UserN == userN || sharedSites.Any(link => link.PartnerN == order.PartnerN)));
    }

    public static IQueryable<Order> OrdersForDetails(ShopDbContext db, int userN, bool canUseSiteMemberships)
    {
        var orders = db.Orders.AsNoTracking();
        if (!canUseSiteMemberships) return orders.Where(order => order.UserN == userN);

        var sites = SharedSites(db, SiteMemberships(db).Where(link => link.UserN == userN), userN);
        return orders.Where(order => order.UserN == userN || sites.Any(link => link.PartnerN == order.PartnerN));
    }

    private static IQueryable<PartnerAccountLink> SharedSites(ShopDbContext db, IQueryable<PartnerAccountLink> sites, int userN) =>
        sites.Where(link => link.CanViewSiteOrders && db.PartnerAccountLinks.Any(other =>
            other.PartnerN == link.PartnerN && other.UserN != userN && other.IsActive));
}
