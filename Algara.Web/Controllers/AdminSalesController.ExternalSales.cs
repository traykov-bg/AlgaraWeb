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
    private sealed record ExternalSaleTicket(string Actor, ExternalSaleRequest Request);
    private ITimeLimitedDataProtector ExternalSaleProtector =>
        protection.CreateProtector("Algara.ExternalSale.Registration.v1").ToTimeLimitedDataProtector();

    [HttpGet("external-sales"), RequirePermission(PermissionCatalog.Sales.Issue)]
    public async Task<IActionResult> ExternalSales(string? q, int page, int pageSize, CancellationToken ct)
    {
        if (!ModelState.IsValid) return BadRequest();
        var sources = await queries.SourcesAsync(SaleSourcePurpose.Invoice, q, page, pageSize, ct, externalSale: true);
        ViewData["ExternalSales"] = true;
        return sources == null ? RedirectToAction(nameof(Index)) : View("Sources", sources);
    }

    [HttpGet("external-sales/{n:int}"), RequirePermission(PermissionCatalog.Sales.Issue)]
    public async Task<IActionResult> ExternalSale([FromRoute] int n, int? recipientN, string? recipientSearch,
        int? methodN, CancellationToken ct)
    {
        if (!ModelState.IsValid) return BadRequest();
        var page = await queries.ExternalSaleAsync(n, recipientN, recipientSearch, methodN, ct);
        return page == null ? NotFound() : await ExternalSaleFormAsync(page, ct);
    }

    private async Task<IActionResult> ExternalSaleFormAsync(ExternalSalePage page, CancellationToken ct)
    {
        var draft = page.Draft;
        draft.Error = ExternalSaleRules.BlockReason(page);
        if (draft.Error == null && string.IsNullOrEmpty(draft.RecipientSearch) &&
            await access.HasPermissionAsync(User, PermissionCatalog.Sales.Issue, ct))
        {
            var ticket = new ExternalSaleTicket(User.FindFirstValue(ClaimTypes.NameIdentifier)!,
                ExternalSaleRules.Request(page, Guid.NewGuid()));
            draft.IssueToken = ExternalSaleProtector.Protect(JsonSerializer.Serialize(ticket), TimeSpan.FromMinutes(30));
        }
        if (draft.UnbilledPayments.Length > 0)
            ViewData["ExternalLinks"] = await queries.PaymentAdvanceLinksAsync(
                draft.UnbilledPayments.Where(p => !p.Transferred).Select(p => p.N), ct);
        return View(nameof(ExternalSale), page);
    }

    [HttpPost("external-sales/{n:int}"), ValidateAntiForgeryToken]
    [RequirePermission(PermissionCatalog.Sales.Issue)]
    [RequestSizeLimit(6 * 1024 * 1024)]
    public async Task<IActionResult> RegisterExternalSale([FromRoute] int n, [FromForm] string? token,
        [FromForm] string? number, [FromForm] string? invoiceDate, [FromForm] string? amount,
        [FromForm] int methodN, [FromForm] string? advanceCheck, [FromForm] bool zeroConfirmed,
        [FromForm] IFormFile? original, [FromForm] bool confirmed, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token)) return BadRequest();
        ExternalSaleTicket? ticket;
        try { ticket = JsonSerializer.Deserialize<ExternalSaleTicket>(ExternalSaleProtector.Unprotect(token)); }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        {
            return InvoiceProblem(null, "Прегледът е изтекъл. Изберете разписката отново.", 400);
        }
        if (ticket == null || ticket.Actor != User.FindFirstValue(ClaimTypes.NameIdentifier)) return Forbid();
        var request = ticket.Request;
        if (request.ReceiptN != n) return BadRequest();

        async Task<IActionResult> ErrorAsync(string message, int status = 400)
        {
            var page = await queries.ExternalSaleAsync(n, request.RecipientN, null, request.MethodN, ct);
            if (page == null || page.Draft.CompanyN != request.CompanyN)
                return InvoiceProblem(null, message, status);
            Response.StatusCode = status;
            ViewData["ExternalError"] = message;
            return await ExternalSaleFormAsync(page, ct);
        }

        if (!ModelState.IsValid || !confirmed || Request.Form["advanceCheck"].Count > 1)
            return await ErrorAsync("Сверете данните с оригинала и потвърдете свързването.");
        if (!DateOnly.TryParseExact(invoiceDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date))
            return await ErrorAsync("Въведете датата от оригиналната фактура.");
        if (!ExternalSaleRules.TryAmount(amount, out var gross))
            return await ErrorAsync("Въведете общата сума с ДДС до втория знак след запетаята.");
        var decisions = new Dictionary<int, string>();
        foreach (var (key, values) in Request.Form.Where(f => f.Key.StartsWith("credit_", StringComparison.Ordinal)))
        {
            if (values.Count != 1 || !int.TryParse(key.AsSpan(7), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
                id <= 0 || !decisions.TryAdd(id, values.ToString()))
                return await ErrorAsync("За всяка кредитна разписка изберете само едно действие.");
        }
        if (original == null || Request.Form.Files.Count != 1)
            return await ErrorAsync("Прикачете един оригинал на фактурата по разписка.");
        PreparedPrivateDocument file;
        try { file = await PrivateDocumentUploads.PrepareOriginalAsync(original, ct); }
        catch (ProductImageValidationException)
        {
            return await ErrorAsync("Изберете валиден PDF или снимка (JPEG, PNG, WebP) до 5 MB.");
        }

        var input = new ExternalSaleInput(number?.Trim() ?? "", date, gross, methodN, advanceCheck == "none",
            zeroConfirmed, decisions);
        var result = await service.RegisterExternalSaleAsync(request, input, file, User, ct);
        if (result.Error != null) return await ErrorAsync(result.Error, result.InvalidInput ? 400 : 409);
        TempData["InvoiceSaved"] = "Външната фактура е свързана със стоковата разписка.";
        return RedirectToAction(nameof(IssuedInvoice), new { n = result.InvoiceN });
    }
}
