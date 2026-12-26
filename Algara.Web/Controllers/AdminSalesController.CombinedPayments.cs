using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Services.Payments;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewComponents;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;

namespace Algara.Web.Controllers;

public sealed partial class AdminSalesController
{
    [HttpPost("invoices/{n:int}/payment"), ValidateAntiForgeryToken]
    [RequirePermission(PermissionCatalog.Payments.Record)]
    public async Task<IActionResult> CombinedPayment([FromRoute] int n, [FromServices] PaymentService payments,
        [FromForm] string? ticket, [FromForm] string? amount, [FromForm] int methodN,
        [FromForm] string? paidOn, [FromForm] string? location, [FromForm] string? note, CancellationToken ct)
    {
        IActionResult ProblemPage(string message)
        {
            Response.StatusCode = 400;
            ViewData["InvoiceN"] = n;
            return View("CombinedPaymentProblem", message);
        }

        if (!ModelState.IsValid || string.IsNullOrWhiteSpace(ticket) || Request.Form.Files.Count != 0 ||
            Request.Form.Any(field => field.Value.Count > 1)) return ProblemPage("Проверете полетата за плащането.");
        CombinedPaymentTicket? request;
        try
        {
            var data = CombinedPaymentsViewComponent.Protector(protection).Unprotect(ticket);
            request = JsonSerializer.Deserialize<CombinedPaymentTicket>(data);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        {
            return ProblemPage("Прегледът на плащането е изтекъл. Отворете фактурата отново.");
        }
        if (request == null || request.InvoiceN != n) return BadRequest();
        if (request.Actor != User.FindFirstValue(ClaimTypes.NameIdentifier)) return Forbid();
        if (!ExternalSaleRules.TryAmount(amount, out var value) || !PaymentRules.Money(value))
            return ProblemPage("Въведете положителна сума до втория знак след запетаята.");
        if (!DateOnly.TryParseExact(paidOn, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return ProblemPage("Въведете датата на плащането.");

        var input = new CombinedPaymentInput(value, methodN, date, location?.Trim() ?? "", note?.Trim());
        var error = await payments.RecordCombinedAsync(request, input, User, ct);
        if (error != null) return ProblemPage(error);
        TempData["InvoiceSaved"] = $"Записано е едно плащане за {value:N2} €.";
        return RedirectToAction(nameof(IssuedInvoice), new { n });
    }
}
