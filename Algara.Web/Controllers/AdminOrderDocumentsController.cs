using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Controllers;

[Authorize(Policy = "Staff")]
[RequirePermission(PermissionCatalog.Settings.Manage)]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
[Route("admin/settings/order-documents")]
public sealed class AdminOrderDocumentsController(ShopDbContext db, WarehousePostingService service,
    StaffAccessService access) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct) => View(await SettingsAsync(ct));

    [HttpPost(""), ValidateAntiForgeryToken]
    public async Task<IActionResult> Index([FromForm] OrderDocumentSettings input, CancellationToken ct)
    {
        if (!ModelState.IsValid || !input.Valid)
            return BadRequest("Проверете избраните настройки. Счетоводните документи изискват складови документи.");
        var (_, error) = await service.SetOrderDocumentsAsync(input, User, ct);
        if (error == null)
        {
            TempData["Success"] = "Настройките за поръчки и документи са запазени за всички обекти на фирмата.";
            if (input.EnablingAccounting && await CanReviewAsync(ct))
                return RedirectToAction(nameof(AdminSalesController.HandoverReviews), "AdminSales");
            return RedirectToAction(nameof(Index));
        }

        Response.StatusCode = StatusCodes.Status409Conflict;
        ModelState.Clear();
        ModelState.AddModelError("", error);
        return View(await SettingsAsync(ct));
    }

    [HttpPost("automation"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Automation([FromForm] OrderAutomationForm input,
        [FromServices] OrderAutomationSettingsService automation, CancellationToken ct)
    {
        if (ModelState.IsValid)
        {
            var error = await automation.SaveAsync(input, User, ct);
            if (error == null)
            {
                TempData["Success"] = "Настройките за автоматични действия са запазени.";
                return RedirectToAction(nameof(Index), null, null, "automation");
            }
            Response.StatusCode = StatusCodes.Status409Conflict;
            ModelState.AddModelError("", error);
        }
        var settings = await SettingsAsync(ct);
        settings.Automation = input;
        ViewData["AutomationError"] = true;
        return View(nameof(Index), settings);
    }

    private async Task<bool> CanReviewAsync(CancellationToken ct) =>
        await access.HasPermissionAsync(User, PermissionCatalog.Sales.View, ct) &&
        await access.HasPermissionAsync(User, PermissionCatalog.Orders.View, ct);

    private async Task<OrderDocumentSettings> SettingsAsync(CancellationToken ct)
    {
        var settings = await (from r in db.OwnCompanyRegisters
               where r.N == OwnCompanyRegister.SingletonN && r.Company != null && r.Company.IsActive
               join a in db.WarehouseActivations on r.CompanyN equals a.CompanyN into activated
               from a in activated.DefaultIfEmpty()
               select new OrderDocumentSettings
               {
                   CompanyN = r.Company!.N, CompanyName = r.Company.SiteName, Active = a != null,
                   StockDocumentsEnabled = a != null && a.StockDocumentsEnabled,
                   AccountingDocumentsEnabled = a != null && a.AccountingDocumentsEnabled,
                   OriginalMode = a == null || !a.StockDocumentsEnabled ? OrderDocumentMode.OrdersOnly :
                       a.AccountingDocumentsEnabled ? OrderDocumentMode.Accounting : OrderDocumentMode.Stock
               }).SingleOrDefaultAsync(ct) ?? new OrderDocumentSettings();
        settings.Automation = OrderAutomationForm.From(await OrderAutomation.SettingsAsync(db, ct));
        if (settings.Active && await CanReviewAsync(ct))
            settings.PendingHandovers = await HandoverReviewQueue.PendingCountAsync(db, settings.CompanyN, ct);
        return settings;
    }
}
