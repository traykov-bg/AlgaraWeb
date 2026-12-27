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
    private sealed record CombinedTicket(string Actor, InvoiceRequest Request, bool Zero);
    private ITimeLimitedDataProtector CombinedProtector =>
        protection.CreateProtector("Algara.CombinedInvoice.Preview.v1").ToTimeLimitedDataProtector();

    [HttpGet("combined-invoice"), RequirePermission(PermissionCatalog.Sales.Issue)]
    public async Task<IActionResult> CombinedInvoice(int? recipientN, int? receiptN, [FromQuery] int[] receiptNs,
        int? methodN, CancellationToken ct)
    {
        if (!ModelState.IsValid || receiptN.HasValue && recipientN.HasValue) return BadRequest();
        var page = await queries.CombinedPickerAsync(recipientN, receiptN, receiptNs, methodN, ct);
        return page == null ? RedirectToAction(nameof(Index)) : View(page);
    }

    [HttpPost("combined-invoice/preview"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Sales.Issue)]
    public async Task<IActionResult> PreviewCombinedInvoice([FromForm] int recipientN, [FromForm] int[] receiptNs,
        [FromForm] int? methodN, [FromForm] int[] checkedReceiptNs, CancellationToken ct)
    {
        var selection = new CombinedSelection(receiptNs, checkedReceiptNs);
        if (!ModelState.IsValid || recipientN <= 0 || !selection.IsValid ||
            Request.Form["recipientN"].Count != 1 || Request.Form["methodN"].Count > 1)
            return CombinedProblem(recipientN, "Изберете фирма и поне две различни разписки.", 400);
        var (draft, error) = await queries.CombinedDraftAsync(recipientN, selection, methodN, ct);
        if (draft == null) return CombinedProblem(recipientN, error!, 409);
        if (await access.HasPermissionAsync(User, PermissionCatalog.Sales.Issue, ct))
        {
            var request = new InvoiceRequest(Guid.NewGuid(), draft.CompanyN, null, recipientN,
                draft.MethodN, InvoiceIssuance.Fingerprint(draft), Combined: selection);
            var ticket = new CombinedTicket(User.FindFirstValue(ClaimTypes.NameIdentifier)!, request, draft.Totals.Total == 0);
            draft.IssueToken = CombinedProtector.Protect(JsonSerializer.Serialize(ticket), TimeSpan.FromMinutes(30));
        }
        return View(nameof(Invoice), draft);
    }

    [HttpPost("combined-invoice/issue"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Sales.Issue)]
    public async Task<IActionResult> IssueCombinedInvoice([FromForm] string? token, [FromForm] bool confirmed,
        [FromForm] bool zeroConfirmed, CancellationToken ct)
    {
        if (!ModelState.IsValid || !confirmed || string.IsNullOrWhiteSpace(token) ||
            Request.Form.Any(field => field.Value.Count > 1)) return BadRequest();
        CombinedTicket? ticket;
        try { ticket = JsonSerializer.Deserialize<CombinedTicket>(CombinedProtector.Unprotect(token)); }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        { return CombinedProblem(0, "Прегледът липсва или е изтекъл. Прегледайте фактурата отново.", 400); }
        if (ticket == null || ticket.Actor != User.FindFirstValue(ClaimTypes.NameIdentifier)) return Forbid();
        if (ticket.Request.Combined == null || ticket.Zero && !zeroConfirmed) return BadRequest();
        var (invoiceN, error) = await service.IssueInvoiceAsync(ticket.Request, User, ct);
        if (error != null) return CombinedProblem(ticket.Request.RecipientN, error, 409);
        TempData["InvoiceSaved"] = "Общата фактура е издадена.";
        return RedirectToAction(nameof(IssuedInvoice), new { n = invoiceN });
    }

    private IActionResult CombinedProblem(int recipientN, string message, int status)
    {
        ViewData["CombinedRecipientN"] = recipientN;
        return InvoiceProblem(null, message, status);
    }
}
