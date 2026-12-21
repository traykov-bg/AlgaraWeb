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
    IStringLocalizer<ServiceProductResources> text, DocumentRegisterService registers,
    IStringLocalizer<DocumentRegisterResources> registerText) : Controller
{
    private const string Editor = "service-registers";
    private bool InlineSave => Request.Headers["X-Algara-Editor"] == Editor;

    private IActionResult InlineErrors()
    {
        var errors = ModelState.Where(pair => pair.Value?.Errors.Count > 0)
            .ToDictionary(pair => pair.Key, pair => pair.Value!.Errors
                .Select(error => string.IsNullOrWhiteSpace(error.ErrorMessage)
                    ? registerText["InlineInvalid"].Value : error.ErrorMessage).Distinct().ToArray());
        return UnprocessableEntity(new { errors });
    }

    private async Task<IActionResult> UpdatedPanelAsync(string partial)
    {
        // Tag helpers must use the newly persisted values and concurrency tokens.
        ModelState.Clear();
        var settings = await LoadAsync();
        if (partial == "_DocumentRegisters" && settings.DocumentRegisters == null ||
            partial == "_RetailPartner" && settings.Retail == null)
            return Forbid();
        Response.Headers["X-Algara-Editor"] = Editor;
        return partial == "_DocumentRegisters"
            ? PartialView(partial, settings.DocumentRegisters)
            : PartialView(partial, settings);
    }

    [HttpGet("")]
    public async Task<IActionResult> Index()
        => View(await LoadAsync());

    [HttpGet("company/search"), RequirePermission(PermissionCatalog.Partners.View)]
    public async Task<IActionResult> CompanySearch(string? q)
        => Json(await registers.SearchAsync(q, HttpContext.RequestAborted));

    [HttpPost("company"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Partners.View)]
    public Task<IActionResult> OwnCompany([Bind(Prefix = "OwnCompany")] OwnCompanyForm form)
        => SaveRegisterAsync("OwnCompany", () => registers.SelectAsync(form, User, HttpContext.RequestAborted));

    [HttpPost("stores"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Partners.View, PermissionCatalog.Partners.Create)]
    public Task<IActionResult> CreateStore([Bind(Prefix = "NewStore")] NewStoreForm form)
        => SaveRegisterAsync("NewStore", () => registers.CreateStoreAsync(form, User, HttpContext.RequestAborted));

    [HttpPost("stores/update"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Partners.View)]
    public Task<IActionResult> UpdateStore([Bind(Prefix = "EditStore")] EditStoreForm form)
        => SaveRegisterAsync("EditStore", () => registers.UpdateStoreAsync(form, User, HttpContext.RequestAborted));

    [HttpPost("invoice-number"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Partners.View)]
    public Task<IActionResult> SetInvoiceNumber([Bind(Prefix = "InitialInvoice")] InitialInvoiceForm form)
        => SaveRegisterAsync("InitialInvoice", () => registers.InitializeAsync(form, User, HttpContext.RequestAborted));

    private async Task<IActionResult> SaveRegisterAsync(string prefix, Func<Task<RegisterError?>> save)
    {
        RegisterError? error = null;
        if (prefix is "NewStore" or "EditStore")
        {
            foreach (var field in new[] { "StoreType", "IncludeInAvailability", "OriginalStoreType", "OriginalIncludeInAvailability", "StoreN" })
            {
                var key = prefix + "." + field;
                if (ModelState[key]?.Errors.Count is not > 0) continue;
                ModelState[key]!.Errors.Clear();
                ModelState.AddModelError(key, registerText[field == "StoreType" ? "InvalidStoreType" : "InvalidStoreSettings"]);
            }
        }
        if (prefix == "InitialInvoice" && ModelState["InitialInvoice.LastNumber"]?.Errors.Count > 0)
        {
            ModelState["InitialInvoice.LastNumber"]!.Errors.Clear();
            ModelState.AddModelError("InitialInvoice.LastNumber", registerText["InvalidInitialNumber"]);
        }
        if (ModelState.IsValid)
        {
            error = await save();
            if (error == null)
            {
                if (InlineSave) return await UpdatedPanelAsync("_DocumentRegisters");
                TempData["DocumentRegisterSaved"] = true;
                return RedirectToAction(nameof(Index), null, null, "document-registers");
            }
            if (error.Key == "Denied") return Forbid();
        }

        // Never carry a draft for one company into a different company's register.
        var settings = await LoadAsync();
        if (settings.DocumentRegisters == null) return Forbid();
        var current = settings.DocumentRegisters.OwnCompany;
        if (ModelState[prefix + ".Version"]?.AttemptedValue != current.Version ||
            prefix != "OwnCompany" && ModelState[prefix + ".CompanyN"]?.AttemptedValue != current.CompanyN?.ToString())
        {
            ModelState.Clear();
            error = new("Version", "StaleRegister");
        }
        if (error != null) ModelState.AddModelError(prefix + "." + error.Field, registerText[error.Key]);
        if (InlineSave) return InlineErrors();
        return View("Index", settings);
    }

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
                if (InlineSave) return await UpdatedPanelAsync("_RetailPartner");
                TempData["ServiceProductsSaved"] = true;
                return RedirectToAction(nameof(Index));
            }
            ModelState.AddModelError("Retail.Code", text[error]);
        }
        if (InlineSave) return InlineErrors();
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
                if (InlineSave) return await UpdatedPanelAsync("_ServiceAssignments");
                TempData["ServiceProductsSaved"] = true;
                return RedirectToAction(nameof(Index));
            }
            foreach (var error in errors) ModelState.AddModelError(error.Field, text[error.MessageKey]);
        }
        if (InlineSave) return InlineErrors();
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
        form.DocumentRegisters = await registers.LoadAsync(
            await access.HasPermissionAsync(User, PermissionCatalog.Partners.Create, ct), ct);
    }
}
