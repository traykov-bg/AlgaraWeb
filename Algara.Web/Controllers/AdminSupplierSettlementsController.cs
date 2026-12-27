using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;

namespace Algara.Web.Controllers;

[Authorize(Policy = "Staff")]
[RequirePermission(PermissionCatalog.Prices.Purchase, PermissionCatalog.Payments.View)]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
[Route("admin/supplier-settlements")]
public sealed class AdminSupplierSettlementsController(SupplierSettlementQueries queries,
    WarehousePostingService posting, IDataProtectionProvider protection) : Controller
{
    private sealed record Ticket(string Actor, SupplierSettlementInput Input, string Fingerprint);
    private ITimeLimitedDataProtector Protector =>
        protection.CreateProtector("Algara.SupplierSettlement.Preview.v1").ToTimeLimitedDataProtector();

    [HttpGet("create"), RequirePermission(PermissionCatalog.Suppliers.Settle)]
    public async Task<IActionResult> Create(int? deliveryN, int? invoiceN, bool offset, CancellationToken ct)
    {
        if (!ModelState.IsValid) return BadRequest();
        var input = new SupplierSettlementInput { DeliveryN = deliveryN, InvoiceN = invoiceN, Offset = offset };
        return await queries.FormAsync(input, true, ct) is { } page ? View(page) : NotFound();
    }

    [HttpPost("preview"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Suppliers.Settle)]
    public async Task<IActionResult> Preview([FromForm] SupplierSettlementInput input, CancellationToken ct)
    {
        if (await queries.FormAsync(input, false, ct) is not { } page) return BadRequest();
        if (!ModelState.IsValid) page.Error = "Проверете сумата, датата и избрания документ.";
        if (page.Error != null) return View(nameof(Create), page);
        var ticket = new Ticket(User.FindFirstValue(ClaimTypes.NameIdentifier)!, input, SupplierSettlementQueries.Fingerprint(page));
        page.Token = Protector.Protect(JsonSerializer.Serialize(ticket), TimeSpan.FromMinutes(30));
        return View(page);
    }

    private Ticket? Read(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        try
        {
            var ticket = JsonSerializer.Deserialize<Ticket>(Protector.Unprotect(token));
            return ticket?.Actor == User.FindFirstValue(ClaimTypes.NameIdentifier) ? ticket : null;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException) { return null; }
    }

    private IActionResult Expired()
    {
        TempData["Error"] = "Прегледът липсва или е изтекъл. Изберете отново сумата за получаване.";
        return RedirectToAction("Index", "AdminWarehouse", new { tab = "debts", state = "refund" });
    }

    [HttpPost("edit"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Suppliers.Settle)]
    public async Task<IActionResult> Edit([FromForm] string? token, CancellationToken ct)
    {
        if (Read(token) is not { } ticket) return Expired();
        return await queries.FormAsync(ticket.Input, false, ct) is { } page ? View(nameof(Create), page) : NotFound();
    }

    [HttpPost("save"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Suppliers.Settle)]
    public async Task<IActionResult> Save([FromForm] string? token, [FromForm] bool confirmed, CancellationToken ct)
    {
        if (Read(token) is not { } ticket) return Expired();
        var input = ticket.Input;
        var ready = ModelState.IsValid && confirmed;
        var error = ready ? (await posting.SettleSupplierAsync(input, ticket.Fingerprint, User, ct)).Error
            : "Прегледайте данните и потвърдете операцията.";
        if (error != null)
        {
            if (await queries.FormAsync(input, false, ct) is not { } page) return NotFound();
            page.Error = error;
            Response.StatusCode = ready ? 409 : 400;
            return View(nameof(Create), page);
        }
        TempData["SupplierSettled"] = input.Offset
            ? "Прихващането е записано по двата документа." : "Получената сума е записана.";
        return RedirectToAction(nameof(History), new { deliveryN = input.DeliveryN, invoiceN = input.InvoiceN });
    }

    [HttpGet("history")]
    public async Task<IActionResult> History(int? deliveryN, int? invoiceN, CancellationToken ct) =>
        ModelState.IsValid && await queries.HistoryAsync(deliveryN, invoiceN, ct) is { } page ? View(page) : NotFound();
}
