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
    private sealed record ProformaTicket(string Actor, ProformaInput Input, string Fingerprint);
    private ITimeLimitedDataProtector ProformaProtector =>
        protection.CreateProtector("Algara.Proforma.Preview.v1").ToTimeLimitedDataProtector();

    [HttpGet("proforma"), RequirePermission(PermissionCatalog.Orders.ChangeStatus)]
    public async Task<IActionResult> Proforma(int? orderN, bool standalone, int? copyN, string? q,
        int page, int pageSize, CancellationToken ct)
    {
        if (!ModelState.IsValid || orderN.HasValue && (standalone || copyN.HasValue)) return BadRequest();
        var form = orderN.HasValue || standalone || copyN.HasValue
            ? await queries.NewProformaAsync(orderN, copyN, ct)
            : await queries.ProformaSourcesAsync(q, page, pageSize, ct);
        if (form != null) return View(form);
        return InvoiceProblem(null, "Проверете собствената фирма, статуса на поръчката и дали тя вече има разписка.", 409);
    }

    [HttpPost("proforma/preview"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Orders.ChangeStatus)]
    public async Task<IActionResult> PreviewProforma([FromForm] ProformaInput input, CancellationToken ct)
    {
        var form = await queries.ProformaFormAsync(input, false, ct);
        if (form == null) return InvoiceProblem(null, "Проверете фирмата, поръчката и броя на редовете.", 409);
        if (!ModelState.IsValid)
        {
            form.Preview = null;
            form.Error = "Проверете срока, получателя, количествата и сумите.";
        }
        else if (form.Preview is { } preview)
        {
            var ticket = new ProformaTicket(User.FindFirstValue(ClaimTypes.NameIdentifier)!, input,
                InvoiceIssuance.Fingerprint(preview));
            preview.IssueToken = ProformaProtector.Protect(JsonSerializer.Serialize(ticket), TimeSpan.FromMinutes(30));
        }
        return View(nameof(Proforma), form);
    }

    [HttpPost("proforma/issue"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Orders.ChangeStatus)]
    public async Task<IActionResult> IssueProforma([FromForm] string? token, [FromForm] bool confirmed, CancellationToken ct)
    {
        if (!confirmed || !ModelState.IsValid || string.IsNullOrWhiteSpace(token)) return BadRequest();
        ProformaTicket? ticket;
        try { ticket = JsonSerializer.Deserialize<ProformaTicket>(ProformaProtector.Unprotect(token)); }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        { return InvoiceProblem(null, "Прегледът липсва или е изтекъл. Прегледайте проформата отново.", 400); }
        if (ticket == null || ticket.Actor != User.FindFirstValue(ClaimTypes.NameIdentifier)) return Forbid();
        var (n, error) = await service.IssueProformaAsync(ticket.Input, ticket.Fingerprint, User, ct);
        if (error != null)
        {
            var form = await queries.ProformaFormAsync(ticket.Input, false, ct);
            if (form == null) return InvoiceProblem(null, error, 409);
            form.Preview = null;
            form.Error = error;
            Response.StatusCode = 409;
            return View(nameof(Proforma), form);
        }
        TempData["ProformaSaved"] = "Проформата е издадена.";
        return RedirectToAction(nameof(IssuedProforma), new { n });
    }

    [HttpGet("proformas")]
    public async Task<IActionResult> Proformas(string? q, string? status, int? orderN, int page, int pageSize, CancellationToken ct)
    {
        if (!ModelState.IsValid || status is not (null or "Valid" or "Expired" or "Converted")) return BadRequest();
        var register = await queries.ProformaRegisterAsync(q, status, orderN, page, pageSize, ct);
        return register == null ? RedirectToAction(nameof(Index)) : View(register);
    }

    [HttpGet("proformas/{n:int}")]
    public async Task<IActionResult> IssuedProforma([FromRoute] int n, CancellationToken ct) =>
        await queries.IssuedProformaAsync(n, ct) is { } issued ? View(issued) : NotFound();
}
