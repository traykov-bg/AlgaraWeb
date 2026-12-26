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
    private sealed record StandaloneTicket(string Actor, StandaloneInput Input, string Fingerprint);
    private sealed record HandoverTicket(string Actor, HandoverRequest Request);
    private ITimeLimitedDataProtector StandaloneProtector =>
        protection.CreateProtector("Algara.Standalone.Preview.v1").ToTimeLimitedDataProtector();
    private ITimeLimitedDataProtector HandoverProtector =>
        protection.CreateProtector("Algara.Standalone.Handover.v1").ToTimeLimitedDataProtector();

    [HttpGet("standalone"), RequirePermission(PermissionCatalog.Orders.ChangeStatus)]
    public async Task<IActionResult> Standalone(CancellationToken ct)
    {
        var page = await queries.StandaloneFormAsync(new(), true, ct);
        return page == null ? RedirectToAction(nameof(Index)) : View(page);
    }

    [HttpGet("standalone/recipient"), RequirePermission(PermissionCatalog.Orders.ChangeStatus)]
    public async Task<IActionResult> StandaloneRecipient(int n, CancellationToken ct) =>
        await queries.StandaloneRecipientAsync(n, ct) is { } party ? PartialView("_InvoiceParty", party) : NotFound();

    [HttpGet("standalone/products"), RequirePermission(PermissionCatalog.Orders.ChangeStatus)]
    public async Task<IActionResult> StandaloneProducts(string? q, CancellationToken ct) =>
        Json(await queries.StandaloneProductsAsync(q, ct));

    [HttpPost("standalone/preview"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Orders.ChangeStatus)]
    public async Task<IActionResult> PreviewStandalone([FromForm] StandaloneInput input, CancellationToken ct)
    {
        var form = await queries.StandaloneFormAsync(input, false, ct);
        if (form == null) return InvoiceProblem(null, "Проверете собствената фирма и броя на редовете.", 409);
        if (!ModelState.IsValid)
        {
            form.Preview = null;
            form.Error = "Проверете датите, получателя, количествата и сумите.";
        }
        else if (form.Preview is { } preview)
        {
            var ticket = new StandaloneTicket(User.FindFirstValue(ClaimTypes.NameIdentifier)!, input,
                InvoiceIssuance.Fingerprint(preview));
            preview.IssueToken = StandaloneProtector.Protect(JsonSerializer.Serialize(ticket), TimeSpan.FromMinutes(30));
        }
        return View(nameof(Standalone), form);
    }

    [HttpPost("standalone/issue"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Orders.ChangeStatus)]
    public async Task<IActionResult> IssueStandalone([FromForm] string? token, [FromForm] bool confirmed, CancellationToken ct)
    {
        if (!confirmed || !ModelState.IsValid || string.IsNullOrWhiteSpace(token)) return BadRequest();
        StandaloneTicket? ticket;
        try { ticket = JsonSerializer.Deserialize<StandaloneTicket>(StandaloneProtector.Unprotect(token)); }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        { return InvoiceProblem(null, "Прегледът липсва или е изтекъл. Прегледайте фактурата отново.", 400); }
        if (ticket == null || ticket.Actor != User.FindFirstValue(ClaimTypes.NameIdentifier)) return Forbid();
        var (n, error) = await service.IssueStandaloneAsync(ticket.Input, ticket.Fingerprint, User, ct);
        if (error != null)
        {
            var form = await queries.StandaloneFormAsync(ticket.Input, false, ct);
            if (form == null) return InvoiceProblem(null, error, 409);
            form.Preview = null;
            form.Error = error;
            Response.StatusCode = 409;
            return View(nameof(Standalone), form);
        }
        TempData["InvoiceSaved"] = "Самостоятелната фактура е издадена.";
        return RedirectToAction(nameof(IssuedInvoice), new { n });
    }

    [HttpGet("invoices/{n:int}/handover")]
    [RequirePermission(PermissionCatalog.Orders.Create, PermissionCatalog.Orders.ChangeStatus)]
    public async Task<IActionResult> Handover([FromRoute] int n, int? storeN, CancellationToken ct)
    {
        if (!ModelState.IsValid) return BadRequest();
        var page = await queries.HandoverAsync(n, storeN, ct);
        if (page == null) return NotFound();
        if (page.Error != null) Response.StatusCode = 409;
        else if (await service.PreviewHandoverAsync(page, ct) is { } request)
        {
            var ticket = new HandoverTicket(User.FindFirstValue(ClaimTypes.NameIdentifier)!, request);
            page.Token = HandoverProtector.Protect(JsonSerializer.Serialize(ticket), TimeSpan.FromMinutes(30));
        }
        return View(page);
    }

    [HttpPost("invoices/{n:int}/handover"), ValidateAntiForgeryToken]
    [RequirePermission(PermissionCatalog.Orders.Create, PermissionCatalog.Orders.ChangeStatus)]
    public async Task<IActionResult> IssueHandover([FromRoute] int n, [FromForm] string? token,
        [FromForm] bool confirmed, CancellationToken ct)
    {
        if (!confirmed || !ModelState.IsValid || string.IsNullOrWhiteSpace(token)) return BadRequest();
        HandoverTicket? ticket;
        try { ticket = JsonSerializer.Deserialize<HandoverTicket>(HandoverProtector.Unprotect(token)); }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        { return InvoiceProblem(null, "Прегледът липсва или е изтекъл. Изберете склада отново.", 400); }
        if (ticket == null || ticket.Actor != User.FindFirstValue(ClaimTypes.NameIdentifier)) return Forbid();
        if (ticket.Request.InvoiceN != n) return BadRequest();
        var (documentN, error) = await service.HandoverAsync(ticket.Request, User, ct);
        if (error != null)
        {
            var form = await queries.HandoverAsync(n, ticket.Request.StoreN, ct);
            if (form == null) return InvoiceProblem(null, error, 409);
            form.Error = error;
            Response.StatusCode = 409;
            return View(nameof(Handover), form);
        }
        TempData["SaleSaved"] = "Всички стоки по фактурата са предадени.";
        return RedirectToAction(nameof(Document), new { n = documentN });
    }
}
