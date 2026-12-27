using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;

namespace Algara.Web.Controllers;

public sealed partial class AdminSalesController
{
    private sealed record CancellationTicket(string Actor, CancellationInput Input, string Fingerprint);
    private ITimeLimitedDataProtector CancellationProtector =>
        protection.CreateProtector("Algara.Cancellation.Preview.v1").ToTimeLimitedDataProtector();

    [HttpGet("cancellation"), RequirePermission(PermissionCatalog.Sales.Cancel)]
    public async Task<IActionResult> CancelInvoice(int? n, string? q, string? method, int page, int pageSize,
        string? kind, CancellationToken ct)
    {
        if (!ModelState.IsValid || kind is not (null or "sale" or "advance" or "credit" or "debit")) return BadRequest();
        if (n == null)
        {
            var register = await queries.InvoiceRegisterAsync(q, method, page, pageSize, ct, kind, selectCancellation: true);
            return register == null ? RedirectToAction(nameof(Index)) : View("Invoices", register);
        }
        var context = await queries.CancellationContextAsync(n.Value, null, ct);
        if (context == null) return NotFound();
        if (context.Cancelled) return RedirectToAction(nameof(CancellationHistory), new { n });
        var canReplace = await access.HasPermissionAsync(User, PermissionCatalog.Sales.Issue, ct);
        var form = await queries.CancellationFormAsync(new() { InvoiceN = n.Value }, true, ct, canReplace);
        if (!canReplace && form is { Blocked: null } && form.Original.TypeN is InvoiceType.Credit or InvoiceType.Debit)
            form.Blocked = "За замяна на известие е необходимо и право за издаване.";
        return form == null ? InvoiceProblem(null, "Проверете избрания документ.", 409) : View(form);
    }

    [HttpPost("cancellation/preview"), ValidateAntiForgeryToken]
    [RequirePermission(PermissionCatalog.Sales.Cancel)]
    public async Task<IActionResult> CancelPreview([FromForm, Bind(Prefix = "Input")] CancellationInput input,
        CancellationToken ct)
    {
        if (User.FindFirstValue(ClaimTypes.NameIdentifier) is not { Length: > 0 } actor) return Forbid();
        if (input.IssuesReplacement && !await access.HasPermissionAsync(User, PermissionCatalog.Sales.Issue, ct))
            return Forbid();
        var form = await queries.CancellationFormAsync(input, false, ct);
        if (form == null) return InvoiceProblem(null, "Проверете избрания документ и връзките му.", 409);
        if (!ModelState.IsValid)
            form.Error = "Проверете данните за анулиране, получателя и основанието.";
        else if (form.Blocked == null && form.Error == null && !string.IsNullOrEmpty(form.Fingerprint))
        {
            var ticket = new CancellationTicket(actor, form.Input, form.Fingerprint);
            form.Token = CancellationProtector.Protect(JsonSerializer.Serialize(ticket), TimeSpan.FromMinutes(30));
        }
        return View(nameof(CancelInvoice), form);
    }

    [HttpPost("cancellation/confirm"), ValidateAntiForgeryToken]
    [RequirePermission(PermissionCatalog.Sales.Cancel)]
    public async Task<IActionResult> CancelConfirm([FromForm] string? token, [FromForm] bool confirmed,
        [FromForm] bool protocolChecked, CancellationToken ct)
    {
        if (!confirmed || !ModelState.IsValid || string.IsNullOrWhiteSpace(token)) return BadRequest();
        CancellationTicket? ticket;
        try { ticket = JsonSerializer.Deserialize<CancellationTicket>(CancellationProtector.Unprotect(token)); }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        { return InvoiceProblem(null, "Прегледът липсва или е изтекъл. Прегледайте анулирането отново.", 400); }
        if (ticket == null || ticket.Actor != User.FindFirstValue(ClaimTypes.NameIdentifier)) return Forbid();
        if (ticket.Input.IssuesReplacement && !await access.HasPermissionAsync(User, PermissionCatalog.Sales.Issue, ct))
            return Forbid();
        if (ticket.Input.Journal is not ("yes" or "no") || ticket.Input.Journal == "yes" && !protocolChecked)
            return BadRequest();
        var (n, error) = await service.CancelInvoiceAsync(ticket.Input, ticket.Fingerprint, User, ct);
        if (error != null)
        {
            var form = await queries.CancellationFormAsync(ticket.Input, false, ct);
            if (form == null) return InvoiceProblem(null, error, 409);
            form.Error = error;
            Response.StatusCode = 409;
            return View(nameof(CancelInvoice), form);
        }
        TempData["InvoiceSaved"] = ticket.Input.Kind switch
        {
            "operator" => "Фактурата е анулирана без издаване на нов документ.",
            "duplicate" => "Дублираната фактура е анулирана.",
            _ => "Документът е анулиран и е издаден заместител."
        };
        return RedirectToAction(nameof(CancellationHistory), new { n });
    }

    [HttpGet("cancellation/history")]
    public async Task<IActionResult> CancellationHistory(int n, CancellationToken ct)
    {
        if (!ModelState.IsValid || n <= 0) return BadRequest();
        var page = await queries.CancellationHistoryAsync(n, ct);
        return page == null ? NotFound() : View(page);
    }

    [HttpGet("cancellation/protocol"), RequirePermission(PermissionCatalog.Sales.Print)]
    public async Task<IActionResult> CancellationProtocol(int n, CancellationToken ct)
    {
        if (!ModelState.IsValid || n <= 0) return BadRequest();
        var entry = await queries.CancellationProtocolAsync(n, ct);
        return entry == null ? NotFound() : View(entry);
    }
}
