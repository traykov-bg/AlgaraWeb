using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Localization;
using Algara.Web.Services;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace Algara.Web.Controllers;

[Authorize(Policy = "Staff")]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
[Route("admin/service-products")]
[RequirePermission("Settings.Manage")]
public sealed class AdminServiceProductsController(ShopDbContext db, ServiceProductSettingsService service, StaffAccessService access,
    IStringLocalizer<ServiceProductResources> text) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index()
        => View(await LoadAsync());

    [HttpGet("retail-partner/search"), RequirePermission(PermissionCatalog.Partners.View)]
    public async Task<IActionResult> RetailPartnerSearch(string? q)
    {
        var term = PartnerCatalogRules.Key(q);
        if (term is not { Length: >= 2 and <= 100 }) return Json(Array.Empty<object>());
        return Json(await RetailPartnerRegistry.Eligible(db).AsNoTracking()
            .Where(p => p.Code.Contains(term) || p.NormalizedSiteName.Contains(term))
            .OrderByDescending(p => p.Code == term).ThenByDescending(p => p.NormalizedSiteName.StartsWith(term))
            .ThenBy(p => p.SiteName).ThenBy(p => p.N).Take(10)
            .Select(p => new { code = p.Code, name = p.SiteName }).ToListAsync(HttpContext.RequestAborted));
    }

    [HttpPost("retail-partner"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Partners.View)]
    public async Task<IActionResult> RetailPartner([Bind(Prefix = "Retail")] RetailPartnerSettingsForm form)
    {
        if (ModelState.IsValid)
        {
            var error = await service.SaveRetailPartnerAsync(form, User, HttpContext.RequestAborted);
            if (error == null)
            {
                TempData["ServiceProductsSaved"] = true;
                return RedirectToAction(nameof(Index));
            }
            ModelState.AddModelError("Retail.Code", text[error]);
        }
        return View("Index", await LoadAsync(form));
    }

    private async Task<ServiceProductSettingsForm> LoadAsync(RetailPartnerSettingsForm? draft = null)
    {
        var rows = await db.ServiceProductRegisters.AsNoTracking().ToDictionaryAsync(r => r.Register, HttpContext.RequestAborted);
        var f = new ServiceProductSettingsForm
        {
            DeliveryProductN = rows[ServiceProductRoles.Delivery].ProductN,
            AssemblyProductN = rows[ServiceProductRoles.Assembly].ProductN,
            AdditionalProductN = rows[ServiceProductRoles.Additional].ProductN,
            DeliveryVersion = Convert.ToBase64String(rows[ServiceProductRoles.Delivery].RowVersion),
            AssemblyVersion = Convert.ToBase64String(rows[ServiceProductRoles.Assembly].RowVersion),
            AdditionalVersion = Convert.ToBase64String(rows[ServiceProductRoles.Additional].RowVersion)
        };
        await FillAsync(f, draft);
        return f;
    }

    [HttpPost(""), ValidateAntiForgeryToken]
    public async Task<IActionResult> Index(ServiceProductSettingsForm form)
    {
        if (ModelState.IsValid)
        {
            var errors = await service.SaveAsync(form, User, HttpContext.RequestAborted);
            if (errors.Count == 0)
            {
                TempData["ServiceProductsSaved"] = true;
                return RedirectToAction(nameof(Index));
            }
            foreach (var error in errors) ModelState.AddModelError(error.Field, text[error.MessageKey]);
        }
        await FillAsync(form);
        return View(form);
    }

    private async Task FillAsync(ServiceProductSettingsForm form, RetailPartnerSettingsForm? draft = null)
    {
        var selected = ServiceProductSettingsService.Rows(form).Where(r => r.ProductN.HasValue).Select(r => r.ProductN!.Value).ToList();
        var products = await db.Products.AsNoTracking().Where(p => p.IsService && p.IsActive || selected.Contains(p.N))
            .OrderBy(p => p.Name).Select(p => new { p.N, p.Sku, p.Name, p.IsService, p.IsActive }).ToListAsync(HttpContext.RequestAborted);
        form.Products = products.Select(p => new SelectListItem($"{p.Sku} — {p.Name}" +
            (p.IsService && p.IsActive ? "" : " (" + text["Unavailable"].Value + ")"), p.N.ToString())).ToList();
        foreach (var n in selected.Except(products.Select(p => p.N)).Distinct())
            form.Products.Add(new SelectListItem(text["MissingProduct", n], n.ToString()));

        var ct = HttpContext.RequestAborted;
        if (!await access.HasPermissionAsync(User, PermissionCatalog.Partners.View, ct)) return;
        var register = await db.RetailPartnerRegisters.AsNoTracking().SingleAsync(r => r.N == RetailPartnerRegister.SingletonN, ct);
        var current = await RetailPartnerRegistry.ResolveAsync(db, ct);
        form.Retail = draft ?? new RetailPartnerSettingsForm {
            Code = current?.Code, Version = Convert.ToBase64String(register.RowVersion)
        };
        form.Retail.CurrentName = current?.SiteName;
        form.Retail.CurrentCode = current?.Code;
        form.Retail.ByName = register.PartnerN == null;
    }
}
