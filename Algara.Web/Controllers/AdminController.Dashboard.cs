using Algara.Data.Models;
using Algara.Web.Authorization;
using Algara.Web.Services;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Controllers;

public partial class AdminController
{
    [HttpGet("")]
    [HttpGet("index")]
    [RequirePermission("Dashboard.View")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Index([FromServices] AdminWorkload workload, DateOnly? date = null, string? queue = null)
    {
        if (!ModelState.IsValid || date?.Year is < 2 or > 9998) return BadRequest();
        var ct = HttpContext.RequestAborted;
        var counts = await workload.GetAsync(User, ct);
        var selected = counts.Visits.HasValue && date.HasValue ? date.Value : counts.Today;
        var vm = new AdminDashboardViewModel(counts, selected)
        {
            Queue = queue switch
            {
                "inquiries" when counts.Inquiries.HasValue => "inquiries",
                "confirmed" when counts.Pending.HasValue => "confirmed",
                _ => counts.Pending.HasValue ? "pending" : "inquiries"
            },
            CreateOrder = counts.Pending.HasValue && await CanAsync("Orders.Create") && await CanAsync("Partners.View"),
            CreateInquiry = counts.Inquiries.HasValue && await CanAsync("Inquiries.Create"),
            CreateProduct = await CanAsync("Products.View") && await CanAsync("Products.Create") && await CanAsync("Products.ChangePrice")
        };

        if (counts.Pending.HasValue)
        {
            vm.Pending = await DashboardOrdersAsync(OrderStatus.Pending, ct);
            vm.Confirmed = await DashboardOrdersAsync(OrderStatus.Confirmed, ct);
        }
        if (counts.Inquiries.HasValue)
            vm.Inquiries = await _shopDb.Set<FurnitureInquiry>().AsNoTracking().Where(q => q.Status == InquiryStatus.New)
                .OrderByDescending(q => q.CreatedAtUtc).ThenByDescending(q => q.N).Take(5)
                .Select(q => new DashboardInquiry(q.N, q.ContactName, q.ProductName, q.ProductN, q.CreatedAtUtc, q.Channel))
                .ToListAsync(ct);
        var productIds = vm.Pending.Concat(vm.Confirmed).Select(o => o.ProductN).Concat(vm.Inquiries.Select(i => i.ProductN))
            .OfType<int>().Distinct().ToArray();
        if (productIds.Length != 0)
            vm.Images = await _shopDb.Products.AsNoTracking().Where(p => productIds.Contains(p.N))
                .Select(p => new { p.N, Url = p.Images.OrderBy(i => i.DisplayOrder).ThenBy(i => i.N)
                    .Select(i => i.ImageUrl).FirstOrDefault() ?? p.ImageUrl }).ToDictionaryAsync(p => p.N, p => p.Url, ct);

        if (counts.Visits.HasValue)
        {
            var end = vm.WeekStart.AddDays(7);
            var week = _shopDb.ScheduleVisits.AsNoTracking().Where(v => v.Date >= vm.WeekStart && v.Date < end && v.Status != VisitStatus.Cancelled);
            vm.VisitCounts = await week.GroupBy(v => v.Date).Select(g => new { Date = g.Key, Count = g.Count() })
                .ToDictionaryAsync(g => g.Date, g => g.Count, ct);
            vm.Visits = await week.Where(v => v.Date == selected).OrderBy(v => v.ArrivalFrom == null).ThenBy(v => v.ArrivalFrom)
                .ThenBy(v => v.N).Take(6).Select(v => new ScheduleCalendarVisit(v.N, v.OrderN, v.Order.ContactName, v.Date,
                    v.ArrivalFrom, v.ArrivalTo, v.TeamName, v.Delivery, v.Assembly, v.Status)).ToListAsync(ct);
        }

        var spaces = 4 - (counts.Pending.HasValue ? 2 : 0) - (counts.Inquiries.HasValue ? 1 : 0) - (counts.Visits.HasValue ? 1 : 0);
        if (spaces > 0 && await CanAsync("Products.View"))
        {
            vm.Directory.Add(new("Products", "Продукти", await _shopDb.Products.CountAsync(p => p.IsActive, ct), "Активни", "package"));
            if (!counts.HasWorkSections)
                vm.Products = await _shopDb.Products.AsNoTracking().Include(p => p.Images.OrderBy(i => i.DisplayOrder).ThenBy(i => i.N).Take(1))
                    .Where(p => p.IsActive && !p.IsService && !p.IsStaffOnly).OrderBy(p => p.Name).ThenBy(p => p.N).Take(5).ToListAsync(ct);
        }
        if (vm.Directory.Count < spaces && await CanAsync("Categories.View"))
            vm.Directory.Add(new("Categories", "Категории", await _shopDb.Categories.CountAsync(c => c.IsActive, ct), "Активни", "package"));
        if (vm.Directory.Count < spaces && await CanAsync("Users.View"))
            vm.Directory.Add(new("Users", "Потребители", await _identityDb.Users.CountAsync(ct), "В списъка", "users"));
        if (vm.Directory.Count < spaces && await CanAsync("Promotions.View"))
            vm.Directory.Add(new("Promotions", "Промоции", await _shopDb.Promotions.CountAsync(ct), "В списъка", "tag"));
        if (vm.Directory.Count < spaces && await CanAsync("Partners.View"))
            vm.Directory.Add(new("Partners", "Контрагенти", await _shopDb.Partners.CountAsync(ct), "В списъка", "users"));
        return View(vm);
    }

    private async Task<List<DashboardOrder>> DashboardOrdersAsync(OrderStatus status, CancellationToken ct)
    {
        var warehouse = status == OrderStatus.Confirmed &&
            await Algara.Web.Services.Warehouse.WarehouseCutover.ActiveCompanyAsync(_shopDb, ct) != null;
        var rows = _shopDb.Orders.AsNoTracking().Where(o => o.Status == status);
        var sorted = status == OrderStatus.Confirmed
            ? rows.OrderBy(o => o.CreatedAt).ThenBy(o => o.N)
            : rows.OrderByDescending(o => o.CreatedAt).ThenByDescending(o => o.N);
        return await sorted.Take(5).Select(o => new DashboardOrder(o.N, o.ContactName,
            o.OrderItems.Where(i => !i.IsService).OrderBy(i => i.N).Select(i => i.ProductName ?? i.Product.Name).FirstOrDefault(),
            o.OrderItems.Where(i => !i.IsService).OrderBy(i => i.N).Select(i => (int?)i.ProductN).FirstOrDefault(),
            o.CreatedAt, o.TotalAmount,
            !o.OrderItems.Any(i => !i.IsService && (i.IndividualManufacture ? i.ReadyQuantity < i.Quantity :
                warehouse ? i.ReservedQuantity < i.Quantity :
                    i.DeductedQuantity < i.Quantity && (status != OrderStatus.Confirmed || i.ReservedQuantity < i.Quantity))),
            o.OrderItems.Any(i => !i.IsService && i.IndividualManufacture && i.ReadyQuantity < i.Quantity))).ToListAsync(ct);
    }
}
