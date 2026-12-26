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

public sealed partial class AdminPaymentsController
{
    private static ITimeLimitedDataProtector StandaloneProtector(IDataProtectionProvider provider) =>
        provider.CreateProtector("Algara.StandalonePayments.v1").ToTimeLimitedDataProtector();

    [HttpGet("invoices"), RequirePermission(PermissionCatalog.Settings.Manage, PermissionCatalog.Partners.View)]
    public async Task<IActionResult> Standalone([FromServices] StaffAccessService access,
        [FromServices] IDataProtectionProvider protection, string? search, CancellationToken ct,
        int page = 1, int pageSize = ReportPager.DefaultSize)
    {
        var report = await service.StandaloneReportAsync(search, page, pageSize, ct);
        if (report != null && User.FindFirstValue(ClaimTypes.NameIdentifier) is string actor &&
            await access.HasPermissionAsync(User, PermissionCatalog.Payments.Record, ct))
        {
            var protector = StandaloneProtector(protection);
            foreach (var row in report.Rows.Where(r => r.Due > 0))
            {
                var ticket = new StandalonePaymentTicket(Guid.NewGuid(), actor, row.InvoiceN, row.Number, row.Fingerprint(report.Methods));
                row.Ticket = protector.Protect(JsonSerializer.Serialize(ticket), TimeSpan.FromMinutes(30));
            }
        }
        return View(report);
    }

    [HttpPost("invoices/{n:int}"), ValidateAntiForgeryToken]
    [RequirePermission(PermissionCatalog.Settings.Manage, PermissionCatalog.Partners.View, PermissionCatalog.Payments.Record)]
    public async Task<IActionResult> RecordStandalone([FromRoute] int n, [FromServices] IDataProtectionProvider protection,
        [FromForm] string? ticket, [FromForm] string? amount, [FromForm] int methodN, [FromForm] string? paidOn,
        [FromForm] string? location, [FromForm] string? note, CancellationToken ct)
    {
        IActionResult ProblemPage(string message)
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return View("StandaloneProblem", message);
        }

        if (!ModelState.IsValid || string.IsNullOrWhiteSpace(ticket) || Request.Form.Files.Count != 0 ||
            Request.Form.Any(field => field.Value.Count > 1)) return ProblemPage("Проверете полетата за плащането.");
        StandalonePaymentTicket? request;
        try
        {
            var data = StandaloneProtector(protection).Unprotect(ticket);
            request = JsonSerializer.Deserialize<StandalonePaymentTicket>(data);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        {
            return ProblemPage("Формулярът за плащане е изтекъл. Отворете го отново.");
        }
        if (request == null || request.InvoiceN != n) return BadRequest();
        if (request.Actor != User.FindFirstValue(ClaimTypes.NameIdentifier)) return Forbid();
        ViewData["InvoiceNumber"] = request.Number;
        if (!ExternalSaleRules.TryAmount(amount, out var value) || !PaymentRules.Money(value))
            return ProblemPage("Въведете положителна сума до втория знак след запетаята.");
        if (!DateOnly.TryParseExact(paidOn, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return ProblemPage("Въведете датата на плащането.");
        var input = new StandalonePaymentInput(value, methodN, date, location?.Trim() ?? "", note?.Trim());
        var error = await service.RecordStandaloneAsync(request, input, User, ct);
        if (error != null) return ProblemPage(error);
        TempData["StandalonePaymentSaved"] = $"Получени {value:N2} € по фактура №{request.Number}.";
        return RedirectToAction(nameof(Standalone), new { search = request.Number });
    }
}
