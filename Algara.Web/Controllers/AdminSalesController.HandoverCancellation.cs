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
    private sealed record HandoverCancellationTicket(string Actor, HandoverCancellationRequest Request);
    private ITimeLimitedDataProtector UndoProtector =>
        protection.CreateProtector("Algara.CancelHandover.v1").ToTimeLimitedDataProtector();

    [HttpGet("{n:int}/cancel-handover")]
    [RequirePermission(PermissionCatalog.Payments.Correct, PermissionCatalog.Orders.ChangeStatus)]
    public async Task<IActionResult> CancelHandover([FromRoute] int n, CancellationToken ct)
    {
        if (User.FindFirstValue(ClaimTypes.NameIdentifier) is not string actor) return Forbid();
        var form = await queries.HandoverCancellationAsync(n, ct);
        if (form == null) return NotFound();
        if (form.Blocked == null)
        {
            var request = new HandoverCancellationRequest(n, form.CompanyN, Guid.NewGuid(),
                SalesQueries.HandoverCancellationFingerprint(form));
            form.Ticket = UndoProtector.Protect(JsonSerializer.Serialize(new HandoverCancellationTicket(actor, request)),
                TimeSpan.FromMinutes(30));
        }
        return View(form);
    }

    [HttpPost("{n:int}/cancel-handover"), ValidateAntiForgeryToken]
    [RequirePermission(PermissionCatalog.Payments.Correct, PermissionCatalog.Orders.ChangeStatus)]
    public async Task<IActionResult> ConfirmCancelHandover([FromRoute] int n, [FromForm] string? ticket,
        [FromForm] string? reason, [FromForm] bool confirmed, CancellationToken ct)
    {
        if (!confirmed || !ModelState.IsValid || string.IsNullOrWhiteSpace(ticket) ||
            string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 250) return BadRequest();
        HandoverCancellationTicket? token;
        try { token = JsonSerializer.Deserialize<HandoverCancellationTicket>(UndoProtector.Unprotect(ticket)); }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        { return InvoiceProblem(null, "Прегледът липсва или е изтекъл. Отворете разписката отново.", 400); }
        if (token == null || token.Actor != User.FindFirstValue(ClaimTypes.NameIdentifier)) return Forbid();
        if (token.Request.DocumentN != n) return BadRequest();
        var (_, error) = await service.CancelHandoverAsync(token.Request, reason, User, ct);
        if (error != null) return InvoiceProblem(null, error, 409);
        TempData["HandoverCancelled"] = "Разписката е анулирана. Поръчката е отново потвърдена. Плащанията са запазени.";
        return RedirectToAction(nameof(Index));
    }
}
