using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Services.Shipping;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Algara.Web.Controllers;

[Authorize(Policy = RequirePermissionAttribute.StaffPolicy)]
[RequirePermission(PermissionCatalog.Settings.Manage)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("admin/settings/delivery")]
public sealed class AdminDeliverySettingsController(DeliverySettingsService settings, ISettlementDirectory directory) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index() => View(await settings.GetFormAsync(HttpContext.RequestAborted));

    [HttpGet("settlements")]
    public async Task<IActionResult> Settlements(string? region, string? municipality, string? term, CancellationToken ct = default)
    {
        var (municipalities, places) = await directory.BrowseAsync(region, municipality, term, ct);
        return Json(new
        {
            municipalities,
            places = places.Select(s => new { s.Code, s.Name, s.Type, s.Municipality, s.Region })
        });
    }

    [HttpPost(""), ValidateAntiForgeryToken]
    public async Task<IActionResult> Index(DeliverySettingsForm form)
    {
        if (form.Econt == null || form.Speedy == null || form.Transport == null)
        {
            ModelState.AddModelError(string.Empty, "Липсва част от настройките за доставка. Презаредете страницата.");
            form.Econt ??= new();
            form.Speedy ??= new();
            form.Transport ??= new();
        }
        try
        {
            if (ModelState.IsValid)
            {
                var error = await settings.SaveAsync(User, form, HttpContext.RequestAborted);
                if (error == null)
                {
                    TempData["Success"] = "Настройките за доставка са записани.";
                    return RedirectToAction(nameof(Index));
                }
                ModelState.AddModelError(string.Empty, error);
            }
        }
        finally
        {
            form.Econt.Password = null;
            form.Speedy.Password = null;
            foreach (var key in ModelState.Keys.Where(k => k.EndsWith(".Password", StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                var hadError = ModelState[key]?.Errors.Count > 0;
                ModelState.Remove(key);
                if (hadError) ModelState.AddModelError(string.Empty, "Проверете и въведете отново API паролата (до 1000 знака).");
            }
        }
        const string codes = "Transport.FreeSettlementCodes";
        var restoreCodes = ModelState.TryGetValue(codes, out var selection) && selection.Errors.Count > 0;
        if (restoreCodes)
        {
            // Never render an oversized hidden field as a table or lose the saved list on a partial post.
            ModelState.Remove(codes);
            ModelState.AddModelError(string.Empty, "Списъкът с населени места е непълен или невалиден. Възстановен е записаният списък.");
        }
        await settings.ReloadFormAsync(form, restoreCodes, HttpContext.RequestAborted);
        return View(form);
    }
}
