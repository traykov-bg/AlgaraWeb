using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Services;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;

namespace Algara.Web.Controllers;

public sealed partial class AdminSalesController
{
    private ITimeLimitedDataProtector ExternalCreditProtector =>
        protection.CreateProtector("Algara.ExternalCreditNote.Registration.v1").ToTimeLimitedDataProtector();

    [HttpGet("external-credit-notes")]
    public async Task<IActionResult> ExternalCreditNotes(int? orderN, string? q, string? state,
        int page, int pageSize, CancellationToken ct)
    {
        if (!ModelState.IsValid || state is not (null or "waiting" or "all" or "receipts" or "refunds"))
            return BadRequest();
        var result = await queries.CreditNotesAsync(orderN, q, state, page, pageSize, ct);
        ViewData["ExternalCreditNotes"] = true;
        return result == null ? RedirectToAction(nameof(Index)) : View(nameof(CreditNotes), result);
    }

    [HttpGet("external-credit-note")]
    [RequirePermission(PermissionCatalog.Payments.Correct, PermissionCatalog.Orders.ChangeStatus)]
    public async Task<IActionResult> ExternalCreditNote([FromQuery] int? documentN, [FromQuery] long? refundN,
        CancellationToken ct)
    {
        if (!ModelState.IsValid || documentN.HasValue == refundN.HasValue) return BadRequest();
        var (page, error) = await queries.ExternalCreditNoteAsync(documentN, refundN, ct);
        return page == null ? ExternalCreditProblem(error!, 409) : ExternalCreditForm(page);
    }

    private IActionResult ExternalCreditProblem(string message, int status)
    {
        ViewData["ExternalCreditNote"] = true;
        return CreditProblem(message, status);
    }

    private IActionResult ExternalCreditForm(ExternalCreditNotePage page)
    {
        var request = ExternalCreditNoteRules.Request(page, Guid.NewGuid());
        var ticket = new CreditTicket(User.FindFirstValue(ClaimTypes.NameIdentifier)!, request);
        var token = ExternalCreditProtector.Protect(JsonSerializer.Serialize(ticket), TimeSpan.FromMinutes(30));
        return View(nameof(ExternalCreditNote), page with { Token = token });
    }

    [HttpPost("external-credit-note"), ValidateAntiForgeryToken]
    [RequirePermission(PermissionCatalog.Payments.Correct, PermissionCatalog.Orders.ChangeStatus)]
    [RequestSizeLimit(6 * 1024 * 1024)]
    public async Task<IActionResult> RegisterExternalCreditNote([FromQuery] int? documentN, [FromQuery] long? refundN,
        [FromForm] string? token, [FromForm] string? number, [FromForm] string? invoiceDate,
        [FromForm] string? amount, [FromForm] string? reason, [FromForm] IFormFile? original,
        [FromForm] bool confirmed, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || documentN.HasValue == refundN.HasValue ||
            Request.Query["documentN"].Count > 1 || Request.Query["refundN"].Count > 1) return BadRequest();
        CreditTicket? ticket;
        try { ticket = JsonSerializer.Deserialize<CreditTicket>(ExternalCreditProtector.Unprotect(token)); }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        {
            return ExternalCreditProblem("Прегледът липсва или е изтекъл. Изберете корекцията отново.", 400);
        }
        if (ticket == null || ticket.Actor != User.FindFirstValue(ClaimTypes.NameIdentifier)) return Forbid();
        var request = ticket.Request;
        if (request.DocumentN != documentN || request.RefundN != refundN) return BadRequest();

        async Task<IActionResult> ErrorAsync(string message, int status = 400)
        {
            var (page, _) = await queries.ExternalCreditNoteAsync(documentN, refundN, ct);
            if (page == null || page.Note.CompanyN != request.CompanyN)
                return ExternalCreditProblem(message, status);
            Response.StatusCode = status;
            ViewData["ExternalError"] = message;
            return ExternalCreditForm(page);
        }

        if (!ModelState.IsValid || !confirmed || Request.Form["confirmed"].Count != 1 ||
            Request.Form["token"].Count != 1 || Request.Form["number"].Count > 1 ||
            Request.Form["invoiceDate"].Count > 1 || Request.Form["amount"].Count > 1 || Request.Form["reason"].Count > 1)
            return await ErrorAsync("Сверете данните с оригинала и потвърдете свързването.");
        if (!DateOnly.TryParseExact(invoiceDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date))
            return await ErrorAsync("Въведете датата от оригиналното кредитно известие.");
        if (!ExternalSaleRules.TryAmount(amount, out var gross) || gross <= 0)
            return await ErrorAsync("Въведете намалението с ДДС без минус до втория знак след запетаята.");
        if (original == null || Request.Form.Files.Count != 1)
            return await ErrorAsync("Прикачете един оригинал на кредитното известие.");
        PreparedPrivateDocument file;
        try { file = await PrivateDocumentUploads.PrepareOriginalAsync(original, ct); }
        catch (ProductImageValidationException)
        {
            return await ErrorAsync("Изберете валиден PDF или снимка (JPEG, PNG, WebP) до 5 MB.");
        }

        var input = new ExternalCreditNoteInput(number?.Trim() ?? "", date, gross, reason?.Trim() ?? "");
        var result = await service.RegisterExternalCreditNoteAsync(request, input, file, User, ct);
        if (result.Error != null) return await ErrorAsync(result.Error, result.InvalidInput ? 400 : 409);
        TempData["InvoiceSaved"] = "Външното кредитно известие е свързано с корекцията.";
        return RedirectToAction(nameof(IssuedInvoice), new { n = result.InvoiceN });
    }
}
