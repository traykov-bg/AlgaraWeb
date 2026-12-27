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
using Microsoft.Net.Http.Headers;

namespace Algara.Web.Controllers;

public sealed partial class AdminSalesController
{
    private sealed record ExternalAdvanceTicket(string Actor, ExternalAdvanceRequest Request);
    private ITimeLimitedDataProtector ExternalAdvanceProtector =>
        protection.CreateProtector("Algara.ExternalAdvance.Registration.v1").ToTimeLimitedDataProtector();

    [HttpGet("external-advances"), RequirePermission(PermissionCatalog.Sales.Issue)]
    public async Task<IActionResult> ExternalAdvances(int? orderN, string? q, int page, int pageSize, CancellationToken ct)
    {
        if (!ModelState.IsValid) return BadRequest();
        var result = await queries.ExternalAdvancesAsync(orderN, q, page, pageSize, ct);
        ViewData["ExternalAdvances"] = true;
        return result == null ? RedirectToAction(nameof(Index)) : View(nameof(Advances), result);
    }

    [HttpGet("external-advances/check-number")]
    [RequireAnyPermission(PermissionCatalog.Sales.Issue, PermissionCatalog.Sales.Correct)]
    public async Task<IActionResult> CheckExternalAdvanceNumber([FromQuery] string? number, CancellationToken ct)
    {
        if (!ExternalAdvanceRules.ValidNumber(number)) return BadRequest();
        if (await queries.CompanyAsync(ct) is not { } company) return NotFound();
        return Json(new { available = !await queries.InvoiceNumberTakenAsync(company.N, number!, ct) });
    }

    [HttpGet("external-advances/{paymentN:long}"), RequirePermission(PermissionCatalog.Sales.Issue)]
    public async Task<IActionResult> ExternalAdvance([FromRoute] long paymentN, int? recipientN,
        string? recipientSearch, int? methodN, CancellationToken ct)
    {
        if (!ModelState.IsValid) return BadRequest();
        var page = await queries.ExternalAdvanceAsync(paymentN, recipientN, recipientSearch, methodN, ct);
        return page == null ? NotFound() : await ExternalFormAsync(page, ct);
    }

    private async Task<IActionResult> ExternalFormAsync(ExternalAdvancePage page, CancellationToken ct)
    {
        var draft = page.Draft;
        draft.Error = ExternalAdvanceRules.BlockReason(page);
        if (draft.Error == null && string.IsNullOrEmpty(draft.RecipientSearch) &&
            await access.HasPermissionAsync(User, PermissionCatalog.Sales.Issue, ct))
        {
            var ticket = new ExternalAdvanceTicket(User.FindFirstValue(ClaimTypes.NameIdentifier)!,
                ExternalAdvanceRules.Request(page, Guid.NewGuid()));
            draft.IssueToken = ExternalAdvanceProtector.Protect(JsonSerializer.Serialize(ticket), TimeSpan.FromMinutes(30));
        }
        return View(nameof(ExternalAdvance), page);
    }

    [HttpPost("external-advances/{paymentN:long}"), ValidateAntiForgeryToken]
    [RequirePermission(PermissionCatalog.Sales.Issue)]
    [RequestSizeLimit(6 * 1024 * 1024)]
    public async Task<IActionResult> RegisterExternalAdvance([FromRoute] long paymentN, [FromForm] string? token,
        [FromForm] string? number, [FromForm] string? invoiceDate, [FromForm] string? amount,
        [FromForm] IFormFile? original, [FromForm] bool confirmed, [FromForm] int? methodN, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token)) return BadRequest();
        ExternalAdvanceTicket? ticket;
        try { ticket = JsonSerializer.Deserialize<ExternalAdvanceTicket>(ExternalAdvanceProtector.Unprotect(token)); }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        {
            return InvoiceProblem(null, "Прегледът е изтекъл. Изберете плащането отново.", 400);
        }
        if (ticket == null || ticket.Actor != User.FindFirstValue(ClaimTypes.NameIdentifier)) return Forbid();
        var request = ticket.Request;
        if (request.Payment.N != paymentN) return BadRequest();

        async Task<IActionResult> ErrorAsync(string message, int status = 400)
        {
            var page = await queries.ExternalAdvanceAsync(paymentN, request.RecipientN, null, methodN, ct);
            if (page == null || page.Draft.CompanyN != request.CompanyN)
                return InvoiceProblem(null, message, status);
            Response.StatusCode = status;
            ViewData["ExternalError"] = message;
            return await ExternalFormAsync(page, ct);
        }

        if (!ModelState.IsValid || !confirmed)
            return await ErrorAsync("Сверете данните с оригинала и потвърдете свързването.");
        if (!DateOnly.TryParseExact(invoiceDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date))
            return await ErrorAsync("Въведете датата от оригиналната фактура.");
        number = number?.Trim() ?? "";
        if (ExternalAdvanceRules.Validate(request, number, date, amount) is { } problem)
            return await ErrorAsync(problem);
        if (original == null || Request.Form.Files.Count != 1)
            return await ErrorAsync("Прикачете един оригинал на авансовата фактура.");

        PreparedPrivateDocument file;
        try { file = await PrivateDocumentUploads.PrepareOriginalAsync(original, ct); }
        catch (ProductImageValidationException)
        {
            return await ErrorAsync("Изберете валиден PDF или снимка (JPEG, PNG, WebP) до 5 MB.");
        }

        var (invoiceN, error) = await service.RegisterExternalAdvanceAsync(request, number, date, amount, file, User, ct);
        if (error != null) return await ErrorAsync(error, 409);
        TempData["InvoiceSaved"] = "Външната авансова фактура е свързана с плащането.";
        return RedirectToAction(nameof(IssuedInvoice), new { n = invoiceN, methodN });
    }

    [HttpGet("invoices/{n:int}/original"), RequirePermission(PermissionCatalog.Sales.Print)]
    public async Task<IActionResult> ExternalAdvanceFile([FromRoute] int n, CancellationToken ct)
    {
        if (await queries.ExternalOriginalAsync(n, ct) is not { } file ||
            PrivateDocumentUploads.ContentType(Path.GetExtension(file.FileName)) is not { } type)
            return NotFound();

        var disposition = new ContentDispositionHeaderValue("inline");
        disposition.SetHttpFileName(file.FileName);
        Response.GetTypedHeaders().ContentDisposition = disposition;
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers["Content-Security-Policy"] = "frame-ancestors 'none'";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        return File(file.Contents, type, enableRangeProcessing: true);
    }
}
