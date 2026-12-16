using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace Algara.Web.Services;

// Request scoped. Menu, notifications and dashboard share the same permission-filtered totals.
public sealed class AdminWorkload(ShopDbContext db, StaffAccessService access, TimeProvider clock)
{
    private Task<AdminTaskCounts>? counts;

    public Task<AdminTaskCounts> GetAsync(ClaimsPrincipal user, CancellationToken ct) =>
        counts ??= LoadAsync(user, ct);

    private async Task<AdminTaskCounts> LoadAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        var today = PaymentRules.Today(clock);
        int? pending = null, confirmed = null, inquiries = null, visits = null;
        if (await access.HasPermissionAsync(user, PermissionCatalog.Orders.View, ct))
        {
            var totals = await db.Orders.Where(o => o.Status == OrderStatus.Pending || o.Status == OrderStatus.Confirmed)
                .GroupBy(o => o.Status).Select(g => new { Status = g.Key, Count = g.Count() })
                .ToDictionaryAsync(g => g.Status, g => g.Count, ct);
            pending = totals.GetValueOrDefault(OrderStatus.Pending);
            confirmed = totals.GetValueOrDefault(OrderStatus.Confirmed);
            if (await access.HasPermissionAsync(user, PermissionCatalog.Scheduling.View, ct))
                visits = await db.ScheduleVisits.CountAsync(v => v.Date == today && v.Status != VisitStatus.Cancelled, ct);
        }
        if (await access.HasPermissionAsync(user, PermissionCatalog.Inquiries.View, ct))
            inquiries = await db.Set<FurnitureInquiry>().CountAsync(q => q.Status == InquiryStatus.New, ct);
        return new(today, pending, confirmed, inquiries, visits);
    }
}
