using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.Authorization;
using Algara.Web.Services.Checkout;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;

namespace Algara.Web.Controllers;

public sealed partial class AdminSalesController
{
    [HttpGet("proformas/{n:int}/order"), RequirePermission(PermissionCatalog.Orders.Create, PermissionCatalog.Partners.View)]
    public async Task<IActionResult> ProformaOrder([FromRoute] int n, [FromServices] StaffOrderService staff,
        [FromServices] IdentityDbContext identity, CancellationToken ct)
    {
        var page = await staff.PrepareProformaOrderAsync(n, null, identity, User, ct);
        if (page == null) return NotFound();
        if (page.Source.ConvertedOrderN.HasValue) return RedirectToAction(nameof(IssuedProforma), new { n });
        if (page.Error != null) Response.StatusCode = 409;
        return View(page);
    }

    [HttpPost("proformas/{n:int}/order"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Orders.Create, PermissionCatalog.Partners.View)]
    public async Task<IActionResult> CreateProformaOrder([FromRoute] int n, [FromForm] ProformaOrderForm input,
        [FromServices] StaffOrderService staff, [FromServices] IdentityDbContext identity, CancellationToken ct)
    {
        var page = await staff.PrepareProformaOrderAsync(n, input, identity, User, ct);
        if (page == null) return NotFound();
        if (page.Source.ConvertedOrderN.HasValue) return RedirectToAction(nameof(IssuedProforma), new { n });
        if (page.Error == null && ModelState.IsValid)
        {
            if (await staff.CreateProformaOrderAsync(page, User, ct) is int orderN)
            {
                TempData["ProformaSaved"] = $"Проформа №{page.Source.Invoice.Number} е свързана с поръчка №{orderN}.";
                return RedirectToAction(nameof(IssuedProforma), new { n });
            }
        }
        ModelState.Remove(nameof(input.CustomerAgreed));
        page.CustomerAgreed = false;
        Response.StatusCode = ModelState.IsValid ? 409 : 400;
        return View(nameof(ProformaOrder), page);
    }
}
