using Algara.Data.Data;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.Services;
using Algara.Web.Services.Checkout;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Controllers;

[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("Account/SiteOrderAccess")]
public sealed class CustomerSiteAccessController(ShopDbContext shop, IdentityDbContext identity, CustomerDossierService dossier) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index(int? siteN)
    {
        Response.Headers["Referrer-Policy"] = "no-referrer";
        var ct = HttpContext.RequestAborted;
        var actor = await StaffAccessService.FindAuthenticatedUserAsync(identity, User, ct);
        if (actor == null || await CustomerOrderAccess.IsStaffAsync(identity, actor.N, ct)) return NotFound();

        var sites = await CustomerOrderAccess.SitesAsync(shop, actor.N, ct, managedOnly: true);
        var selected = siteN.HasValue ? sites.Find(site => site.N == siteN.Value) : sites.FirstOrDefault();
        if (selected == null) return NotFound();

        var siteLinks = CustomerOrderAccess.SiteMemberships(shop).Where(link => link.PartnerN == selected.N);
        var links = await siteLinks.Where(link => link.UserN != actor.N &&
                siteLinks.Any(manager => manager.UserN == actor.N && manager.CanManageSiteOrderAccess))
            .Select(link => new { link.UserN, link.CanViewSiteOrders, link.RowVersion }).ToListAsync(ct);
        var byUser = links.ToDictionary(link => link.UserN);
        var userNumbers = byUser.Keys.ToArray();
        var staffRoles = StaffRoles.All.ToArray();
        var members = await identity.Users.AsNoTracking().Where(user => userNumbers.Contains(user.N) && user.IsActive &&
                !identity.UserRoles.Any(role => role.UserN == user.N && staffRoles.Contains(role.Role.Name)))
            .Select(user => new { user.N, user.FirstName, user.LastName }).ToListAsync(ct);
        return View(new CustomerSiteAccessViewModel(sites, selected, members
            .Select(user => new SiteMemberAccess(user.N, (user.FirstName + " " + user.LastName).Trim(),
                byUser[user.N].CanViewSiteOrders, Convert.ToBase64String(byUser[user.N].RowVersion)))
            .OrderBy(user => user.Name).ThenBy(user => user.UserN).ToArray(),
            AccountController.ProfileDisplayName(actor), actor.Email));
    }

    [HttpPost("{siteN:int}"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Update([FromRoute] int siteN, CustomerSiteAccessForm form)
    {
        var ct = HttpContext.RequestAborted;
        var result = ModelState.IsValid
            ? await dossier.SetDelegatedSiteAccessAsync(User, form.UserN, siteN, form.ExpectedVersion, form.ViewAll, ct)
            : CustomerDossierResult.Reject("Презаредете страницата и опитайте отново.");

        if (result.Success) TempData["SiteAccessSaved"] = $"{siteN}/{form.UserN}/{form.ViewAll}";
        else TempData["SiteAccessError"] = result.Error;
        return RedirectToAction(nameof(Index), new { siteN });
    }
}
