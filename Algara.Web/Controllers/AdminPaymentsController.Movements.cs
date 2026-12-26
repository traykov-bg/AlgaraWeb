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
        [FromServices] IStringLocalizer<PaymentMovementText> labels, int page = 1,
        int pageSize = ReportPager.DefaultSize, bool allDates = false)
    {
        var ct = HttpContext.RequestAborted;
        filter.ApplyInitialPeriod(PaymentRules.Today(clock),
            allDates || Request.Query.ContainsKey("From") || Request.Query.ContainsKey("To"));
        var methods = await MovementMethodsAsync(ct);
        ValidateMovementFilter(filter, methods, labels);
        return await RenderMovementsAsync(filter, methods, page, ct, ReportPager.Normalize(pageSize));
    }

    [HttpGet("movements/preview")]
    public async Task<IActionResult> PreviewMovements([FromQuery] PaymentMovementFilter filter,
        [FromServices] IStringLocalizer<PaymentMovementText> labels)
    {
        var ct = HttpContext.RequestAborted;
        var methods = await MovementMethodsAsync(ct);
        ValidateMovementFilter(filter, methods, labels);
        if (!ModelState.IsValid) return await RenderMovementsAsync(filter, methods, 1, ct);

        var rows = await PaymentMovements.Rows(MovementQuery(filter)).Take(PaymentMovements.ExportLimit + 1).ToListAsync(ct);
        if (rows.Count > PaymentMovements.ExportLimit)
            return await RenderMovementsAsync(filter, methods, 1, ct);
        return View(new PaymentMovementReport { Filter = filter, Methods = methods, Rows = rows, Totals = PaymentMovementTotals.FromRows(rows) });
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

        var rows = await PaymentMovements.Rows(MovementQuery(filter)).Take(PaymentMovements.ExportLimit + 1).ToListAsync(ct);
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

    private IQueryable<PaymentMovementRow> MovementQuery(PaymentMovementFilter filter)
    {
        var invoices = db.StandalonePayments.AsNoTracking().Where(p => db.OwnCompanyRegisters.Any(r =>
            r.CompanyN == p.StandaloneInvoice.Invoice.CompanyN && r.Company != null &&
            r.Company.IsActive && r.Company.CompanyPartnerN == r.CompanyN));
        return PaymentMovements.Filter(db.OrderPayments.AsNoTracking(), filter, invoices);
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
        int page, CancellationToken ct, int pageSize = ReportPager.DefaultSize)
    {
        if (!ModelState.IsValid) return View("Movements", new PaymentMovementReport { Filter = filter, Methods = methods, PageSize = pageSize });

        var query = MovementQuery(filter);
        var subtotals = await query.GroupBy(p => p.Kind)
            .Select(g => new PaymentMovementSubtotal(g.Key, g.Count(), g.Sum(p => p.Amount))).ToListAsync(ct);
        var totals = new PaymentMovementTotals(subtotals);
        var pages = ReportPager.PageCount(totals.Count, pageSize);
        page = Math.Clamp(page, 1, pages);
        var rows = await PaymentMovements.Rows(query)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var orders = rows.Select(r => r.OrderN).OfType<int>().Distinct().ToList();
        var customers = await db.Orders.AsNoTracking().Where(o => orders.Contains(o.N))
            .ToDictionaryAsync(o => o.N, o => o.ContactName, ct);
        return View("Movements", new PaymentMovementReport
        {
            Filter = filter, Methods = methods, Totals = totals, Rows = rows, Page = page, Pages = pages,
            PageSize = pageSize, Customers = customers
        });
    }
}
