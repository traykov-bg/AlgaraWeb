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
    private sealed record ReviewTicket(Guid Id, string Actor, int CompanyN, int OrderN, string Version);

    private ITimeLimitedDataProtector HandoverReviewProtector =>
        protection.CreateProtector("Algara.HandoverReviews.v1").ToTimeLimitedDataProtector();

    [HttpGet("handover-reviews"), RequirePermission(PermissionCatalog.Orders.View)]
    public async Task<IActionResult> HandoverReviews(bool done, int? orderN, int page, CancellationToken ct)
    {
        if (!ModelState.IsValid || orderN <= 0 || page < 0) return BadRequest();
        return await ReviewHandoversAsync(done, orderN, page, null, ct);
    }

    private async Task<IActionResult> ReviewHandoversAsync(bool done, int? orderN, int page, string? error, CancellationToken ct)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(actor)) return Forbid();
        string Protect(int company, int order, string version) =>
            HandoverReviewProtector.Protect(JsonSerializer.Serialize(
                new ReviewTicket(Guid.NewGuid(), actor, company, order, version)), TimeSpan.FromMinutes(30));

        string ProtectDate(int company, int order, string version) =>
            HandoverDateProtector.Protect(JsonSerializer.Serialize(
                new ReviewTicket(Guid.NewGuid(), actor, company, order, version)), TimeSpan.FromMinutes(30));

        var canChangeStatus = await access.HasPermissionAsync(User, PermissionCatalog.Orders.ChangeStatus, ct);
        var model = await queries.HandoverReviewsAsync(done, orderN, page,
            await access.HasPermissionAsync(User, PermissionCatalog.Sales.Handover, ct),
            await access.HasPermissionAsync(User, PermissionCatalog.Warehouse.View, ct),
            await access.HasPermissionAsync(User, PermissionCatalog.Payments.View, ct),
            await access.HasPermissionAsync(User, PermissionCatalog.Sales.Report, ct), Protect, error, ct, canChangeStatus ? ProtectDate : null);
        if (model == null) return error == null ? NotFound() : Conflict(error);
        if (error != null) Response.StatusCode = StatusCodes.Status409Conflict;
        return View(nameof(HandoverReviews), model);
    }

    private ITimeLimitedDataProtector HandoverDateProtector =>
        protection.CreateProtector("Algara.HandoverDate.v1").ToTimeLimitedDataProtector();

    [HttpPost("handover-reviews/date"), ValidateAntiForgeryToken]
    [RequirePermission(PermissionCatalog.Orders.View, PermissionCatalog.Sales.Handover, PermissionCatalog.Orders.ChangeStatus)]
    public async Task<IActionResult> ConfirmHandoverDate([FromForm] string? dateTicket, [FromForm] string? source,
        [FromForm] string? deliveredOn, [FromForm] string? reason, [FromForm] string? verified, CancellationToken ct)
    {
        if (!ModelState.IsValid || string.IsNullOrEmpty(dateTicket) || Request.Form.Any(f => f.Value.Count != 1) ||
            !HandoverDateRules.TryParse(deliveredOn, out var day) ||
            !HandoverDateRules.Valid(source, day, reason, verified == "true"))
            return BadRequest("Изберете дата, посочете основание до 500 знака и потвърдете получаването.");
        ReviewTicket? input;
        try { input = JsonSerializer.Deserialize<ReviewTicket>(HandoverDateProtector.Unprotect(dateTicket)); }
        catch (Exception e) when (e is CryptographicException or JsonException or FormatException)
        { return BadRequest("Невалиден или изтекъл преглед. Отворете поръчката отново."); }
        if (input == null || input.Actor != User.FindFirstValue(ClaimTypes.NameIdentifier)) return Forbid();

        var request = new HandoverDateRequest(input.Id, input.CompanyN, input.OrderN, input.Version, source!, day, reason!, true);
        var (_, error) = await service.ConfirmHandoverDateAsync(request, User, ct);
        if (error != null) return await ReviewHandoversAsync(false, input.OrderN, 1, error, ct);
        TempData["Success"] = $"Датата на доставка по поръчка №{input.OrderN} е потвърдена. Разписката се подготвя отделно.";
        return RedirectToAction(nameof(HandoverReviews), new { orderN = input.OrderN });
    }

    [HttpPost("handover-reviews"), ValidateAntiForgeryToken]
    [RequirePermission(PermissionCatalog.Orders.View, PermissionCatalog.Sales.Handover)]
    public async Task<IActionResult> DecideHandoverReview([FromForm] string? ticket, [FromForm] string? decision,
        [FromForm] string? reason, CancellationToken ct)
    {
        if (!ModelState.IsValid || string.IsNullOrEmpty(ticket) || decision is not ("Leave" or "Reopen" or "Defer") ||
            string.IsNullOrWhiteSpace(reason) || reason.Length > 400 || Request.Form.Any(f => f.Value.Count != 1))
            return BadRequest("Изберете решение и посочете основание до 400 знака.");
        ReviewTicket? input;
        try { input = JsonSerializer.Deserialize<ReviewTicket>(HandoverReviewProtector.Unprotect(ticket)); }
        catch (Exception e) when (e is CryptographicException or JsonException or FormatException)
        { return BadRequest("Невалиден или изтекъл преглед. Отворете поръчката отново."); }
        if (input == null || input.Actor != User.FindFirstValue(ClaimTypes.NameIdentifier)) return Forbid();

        var request = new HandoverReviewRequest(input.Id, input.CompanyN, input.OrderN, input.Version, decision, reason);
        var (_, error) = await service.DecideHandoverReviewAsync(request, User, ct);
        if (error != null) return await ReviewHandoversAsync(false, input.OrderN, 1, error, ct);
        TempData["Success"] = $"Прегледът на поръчка №{input.OrderN} е записан.";
        return RedirectToAction(nameof(HandoverReviews), new { orderN = input.OrderN });
    }
}
