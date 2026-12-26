using System.Security.Claims;
using System.Text.Json;
using Algara.Identity.Authorization;
using Algara.Web.Services.Payments;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;

namespace Algara.Web.ViewComponents;

public sealed class CombinedPaymentsViewComponent(PaymentService payments, StaffAccessService access,
    IDataProtectionProvider protection) : ViewComponent
{
    internal static ITimeLimitedDataProtector Protector(IDataProtectionProvider provider) =>
        provider.CreateProtector("Algara.CombinedPayments.v1").ToTimeLimitedDataProtector();

    public async Task<IViewComponentResult> InvokeAsync(int invoiceN)
    {
        var ct = HttpContext.RequestAborted;
        var page = await payments.CombinedAsync(invoiceN, ct);
        if (page == null) return Content("Проверете поръчките по общата фактура.");
        if (page.Due > 0 && UserClaimsPrincipal.FindFirstValue(ClaimTypes.NameIdentifier) is string actor &&
            await access.HasPermissionAsync(UserClaimsPrincipal, PermissionCatalog.Payments.Record, ct))
        {
            var ticket = new CombinedPaymentTicket(Guid.NewGuid(), actor, invoiceN, page.Fingerprint());
            page.Ticket = Protector(protection).Protect(JsonSerializer.Serialize(ticket), TimeSpan.FromMinutes(30));
        }
        return View(page);
    }
}
