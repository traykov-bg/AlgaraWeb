using System.Text.Json;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.Authorization;
using Algara.Web.Localization;
using Algara.Web.Services;
using Algara.Web.Services.Payments;
using Algara.Web.Services.Scheduling;
using Algara.Web.Services.Shipping;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace Algara.Web.Controllers;

[Authorize(Policy = "Staff")]
[RequirePermission(PermissionCatalog.Orders.View, PermissionCatalog.Scheduling.View)]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
[Route("admin/schedule")]
public sealed class AdminScheduleController(ShopDbContext db, IdentityDbContext identity, StaffAccessService access,
    VisitSchedulingService service, TimeProvider clock, IStringLocalizer<SchedulingResources> text) : Controller
{
    private const int PageSize = 20;

    [HttpGet("")]
    public async Task<IActionResult> Index(DateOnly? date, int page = 1, string? q = null, CancellationToken ct = default,
        string mode = "week", bool pending = false)
    {
        var today = PaymentRules.Today(clock);
        var selected = date ?? today;
        if (!ModelState.IsValid || selected.Year is < 2 or > 9998 || page < 1 || page > int.MaxValue / PageSize || q?.Length > 100)
            return BadRequest();
        if (mode is not ("day" or "week" or "month")) return BadRequest();
        var (week, end) = ScheduleDashboard.Range(selected, mode);
        var visits = await CalendarRows(db.ScheduleVisits.Where(v => v.Date >= week && v.Date < end && v.Status != VisitStatus.Cancelled))
            .ToListAsync(ct);
        var cancelled = await CalendarRows(db.ScheduleVisits.Where(v => v.Date == selected && v.Status == VisitStatus.Cancelled))
            .ToListAsync(ct);
        var visitIds = visits.Where(v => v.Date == selected).Select(v => v.OrderN).Distinct().ToArray();
        var cities = await db.Orders.AsNoTracking().Where(o => visitIds.Contains(o.N))
            .Select(o => new { o.N, o.DeliverySnapshot })
            .ToDictionaryAsync(o => o.N, o => OrderSnapshotJson.Read(o.DeliverySnapshot).Text("City"), ct);

        q = q?.Trim();
        var orders = db.Orders.AsNoTracking().Where(o => o.Status == OrderStatus.Pending || o.Status == OrderStatus.Confirmed ||
            o.Status == OrderStatus.Shipped || o.Status == OrderStatus.Delivered);
        if (!string.IsNullOrEmpty(q))
        {
            int.TryParse(q.TrimStart('#', '№'), out var number);
            var matchesCity = AdminOrderRead.InCity(db, q);
            orders = orders.Where(o => o.N == number || (o.ContactName != null && o.ContactName.Contains(q))
                || (o.ContactPhone != null && o.ContactPhone.Contains(q)) || matchesCity.Contains(o.N)
                || o.OrderItems.Any(i => !i.IsService && i.ProductName != null && i.ProductName.Contains(q)));
        }
        var ownTransport = AdminOrderRead.WithMethod(db, DeliveryMethod.OwnTransport);
        var candidates = orders.Select(o => new
        {
            o.N, o.ContactName, o.ContactPhone, o.ConfirmedAtUtc, o.Status, o.DeliverySnapshot,
            Product = o.OrderItems.Where(i => !i.IsService).OrderBy(i => i.N)
                .Select(i => new { i.ProductN, i.ProductName }).FirstOrDefault(),
            Delivery = o.Status != OrderStatus.Delivered && ownTransport.Contains(o.N)
                && o.OrderItems.Any(i => i.IsService && i.ServiceRole == ServiceProductRoles.Delivery)
                && !db.ScheduleVisits.Any(v => v.OrderN == o.N && v.Status != VisitStatus.Cancelled && v.Delivery),
            Assembly = o.OrderItems.Any(i => i.IsService && i.ServiceRole == ServiceProductRoles.Assembly)
                && !db.ScheduleVisits.Any(v => v.OrderN == o.N && v.Status != VisitStatus.Cancelled && v.Assembly)
        });
        var unplanned = candidates.Where(o => o.Delivery || o.Assembly);
        var counts = await unplanned.GroupBy(o => o.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(ct);
        var pendingCount = counts.Where(s => s.Status == OrderStatus.Pending).Sum(s => s.Count);
        var toPlanCount = counts.Sum(s => s.Count) - pendingCount;
        page = Math.Min(page, ReportPager.PageCount(pending ? pendingCount : toPlanCount, PageSize));
        var rows = await unplanned.Where(o => pending ? o.Status == OrderStatus.Pending : o.Status != OrderStatus.Pending)
            .OrderBy(o => o.ConfirmedAtUtc).ThenBy(o => o.N).Skip((page - 1) * PageSize).Take(PageSize + 1)
            .ToListAsync(ct);
        var photos = await AdminOrderRead.ImagesAsync(db, rows.Select(o => o.Product?.ProductN).OfType<int>(), ct);
        var backlog = rows.Take(PageSize).Select(o => new ScheduleBacklogRow(o.N, o.ContactName, o.ContactPhone,
            o.Delivery, o.Assembly, o.Product?.ProductName, o.Product == null ? null : photos.GetValueOrDefault(o.Product.ProductN),
            OrderSnapshotJson.Read(o.DeliverySnapshot).Text("City"))).ToList();
        return View(new ScheduleDashboard(week, today, visits, backlog, page, rows.Count > PageSize, q)
        {
            Selected = selected, End = end, Mode = mode, Pending = pending,
            ToPlanCount = toPlanCount, PendingCount = pendingCount, Cancelled = cancelled, VisitCities = cities
        });
    }

    [HttpGet("orders/{orderN:int}")]
    public async Task<IActionResult> Order([FromRoute] int orderN, CancellationToken ct, int? selectedVisit = null)
    {
        var info = await OrderInfoAsync(orderN, null, ct);
        if (info == null) return NotFound();
        ViewData["SelectedVisit"] = selectedVisit;
        return await OrderPageAsync(info, ct);
    }

    [HttpGet("orders/{orderN:int}/new", Name = "ScheduleNew")]
    [HttpGet("orders/{orderN:int}/visits/{visitN:int}/edit", Name = "ScheduleEdit")]
    [RequirePermission(PermissionCatalog.Scheduling.Manage)]
    public async Task<IActionResult> Edit([FromRoute] int orderN, [FromRoute] int? visitN, CancellationToken ct,
        [FromQuery] DateOnly? date = null)
    {
        if (!ModelState.IsValid || date is { Year: < 2 or > 9998 }) return BadRequest();
        var info = await OrderInfoAsync(orderN, visitN, ct);
        if (info == null) return NotFound();
        ScheduleVisit? visit = null;
        if (visitN.HasValue)
        {
            visit = await db.ScheduleVisits.AsNoTracking().Include(v => v.Members)
                .SingleOrDefaultAsync(v => v.N == visitN && v.OrderN == orderN, ct);
            if (visit == null) return NotFound();
            if (visit.Status is VisitStatus.Completed or VisitStatus.Cancelled) return RedirectToAction(nameof(Order), new { orderN });
        }
        else if (!info.Delivery && !info.Assembly) return RedirectToAction(nameof(Order), new { orderN });
        var form = new VisitForm
        {
            VisitN = visitN, OrderN = orderN, SubmissionId = Guid.NewGuid(), OrderVersion = Convert.ToBase64String(info.Order.RowVersion),
            Version = visit == null ? null : Convert.ToBase64String(visit.RowVersion), Date = visit?.Date ?? date ?? PaymentRules.Today(clock),
            Delivery = visit?.Delivery ?? info.Delivery, Assembly = visit?.Assembly ?? info.Assembly,
            Confirmed = visit?.Status == VisitStatus.Confirmed, TeamN = visit?.TeamN, Note = visit?.Note,
            ArrivalFrom = visit?.ArrivalFrom, ArrivalTo = visit?.ArrivalTo, MemberNs = visit?.Members.Select(m => m.PersonN).ToList() ?? []
        };
        return View(await EditorAsync(info, form, ct));
    }

    [HttpPost("orders/{orderN:int}/save"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Scheduling.Manage)]
    public async Task<IActionResult> Save([FromRoute] int orderN, [Bind(Prefix = "Form")] VisitForm form, string? command, CancellationToken ct)
    {
        if (form.OrderN != orderN) return BadRequest();
        var info = await OrderInfoAsync(orderN, form.VisitN, ct);
        if (info == null) return NotFound();
        if (form.VisitN.HasValue && !await db.ScheduleVisits.AnyAsync(v => v.N == form.VisitN && v.OrderN == orderN, ct)) return NotFound();
        IReadOnlyList<int> conflicts = [];
        if (command == "team")
        {
            form.MemberNs = await db.ScheduleTeamMembers.Where(m => m.TeamN == form.TeamN && m.Person.IsActive && m.Team.IsActive)
                .Select(m => m.PersonN).ToListAsync(ct);
            ModelState.Remove("Form.MemberNs");
        }
        else if (command == "save")
        {
            if (ModelState.IsValid)
            {
                var result = await service.SaveAsync(form, User, ct);
                if (result.Success)
                {
                    TempData["Success"] = text["VisitSaved"].Value;
                    return RedirectToAction(nameof(Order), new { orderN });
                }
                if (result.Error == "ScheduleDenied") return Forbid();
                conflicts = result.Conflicts;
                var message = text[result.Error!].Value;
                if (result.Conflicts.Count > 0)
                    message += " " + text["ConflictingVisits", string.Join(", ", result.Conflicts.Select(n => $"#{n}"))];
                var field = result.Field;
                if (field == nameof(form.Delivery) && !info.Delivery && !form.Delivery && info.Assembly)
                    field = nameof(form.Assembly);
                ModelState.AddModelError(string.IsNullOrEmpty(field) ? "" : "Form." + field, message);
            }
        }
        else return BadRequest();
        return View("Edit", await EditorAsync(info, form, ct, conflicts));
    }

    [HttpPost("orders/{orderN:int}/visits/{visitN:int}/state"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Scheduling.Manage)]
    public async Task<IActionResult> State([FromRoute] int orderN, [FromRoute] int visitN, string version, string? command,
        string? reason, CancellationToken ct)
    {
        if (command is not ("complete" or "cancel") || !ModelState.IsValid) return BadRequest();
        if (!await db.ScheduleVisits.AnyAsync(v => v.N == visitN && v.OrderN == orderN, ct)) return NotFound();
        var result = await service.StateAsync(visitN, version, command == "complete", reason, User, ct);
        if (result.Success)
        {
            TempData["Success"] = text[command == "complete" ? "VisitCompleted" : "VisitCancelled"].Value;
            return RedirectToAction(nameof(Order), new { orderN });
        }
        if (result.Error == "ScheduleDenied") return Forbid();
        ViewData["StateVisit"] = visitN;
        ViewData["StateReason"] = reason;
        ViewData["StateVersion"] = version;
        ModelState.AddModelError(result.Error is "ScheduleReasonRequired" or "ScheduleReasonTooLong" ? "reason" : "", text[result.Error!]);
        var info = await OrderInfoAsync(orderN, null, ct);
        return info == null ? NotFound() : await OrderPageAsync(info, ct);
    }

    private async Task<IActionResult> OrderPageAsync(ScheduleOrderInfo info, CancellationToken ct)
    {
        var visits = await db.ScheduleVisits.AsNoTracking().Where(v => v.OrderN == info.Order.N)
            .Include(v => v.Members).Include(v => v.Events).AsSplitQuery()
            .OrderByDescending(v => v.Date).ThenByDescending(v => v.N).ToListAsync(ct);
        var actors = visits.SelectMany(v => v.Events).Select(e => e.ActorId).Distinct().ToArray();
        var names = await identity.Users.AsNoTracking().Where(u => actors.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => (u.FirstName + " " + u.LastName).Trim(), ct);
        return View("Order", new ScheduleOrderPage(info, visits, names));
    }

    private async Task<ScheduleOrderInfo?> OrderInfoAsync(int orderN, int? editingVisit, CancellationToken ct)
    {
        var order = await db.Orders.AsNoTracking().Include(o => o.OrderItems).SingleOrDefaultAsync(o => o.N == orderN, ct);
        if (order == null) return null;
        var booked = await db.ScheduleVisits.AsNoTracking().Where(v => v.OrderN == orderN && v.Status != VisitStatus.Cancelled)
            .Select(v => new { v.N, v.Delivery, v.Assembly }).ToListAsync(ct);
        var existingDelivery = booked.Any(v => v.N == editingVisit && v.Delivery);
        var delivery = VisitRules.NeedsDelivery(order) && VisitRules.AllowedStatus(order, true, existingDelivery)
            && !booked.Any(v => v.N != editingVisit && v.Delivery);
        var assembly = VisitRules.NeedsAssembly(order) && VisitRules.AllowedStatus(order, false)
            && !booked.Any(v => v.N != editingVisit && v.Assembly);
        var ready = await service.GoodsReadyAsync(order, ct);
        decimal? shortfall = null;
        var depositReview = false;
        if (order.Status == OrderStatus.Confirmed && order.DepositRecheckRequired)
        {
            var paid = await db.OrderPayments.Where(p => p.OrderN == orderN).SumAsync(p => (decimal?)p.Amount, ct) ?? 0;
            var amount = VisitRules.DepositShortfall(order, paid);
            depositReview = amount > 0;
            if (depositReview && await access.HasPermissionAsync(User, PermissionCatalog.Payments.View, ct)) shortfall = amount;
        }
        var product = order.OrderItems.Where(i => !i.IsService).OrderBy(i => i.N).FirstOrDefault();
        var image = product == null ? null : (await AdminOrderRead.ImagesAsync(db, [product.ProductN], ct))
            .GetValueOrDefault(product.ProductN);
        return new(order, Address(order.DeliverySnapshot), delivery, assembly, ready, depositReview, shortfall)
        {
            ProductName = product?.ProductName, ImageUrl = image
        };
    }

    private async Task<ScheduleEditor> EditorAsync(ScheduleOrderInfo info, VisitForm form, CancellationToken ct,
        IReadOnlyList<int>? conflicts = null)
    {
        var teams = await db.ScheduleTeams.AsNoTracking().Where(t => t.IsActive || t.N == form.TeamN).OrderBy(t => t.Name)
            .Select(t => new ScheduleTeamChoice(t.N, t.Name, t.IsActive, t.Members.Where(m => m.Person.IsActive).Select(m => m.PersonN).ToList())).ToListAsync(ct);
        var people = await db.SchedulePeople.AsNoTracking().Where(p => p.IsActive || form.MemberNs.Contains(p.N)).OrderBy(p => p.Name)
            .Select(p => new SchedulePersonChoice(p.N, p.Name, p.IsActive)).ToListAsync(ct);
        var canOverride = await access.HasPermissionAsync(User, PermissionCatalog.Scheduling.Override, ct);
        var overlaps = conflicts is { Count: > 0 }
            ? await CalendarRows(db.ScheduleVisits.Where(v => conflicts.Contains(v.N))).ToListAsync(ct)
            : [];
        return new(info, form, teams, people, canOverride, overlaps, PaymentRules.Today(clock));
    }

    private static IQueryable<ScheduleCalendarVisit> CalendarRows(IQueryable<ScheduleVisit> visits) =>
        visits.AsNoTracking().OrderBy(v => v.Date).ThenBy(v => v.ArrivalFrom == null).ThenBy(v => v.ArrivalFrom).ThenBy(v => v.N)
            .Select(v => new ScheduleCalendarVisit(v.N, v.OrderN, v.Order.ContactName, v.Date, v.ArrivalFrom, v.ArrivalTo,
                v.TeamName, v.Delivery, v.Assembly, v.Status));

    private static string? Address(string? snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot)) return null;
        try
        {
            using var document = JsonDocument.Parse(snapshot);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var parts = new List<string?>();
            foreach (var key in new[] { "PostalCode", "City", "Address", "AddressDetails" })
                if (root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String) parts.Add(value.GetString());
            return string.Join(", ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
        }
        catch (JsonException) { return null; }
    }
}
