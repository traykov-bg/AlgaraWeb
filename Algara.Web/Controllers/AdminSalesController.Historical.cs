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
    private const string HistoricalRoute = "historical-invoice/{n:int}";
    private const string HistoricalInvalid = "Невалиден или изтекъл преглед. Отворете разписката отново.";

    private ITimeLimitedDataProtector HistoricalProtector<T>() =>
        protection.CreateProtector("Algara.HistoricalInvoice.v1", typeof(T).Name).ToTimeLimitedDataProtector();

    private string ProtectHistorical<T>(T value) =>
        HistoricalProtector<T>().Protect(JsonSerializer.Serialize(value), TimeSpan.FromMinutes(30));

    private T? ReadHistorical<T>(string? token) where T : class
    {
        if (string.IsNullOrEmpty(token)) return null;
        try { return JsonSerializer.Deserialize<T>(HistoricalProtector<T>().Unprotect(token)); }
        catch (Exception e) when (e is CryptographicException or JsonException or FormatException) { return null; }
    }

    private bool HistoricalForm(params string[] fields) =>
        ModelState.IsValid && Request.Form.All(f => f.Value.Count == 1 &&
            (f.Key == "__RequestVerificationToken" || fields.Contains(f.Key, StringComparer.OrdinalIgnoreCase)));

    private async Task<HistoricalEvidence?> HistoricalPageAsync(int receiptN, int? recipientN, string? search,
        CancellationToken ct) => await queries.HistoricalAsync(receiptN, recipientN, search,
            await access.HasPermissionAsync(User, PermissionCatalog.Sales.Report, ct), ct);

    [HttpGet(HistoricalRoute)]
    [RequirePermission(PermissionCatalog.Sales.Issue, PermissionCatalog.Orders.View, PermissionCatalog.Payments.View)]
    public async Task<IActionResult> HistoricalInvoice([FromRoute] int n, string? mode, int? recipientN,
        string? recipientSearch, CancellationToken ct)
    {
        if (!ModelState.IsValid || n <= 0 || recipientN <= 0 || recipientSearch?.Length > 120 ||
            mode is not (null or "Unknown" or "New" or "External")) return BadRequest();
        if (User.FindFirstValue(ClaimTypes.NameIdentifier) is not { Length: > 0 } actor) return Forbid();
        var data = await HistoricalPageAsync(n, recipientN, recipientSearch, ct);
        if (data == null) return NotFound();
        var page = data.Page;
        var ticket = new HistoricalTicket(Guid.NewGuid(), actor, page.Draft.CompanyN, n, page.Draft.RecipientN, data.Version);
        return View(page with
        {
            Ticket = page.Existing == null ? ProtectHistorical(ticket) : null,
            Mode = mode ?? "Unknown", Input = new() { Mode = mode, MethodN = page.Draft.MethodN }
        });
    }

    [HttpPost(HistoricalRoute + "/preview"), ValidateAntiForgeryToken]
    [RequirePermission(PermissionCatalog.Sales.Issue, PermissionCatalog.Orders.View, PermissionCatalog.Payments.View)]
    public async Task<IActionResult> PreviewHistoricalInvoice([FromRoute] int n, [FromForm] string? ticket,
        [FromForm] HistoricalInvoiceInput input, CancellationToken ct)
    {
        if (!HistoricalForm("ticket", "mode", "methodN", "taxDate", "period", "note", "proof", "terms",
            "number", "invoiceDate", "amount") || Request.Form.Files.Count != 0 ||
            ReadHistorical<HistoricalTicket>(ticket) is not { } source || n != source.ReceiptN)
            return BadRequest(HistoricalInvalid);
        if (source.Actor != User.FindFirstValue(ClaimTypes.NameIdentifier)) return Forbid();
        var data = await HistoricalPageAsync(n, source.RecipientN, null, ct);
        if (data == null || !data.Matches(source)) return Conflict(HistoricalInvoiceRules.Changed);

        var page = data.Page with { Mode = input.Mode is "New" or "External" ? input.Mode : "Unknown",
            Ticket = ticket, Input = input };
        var (decision, error) = HistoricalInvoiceRules.Check(data, input);
        if (decision?.External is { } external && await queries.InvoiceNumberTakenAsync(source.CompanyN, external.Number, ct))
            error = $"№{external.Number} вече е използван за фактура или известие на фирмата.";
        if (decision == null || error != null)
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return View(nameof(HistoricalInvoice), page with { Error = error });
        }
        var request = new HistoricalRequest(source, input);
        return View(nameof(HistoricalInvoice), page with { Draft = decision.Sale, IssueToken = ProtectHistorical(request) });
    }

    [HttpPost(HistoricalRoute + "/confirm"), ValidateAntiForgeryToken, RequestSizeLimit(6 * 1024 * 1024)]
    [RequirePermission(PermissionCatalog.Sales.Issue, PermissionCatalog.Orders.View, PermissionCatalog.Payments.View)]
    public async Task<IActionResult> ConfirmHistoricalInvoice([FromRoute] int n, [FromForm] string? token,
        [FromForm] string? confirmed, [FromForm] IFormFile? original, CancellationToken ct)
    {
        if (!HistoricalForm("token", "confirmed") || confirmed != "true" ||
            ReadHistorical<HistoricalRequest>(token) is not { } request || request.Ticket.ReceiptN != n)
            return BadRequest(HistoricalInvalid);
        if (request.Ticket.Actor != User.FindFirstValue(ClaimTypes.NameIdentifier)) return Forbid();
        PreparedPrivateDocument? file = null;
        if (request.Input.Mode == "External")
        {
            if (original == null || Request.Form.Files.Count != 1)
                return await HistoricalFileErrorAsync(request, token!, ct);
            try { file = await PrivateDocumentUploads.PrepareOriginalAsync(original, ct); }
            catch (ProductImageValidationException) { return await HistoricalFileErrorAsync(request, token!, ct); }
        }
        else if (Request.Form.Files.Count != 0) return BadRequest(HistoricalInvalid);

        var (invoiceN, error) = await service.ConfirmHistoricalAsync(request, file, User, ct);
        if (error != null) return Conflict(error);
        TempData["InvoiceSaved"] = file == null ? "Фактурата е издадена по същата продажба."
            : "Външната фактура е свързана със стоковата разписка.";
        return RedirectToAction(nameof(IssuedInvoice), new { n = invoiceN });
    }

    private async Task<IActionResult> HistoricalFileErrorAsync(HistoricalRequest request, string token, CancellationToken ct)
    {
        var ticket = request.Ticket;
        var data = await HistoricalPageAsync(ticket.ReceiptN, ticket.RecipientN, null, ct);
        if (data == null || !data.Matches(ticket) ||
            HistoricalInvoiceRules.Check(data, request.Input).Decision is not { } decision)
            return Conflict(HistoricalInvoiceRules.Changed);
        Response.StatusCode = StatusCodes.Status400BadRequest;
        return View(nameof(HistoricalInvoice), data.Page with
        {
            Mode = "External", Input = request.Input, Draft = decision.Sale, IssueToken = token,
            Error = "Прикачете един оригинал на фактурата във формат PDF, JPEG, PNG или WebP до 5 MB."
        });
    }

    [HttpPost(HistoricalRoute + "/defer"), ValidateAntiForgeryToken]
    [RequirePermission(PermissionCatalog.Sales.Issue, PermissionCatalog.Orders.View, PermissionCatalog.Payments.View)]
    public async Task<IActionResult> DeferHistoricalInvoice([FromRoute] int n, [FromForm] string? ticket,
        [FromForm] string? reason, CancellationToken ct)
    {
        if (!HistoricalForm("ticket", "reason") || !HistoricalInvoiceRules.ValidNote(reason) || Request.Form.Files.Count != 0 ||
            ReadHistorical<HistoricalTicket>(ticket) is not { } source || n != source.ReceiptN)
            return BadRequest("Отворете прегледа отново и посочете основание до 400 знака.");
        if (source.Actor != User.FindFirstValue(ClaimTypes.NameIdentifier)) return Forbid();
        var (_, error) = await service.DeferHistoricalAsync(source, reason!, User, ct);
        if (error != null) return Conflict(error);
        TempData["Success"] = "Основанието за сверка е записано.";
        return RedirectToAction(nameof(HistoricalInvoice), new { n });
    }
}
