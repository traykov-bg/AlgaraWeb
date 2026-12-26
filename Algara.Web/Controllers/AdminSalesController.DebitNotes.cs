using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;

namespace Algara.Web.Controllers;

public sealed partial class AdminSalesController
{
    private sealed record DebitTicket(string Actor, DebitNoteInput Input, string Fingerprint);
    private ITimeLimitedDataProtector DebitProtector =>
        protection.CreateProtector("Algara.DebitNote.Preview.v1").ToTimeLimitedDataProtector();

    [HttpGet("debit-note"), RequirePermission(PermissionCatalog.Payments.Correct, PermissionCatalog.Orders.ChangeStatus)]
    public async Task<IActionResult> DebitNote(int? invoiceN, int? receiptN, string? q, string? method,
        int page, int pageSize, CancellationToken ct)
    {
        if (!ModelState.IsValid || !invoiceN.HasValue && receiptN.HasValue) return BadRequest();
        if (invoiceN == null)
        {
            var register = await queries.InvoiceRegisterAsync(q, method, page, pageSize, ct, "sale", selectDebit: true);
            return register == null ? RedirectToAction(nameof(Index)) : View("Invoices", register);
        }
        var form = await queries.DebitFormAsync(new() { SourceInvoiceN = invoiceN.Value, ReceiptN = receiptN }, true, ct);
        return form == null ? InvoiceProblem(null, "Проверете фактурата за продажба и избраната разписка.", 409) : View(form);
    }

    [HttpPost("debit-note/preview"), ValidateAntiForgeryToken]
    [RequirePermission(PermissionCatalog.Payments.Correct, PermissionCatalog.Orders.ChangeStatus)]
    public async Task<IActionResult> PreviewDebitNote([FromForm] DebitNoteInput input, CancellationToken ct)
    {
        var form = await queries.DebitFormAsync(input, false, ct);
        if (form == null) return InvoiceProblem(null, "Проверете фактурата и избраната разписка.", 409);
        if (!ModelState.IsValid)
        {
            form.Preview = null;
            form.Error = "Проверете датата, избраните редове и цените.";
        }
        else if (form.Preview != null)
        {
            var ticket = new DebitTicket(User.FindFirstValue(ClaimTypes.NameIdentifier)!, input,
                DebitNoteRules.Fingerprint(form));
            form.Token = DebitProtector.Protect(JsonSerializer.Serialize(ticket), TimeSpan.FromMinutes(30));
        }
        return View(nameof(DebitNote), form);
    }

    [HttpPost("debit-note/issue"), ValidateAntiForgeryToken]
    [RequirePermission(PermissionCatalog.Payments.Correct, PermissionCatalog.Orders.ChangeStatus)]
    public async Task<IActionResult> IssueDebitNote([FromForm] string? token, [FromForm] bool confirmed, CancellationToken ct)
    {
        if (!confirmed || !ModelState.IsValid || string.IsNullOrWhiteSpace(token)) return BadRequest();
        DebitTicket? ticket;
        try { ticket = JsonSerializer.Deserialize<DebitTicket>(DebitProtector.Unprotect(token)); }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        { return InvoiceProblem(null, "Прегледът липсва или е изтекъл. Прегледайте дебитното известие отново.", 400); }
        if (ticket == null || ticket.Actor != User.FindFirstValue(ClaimTypes.NameIdentifier)) return Forbid();
        var (n, error) = await service.IssueDebitNoteAsync(ticket.Input, ticket.Fingerprint, User, ct);
        if (error != null)
        {
            var form = await queries.DebitFormAsync(ticket.Input, false, ct);
            if (form == null) return InvoiceProblem(null, error, 409);
            form.Preview = null;
            form.Error = error;
            Response.StatusCode = 409;
            return View(nameof(DebitNote), form);
        }
        TempData["InvoiceSaved"] = "Дебитното известие е издадено.";
        return RedirectToAction(nameof(IssuedInvoice), new { n });
    }
}
