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
[Route("admin/settings/delivery/timing")]
public sealed class AdminDeliveryTimingController(DeliveryTimingSettingsService settings) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index() => View(await settings.GetFormAsync(HttpContext.RequestAborted));

    [HttpPost(""), ValidateAntiForgeryToken]
    public async Task<IActionResult> Index(DeliveryTimingForm form)
    {
        if (ModelState.IsValid)
        {
            var error = await settings.SaveAsync(User, form, HttpContext.RequestAborted);
            if (error == null)
            {
                TempData["Success"] = "Сроковете са записани и важат за новите поръчки.";
                return RedirectToAction(nameof(Index));
            }
            ModelState.AddModelError(string.Empty, error);
        }
        await settings.PrepareAsync(form, HttpContext.RequestAborted);
        return View(form);
    }
}
