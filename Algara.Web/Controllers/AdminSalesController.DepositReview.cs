using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Services.Payments;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;

namespace Algara.Web.Controllers;

public sealed partial class AdminSalesController
{
    private sealed record DepositTicket(Guid Id, string Actor, int CompanyN, DateOnly Month,
        int OrderN, DateOnly Today, string Version);

    private ITimeLimitedDataProtector DepositProtector =>
        protection.CreateProtector("Algara.DepositReview.v1").ToTimeLimitedDataProtector();

    [HttpGet("sales-report/deposits"), RequirePermission(PermissionCatalog.Sales.Report)]
    public async Task<IActionResult> DepositReview(string? month, int orderN, CancellationToken ct)
    {
        if (!ModelState.IsValid || orderN <= 0 || Request.Query["month"].Count != 1 || Request.Query["orderN"].Count != 1 ||
            !DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var period)) return BadRequest();
        return await ReviewDepositAsync(period, orderN, ct);
    }

    private async Task<IActionResult> ReviewDepositAsync(DateOnly month, int orderN, CancellationToken ct,
        string? error = null)
    {
        var data = await queries.SalesReportAsync(month, ct, orderN);
        if (data == null) return NotFound();
        string? token = null;
        if (data.Number == null)
        {
            var ticket = new DepositTicket(Guid.NewGuid(), User.FindFirstValue(ClaimTypes.NameIdentifier)!,
                data.CompanyN, month, orderN, queries.ReportToday, data.Version);
            token = DepositProtector.Protect(JsonSerializer.Serialize(ticket), TimeSpan.FromMinutes(60));
        }
        var showNotes = await access.HasPermissionAsync(User, PermissionCatalog.Payments.View, ct) &&
            await access.HasPermissionAsync(User, PermissionCatalog.Orders.View, ct);
        var page = await queries.DepositPageAsync(data, month, orderN, showNotes, token, error, ct);
        if (error != null) Response.StatusCode = StatusCodes.Status409Conflict;
        if (page == null)
            return error == null ? NotFound() : await ReviewReportAsync(month, ct, error);
        return View(nameof(DepositReview), page);
    }

    [HttpPost("sales-report/deposits/resolve"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Sales.Report)]
    public async Task<IActionResult> ResolveDepositReview([FromForm] string? ticket, [FromForm] string? choices,
        [FromForm] string? settlement, [FromForm] string? note, [FromForm] string? refundDate,
        [FromForm] string? refundAmount, [FromForm] bool confirmed, [FromForm] bool reopen, CancellationToken ct)
    {
        if (!ModelState.IsValid || !confirmed || string.IsNullOrEmpty(ticket) ||
            Request.Form.Any(f => f.Value.Count != 1) || !reopen && choices == null) return BadRequest();
        DepositTicket? preview;
        DepositChoice[]? selected;
        try
        {
            preview = JsonSerializer.Deserialize<DepositTicket>(DepositProtector.Unprotect(ticket));
            selected = choices == null ? [] : JsonSerializer.Deserialize<DepositChoice[]>(choices, JsonSerializerOptions.Web);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        {
            return BadRequest("Невалиден или изтекъл преглед. Отворете поръчката отново.");
        }
        if (preview == null || preview.Actor != User.FindFirstValue(ClaimTypes.NameIdentifier)) return Forbid();
        if (selected == null || selected.Any(s => s == null)) return BadRequest();
        DateOnly? day = null;
        decimal amount = 0;
        if (refundDate != null)
        {
            if (!DateOnly.TryParseExact(refundDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var parsed)) return BadRequest();
            day = parsed;
        }
        if (refundAmount != null && (!PaymentService.Parse(refundAmount, out amount) || amount <= 0 ||
            decimal.Round(amount, 2) != amount)) return BadRequest();
        var request = new DepositReviewRequest(preview.Id, preview.CompanyN, preview.OrderN, preview.Month,
            preview.Today, preview.Version, reopen, selected, settlement?.Trim(), note?.Trim(), day, amount);
        var (_, error) = await service.ResolveDepositReviewAsync(request, User, ct);
        if (error != null) return await ReviewDepositAsync(preview.Month, preview.OrderN, ct, error);
        return RedirectToAction(nameof(SalesReport), new { month = SalesReportRules.Month(preview.Month) });
    }
}
