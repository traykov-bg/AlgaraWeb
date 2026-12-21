using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Localization;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace Algara.Web.Controllers;

public sealed partial class AdminPaymentsController
{
    [HttpGet("register"), RequirePermission(PermissionCatalog.Settings.Manage, PermissionCatalog.Partners.View)]
    public async Task<IActionResult> Register([FromQuery] PaymentRegisterFilter filter,
        [FromServices] IStringLocalizer<PaymentMovementText> labels, CancellationToken ct,
        int page = 1, int pageSize = ReportPager.DefaultSize)
    {
        var methods = await MovementMethodsAsync(ct);
        if (filter.From > filter.To) ModelState.AddModelError(nameof(filter.To), labels["DateRangeError"]);
        if (filter.MethodN.HasValue && !methods.Any(m => m.N == filter.MethodN))
            ModelState.AddModelError(nameof(filter.MethodN), labels["MethodError"]);
        if (filter.Kind is { } kind && !Enum.IsDefined(kind)) ModelState.AddModelError(nameof(filter.Kind), labels["KindError"]);

        var company = await db.OwnCompanyRegisters
            .Where(r => r.Company != null && r.Company.IsActive && r.Company.CompanyPartnerN == r.CompanyN)
            .Select(r => new { r.CompanyN, r.Company!.SiteName }).SingleOrDefaultAsync(ct);
        var query = PaymentRegisterQuery.Filter(PaymentRegisterQuery.Rows(db, company?.CompanyN), filter);
        var totals = new PaymentRegisterTotals(ModelState.IsValid ? await PaymentRegisterQuery.Subtotals(query).ToListAsync(ct) : []);
        pageSize = ReportPager.Normalize(pageSize);
        var pages = ReportPager.PageCount(totals.Count, pageSize);
        page = Math.Clamp(page, 1, pages);
        return View(new PaymentRegister
        {
            Filter = filter, Methods = methods, Company = company?.SiteName, Totals = totals,
            Rows = totals.Count > 0 ? await PaymentRegisterQuery.Page(query, page, pageSize).ToListAsync(ct) : [],
            Pager = new ReportPager(nameof(Register), page, pages, totals.Count, pageSize, filter.RouteValues())
        });
    }
}
