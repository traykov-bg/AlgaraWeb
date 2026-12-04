using System.Globalization;
using Algara.Data.Models;
using Algara.Web.Localization;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace Algara.Web.Controllers;

public sealed partial class AdminPaymentsController
{
    [HttpGet("movements")]
    public async Task<IActionResult> Movements([FromQuery] PaymentMovementFilter filter,
        [FromServices] IStringLocalizer<PaymentMovementText> labels, int page = 1)
    {
        var ct = HttpContext.RequestAborted;
        var methods = await MovementMethodsAsync(ct);
        ValidateMovementFilter(filter, methods, labels);
        return await RenderMovementsAsync(filter, methods, page, ct);
    }

    [HttpGet("movements/export")]
    public async Task<IActionResult> ExportMovements([FromQuery] PaymentMovementFilter filter,
        [FromServices] IStringLocalizer<PaymentMovementText> labels)
    {
        var ct = HttpContext.RequestAborted;
        var methods = await MovementMethodsAsync(ct);
        ValidateMovementFilter(filter, methods, labels);
        if (!ModelState.IsValid)
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return await RenderMovementsAsync(filter, methods, 1, ct);
        }

        var query = PaymentMovements.Filter(db.OrderPayments.AsNoTracking(), filter);
        var rows = await PaymentMovements.Rows(query).Take(PaymentMovements.ExportLimit + 1).ToListAsync(ct);
        if (rows.Count <= PaymentMovements.ExportLimit)
        {
            try
            {
                var method = methods.SingleOrDefault(m => m.N == filter.MethodN);
                var bytes = PaymentMovements.Export(rows, filter, method == null ? null : PaymentMovementText.MethodName(method), labels);
                var date = PaymentRules.Today(clock).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"algara-payment-movements-{date}.xlsx");
            }
            catch (InvalidDataException)
            {
                ViewData["ExportError"] = labels["ExportDataError"].Value;
            }
        }
        else
        {
            ViewData["ExportError"] = labels["ExportLimit", PaymentMovements.ExportLimit].Value;
        }

        Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        return await RenderMovementsAsync(filter, methods, 1, ct);
    }

    private Task<List<PaymentMethod>> MovementMethodsAsync(CancellationToken ct)
        => db.PaymentMethods.AsNoTracking().OrderBy(m => m.Name).ToListAsync(ct);

    private void ValidateMovementFilter(PaymentMovementFilter filter, IReadOnlyList<PaymentMethod> methods,
        IStringLocalizer<PaymentMovementText> labels)
    {
        if (filter.From > filter.To) ModelState.AddModelError(nameof(filter.To), labels["DateRangeError"]);
        if (filter.MethodN.HasValue && !methods.Any(m => m.N == filter.MethodN))
            ModelState.AddModelError(nameof(filter.MethodN), labels["MethodError"]);
        if (filter.Kind is { } kind && !Enum.IsDefined(kind)) ModelState.AddModelError(nameof(filter.Kind), labels["KindError"]);
        if (filter.OrderN is <= 0) ModelState.AddModelError(nameof(filter.OrderN), labels["OrderError"]);
        filter.Location = string.IsNullOrWhiteSpace(filter.Location) ? null : filter.Location.Trim();
        if (filter.Location?.Length > 200) ModelState.AddModelError(nameof(filter.Location), labels["LocationError"]);
    }

    private async Task<IActionResult> RenderMovementsAsync(PaymentMovementFilter filter, IReadOnlyList<PaymentMethod> methods,
        int page, CancellationToken ct)
    {
        if (!ModelState.IsValid) return View("Movements", new PaymentMovementReport { Filter = filter, Methods = methods });

        var query = PaymentMovements.Filter(db.OrderPayments.AsNoTracking(), filter);
        var subtotals = await query.GroupBy(p => p.Kind)
            .Select(g => new PaymentMovementSubtotal(g.Key, g.Count(), g.Sum(p => p.Amount))).ToListAsync(ct);
        var totals = new PaymentMovementTotals(subtotals);
        var pages = Math.Max(1, (int)Math.Ceiling(totals.Count / (double)PaymentMovements.PageSize));
        page = Math.Clamp(page, 1, pages);
        var rows = await PaymentMovements.Rows(query)
            .Skip((page - 1) * PaymentMovements.PageSize).Take(PaymentMovements.PageSize).ToListAsync(ct);
        return View("Movements", new PaymentMovementReport
        {
            Filter = filter, Methods = methods, Totals = totals, Rows = rows, Page = page, Pages = pages
        });
    }
}
