using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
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
    private sealed record ReportTicket(Guid Id, string Actor, int CompanyN, DateOnly Period,
        DateOnly ReviewedOn, string Version);

    private ITimeLimitedDataProtector ReportProtector =>
        protection.CreateProtector("Algara.SalesReport.Review.v1").ToTimeLimitedDataProtector();

    [HttpGet("sales-reports")]
    public async Task<IActionResult> SalesReports(int page, int pageSize, CancellationToken ct)
    {
        if (!ModelState.IsValid) return BadRequest();
        var result = await queries.SalesReportsAsync(page, pageSize, ct);
        return result == null ? RedirectToAction(nameof(Index)) : View(result);
    }

    [HttpGet("sales-report")]
    public async Task<IActionResult> SalesReport(string? month, CancellationToken ct)
    {
        var period = SalesReportRules.First(queries.ReportToday);
        if (!ModelState.IsValid || Request.Query["month"].Count > 1 || month != null &&
            (!DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out period) || period > queries.ReportToday)) return BadRequest();
        return await ReviewReportAsync(period, ct);
    }

    private async Task<IActionResult> ReviewReportAsync(DateOnly period, CancellationToken ct,
        string? error = null, SalesReportRequest? previous = null)
    {
        var data = await queries.SalesReportAsync(period, ct);
        if (data == null) return RedirectToAction(nameof(Index));
        var today = queries.ReportToday;
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var canClose = await access.HasPermissionAsync(User, PermissionCatalog.Sales.Report, ct);
        string? token = null;
        if (data.Number == null && canClose && await OrderDocumentModes.ForRequestAsync(HttpContext) == OrderDocumentMode.Accounting &&
            data.Through == SalesReportRules.Last(period) &&
            data.DepositReviews.All(r => r.Resolved))
        {
            if (previous != null && previous.CompanyN == data.CompanyN)
            {
                var eligible = data.Documents.Where(SalesReportRules.Selectable).Select(d => d.Key);
                data = data with { Omitted = previous.Omitted.Intersect(eligible, StringComparer.Ordinal).ToArray() };
            }
            var ticket = new ReportTicket(Guid.NewGuid(), actor, data.CompanyN, period, today, data.Version);
            token = ReportProtector.Protect(JsonSerializer.Serialize(ticket), TimeSpan.FromMinutes(60));
        }
        var actorKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(actor)));
        if (error != null) Response.StatusCode = StatusCodes.Status409Conflict;
        return View(nameof(SalesReport), new SalesReportPage(data, today, canClose, token, actorKey, error));
    }

    [HttpPost("sales-report/close"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Sales.Report)]
    public async Task<IActionResult> CloseSalesReport([FromForm] string? ticket, [FromForm] string? omitted,
        [FromForm] string? included, [FromForm] bool confirmed, CancellationToken ct)
    {
        if (!ModelState.IsValid || !confirmed || string.IsNullOrEmpty(ticket) || omitted == null || included == null ||
            Request.Form.Any(field => field.Value.Count != 1)) return BadRequest();
        ReportTicket? preview;
        string[]? excluded;
        string[]? selected;
        try
        {
            preview = JsonSerializer.Deserialize<ReportTicket>(ReportProtector.Unprotect(ticket));
            excluded = JsonSerializer.Deserialize<string[]>(omitted);
            selected = JsonSerializer.Deserialize<string[]>(included);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        {
            return BadRequest("Невалиден или изтекъл преглед. Отворете отчета отново.");
        }
        if (preview == null || preview.Actor != User.FindFirstValue(ClaimTypes.NameIdentifier)) return Forbid();
        if (excluded == null || selected == null || excluded.Concat(selected).Any(string.IsNullOrEmpty)) return BadRequest();
        var request = new SalesReportRequest(preview.Id, preview.CompanyN, preview.Period, preview.ReviewedOn,
            preview.Version, excluded, selected);
        var (_, error) = await service.CloseSalesReportAsync(request, User, ct);
        if (error != null) return await ReviewReportAsync(preview.Period, ct, error, request);
        return RedirectToAction(nameof(SalesReport), new { month = SalesReportRules.Month(preview.Period) });
    }
}
