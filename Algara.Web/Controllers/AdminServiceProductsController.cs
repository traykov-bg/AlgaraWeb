using Algara.Data.Data;
using Algara.Data.Models;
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
public sealed class AdminServiceProductsController(ShopDbContext db, ServiceProductSettingsService service,
    IStringLocalizer<ServiceProductResources> text) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index()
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
        await FillAsync(f);
        return View(f);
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

    private async Task FillAsync(ServiceProductSettingsForm form)
    {
        var selected = ServiceProductSettingsService.Rows(form).Where(r => r.ProductN.HasValue).Select(r => r.ProductN!.Value).ToList();
        var products = await db.Products.AsNoTracking().Where(p => p.IsService && p.IsActive || selected.Contains(p.N))
            .OrderBy(p => p.Name).Select(p => new { p.N, p.Sku, p.Name, p.IsService, p.IsActive }).ToListAsync(HttpContext.RequestAborted);
        form.Products = products.Select(p => new SelectListItem($"{p.Sku} — {p.Name}" +
            (p.IsService && p.IsActive ? "" : " (" + text["Unavailable"].Value + ")"), p.N.ToString())).ToList();
        foreach (var n in selected.Except(products.Select(p => p.N)).Distinct())
            form.Products.Add(new SelectListItem(text["MissingProduct", n], n.ToString()));
    }
}
