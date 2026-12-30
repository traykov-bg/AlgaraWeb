using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Data.Repositories;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.Authorization;
using Algara.Web.Localization;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Inquiries;
using Algara.Web.Services.Shipping;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace Algara.Web.Controllers;

[Authorize(Policy = "Staff")]
[RequirePermission("Orders.View", "Orders.Edit")]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
[Route("admin/orders/{n:int}/edit")]
public sealed class AdminOrderEditingController(ShopDbContext db, IdentityDbContext identity, OrderEditingService service, DeliveryQuoteService delivery,
    IStringLocalizer<OrderEditingResources> text, TimeProvider clock) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index(int n)
    {
        var order = await ReadAsync(n);
        if (order == null) return NotFound();
        if (!OrderEditingService.CanEdit(order)) return Conflict(text["NotEditable"].Value);
        var form = OrderEditingService.FromOrder(order);
        await FillAsync(form);
        if (!string.IsNullOrEmpty(order.WaybillNumber)) ModelState.AddModelError("", text["WaybillExists"]);
        return View(form);
    }

    [HttpPost(""), ValidateAntiForgeryToken, EnableRateLimiting("DeliveryQuotes")]
    public async Task<IActionResult> Index(int n, OrderEditForm form, string? command)
    {
        var order = await ReadAsync(n);
        if (order == null) return NotFound();
        form.Order = order;
        // A line-only form from the previous editor must retain the saved recipient and destination.
        if (!ModelState.Keys.Any(key => key.StartsWith("Details.", StringComparison.OrdinalIgnoreCase)))
            form.Details = OrderEditDetails.FromOrder(order);
        else if (!ModelState.ContainsKey("Details.Destination.Method"))
            ModelState.AddModelError("Details.Destination.Method", text["DeliveryUnavailable"]);
        if (DeliveryQuoteService.Provider(form.Details.Destination.Method).HasValue &&
            !OrderEditingService.TryAmount(form.DeliveryAmount, true, out _))
        {
            form.DeliveryAmount = "0.00";
            ModelState.Remove(nameof(form.DeliveryAmount));
        }
        if (form.Lines.Count > 50) return BadRequest();
        if (command is "preview" or "submit")
        {
            if (ModelState.IsValid)
            {
                var errors = await service.RunAsync(n, form, User, command == "submit", HttpContext.RequestAborted);
                foreach (var error in errors) ModelState.AddModelError(error.Field, text[error.Key]);
                if (errors.Count == 0 && command == "submit")
                {
                    TempData["Success"] = text["Saved"].Value;
                    return RedirectToAction("OrderDetail", "Admin", new { n });
                }
            }
            else form.PreviewToken = null;
        }
        else if (command?.StartsWith("remove:", StringComparison.Ordinal) == true && int.TryParse(command[7..], out var remove) && remove >= 0 && remove < form.Lines.Count)
        { form.Lines.RemoveAt(remove); ModelState.Clear(); form.PreviewToken = null; }
        else if (command is "assembly" or "additional")
        {
            var roles = await OrderServiceLines.LoadRegistryAsync(db, HttpContext.RequestAborted);
            var role = command == "assembly" ? ServiceProductRoles.Assembly : ServiceProductRoles.Additional;
            if (roles.TryGetValue(role, out var p) && form.Lines.Count(l => l.IsService) < 20)
                form.Lines.Add(new() { IsService = true, ServiceRole = role, ProductN = p.N, Name = p.Name, UnitPrice = OrderEditingService.MoneyText(p.Price) });
            else ModelState.AddModelError(nameof(form.Lines), text["ServiceConfiguration"]);
            form.PreviewToken = null;
        }
        else return BadRequest();
        ModelState.Remove(nameof(form.PreviewToken));
        if (form.PreviewTotal.HasValue) ModelState.Remove(nameof(form.DeliveryAmount));
        form.CustomerAgreed = false;
        var agreementErrors = ModelState[nameof(form.CustomerAgreed)]?.Errors.Select(e => e.ErrorMessage).ToArray() ?? [];
        ModelState.Remove(nameof(form.CustomerAgreed));
        foreach (var error in agreementErrors) ModelState.AddModelError(nameof(form.CustomerAgreed), error);
        await FillAsync(form);
        return View(form);
    }

    [HttpGet("products")]
    public async Task<IActionResult> Products(int n, string? q)
    {
        if (!await db.Orders.AnyAsync(o => o.N == n && (o.Status == OrderStatus.Pending || o.Status == OrderStatus.Confirmed), HttpContext.RequestAborted)) return NotFound();
        q = q?.Trim();
        if (q == null || q.Length < 2 || q.Length > 100 || q.Any(char.IsControl)) return Json(Array.Empty<object>());
        var ids = await db.Products.AsNoTracking().Where(p => p.IsActive && !p.IsService && p.OrderMode != ProductOrderMode.InquiryOnly && (p.Name.Contains(q) || p.Sku.Contains(q) || p.Variants.Any(v => v.Sku.Contains(q))))
            .OrderBy(p => p.Name).Take(20).Select(p => p.N).ToListAsync(HttpContext.RequestAborted);
        var stock = await OrderStock.LoadAsync(db, ids, n, clock.GetUtcNow().UtcDateTime, HttpContext.RequestAborted);
        var rows = new List<object>();
        var repo = new ProductRepository(db);
        foreach (var id in ids)
        {
            var product = (await repo.GetByNAsync(id))!;
            var variants = product.OptionKind == ProductOptionKind.None ? new int?[] { null } : product.GetSelectableVariants()
                .OrderByDescending(v => v.Sku.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(30).Select(v => (int?)v.N).ToArray();
            foreach (var variant in variants)
            {
                var selected = InquiryOfferBuilder.Selection(product, variant, 1, clock.GetLocalNow().DateTime);
                if (selected == null || !AgreedOffer.Money(selected.UnitPrice)) continue;
                rows.Add(new { productN = selected.ProductN, variantN = selected.VariantN, name = selected.Name,
                    variantLabel = string.Join(" / ", new[] { selected.VariantName, selected.Sku }.Where(s => !string.IsNullOrWhiteSpace(s))),
                    unitPrice = OrderEditingService.MoneyText(selected.UnitPrice), individualManufacture = selected.IndividualManufacture,
                    available = stock.Available(product, variant), allowsBackorder = product.OrderMode == ProductOrderMode.AllowManufacture });
                if (rows.Count >= 50) return Json(rows);
            }
        }
        return Json(rows);
    }

    [HttpGet("history")]
    public async Task<IActionResult> History(int n)
    {
        if (!await db.Orders.AnyAsync(o => o.N == n, HttpContext.RequestAborted)) return NotFound();
        var revisions = await db.OrderRevisions.AsNoTracking().Where(r => r.OrderN == n).OrderByDescending(r => r.N).ToListAsync(HttpContext.RequestAborted);
        var ids = revisions.Select(r => r.ActorId).Distinct().ToList();
        var names = await identity.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => (u.FirstName + " " + u.LastName).Trim(), HttpContext.RequestAborted);
        return View(new OrderEditHistory(n, revisions.Select(r => new OrderEditRevisionView(r,
            names.TryGetValue(r.ActorId, out var name) && name.Length > 0 ? name : r.ActorId,
            OrderEditingService.ReadSnapshot(r.BeforeJson),
            OrderEditingService.ReadSnapshot(r.AfterJson))).ToList()));
    }

    private Task<Order?> ReadAsync(int n) => db.Orders.AsNoTracking().Include(o => o.OrderItems).SingleOrDefaultAsync(o => o.N == n, HttpContext.RequestAborted);

    private async Task FillAsync(OrderEditForm form)
    {
        form.Services = await OrderServiceLines.LoadRegistryAsync(db, HttpContext.RequestAborted);
        var access = new StaffAccessService(identity);
        form.CanViewPayments = await access.HasPermissionAsync(User, PermissionCatalog.Payments.View, HttpContext.RequestAborted);
        if (form.CanViewPayments) form.Paid = await db.OrderPayments.Where(p => p.OrderN == form.Order.N).SumAsync(p => (decimal?)p.Amount, HttpContext.RequestAborted) ?? 0;
        var options = await delivery.ConfiguredOptionsAsync(HttpContext.RequestAborted);
        form.EnabledCouriers = options.EnabledCouriers;
        form.AllowOwnTransport = options.AllowOwnTransport;
        ViewData["EcontSandbox"] = options.EcontSandbox;
        var destination = form.Details.Destination;
        form.CourierDelivery = DeliveryQuoteService.Provider(destination.Method).HasValue;
        form.Pickup = destination.Method == DeliveryMethod.Pickup;
        var originals = form.Order.OrderItems.ToDictionary(i => i.N);
        var ids = form.Lines.Where(l=>!l.IsService).Select(l=>l.ProductN).Distinct().ToArray();
        var stock = await OrderStock.LoadAsync(db, ids, form.Order.N, clock.GetUtcNow().UtcDateTime, HttpContext.RequestAborted);
        var products = await db.Products.AsNoTracking().Include(p => p.Variants).Where(p => ids.Contains(p.N))
            .ToDictionaryAsync(p => p.N, HttpContext.RequestAborted);
        foreach (var row in form.Lines.Where(r => !r.IsService))
        {
            var product = products.GetValueOrDefault(row.ProductN);
            var old = originals.GetValueOrDefault(row.ItemN ?? 0);
            row.Available = stock.Available(product, row.VariantN);
            row.AllowsBackorder = product?.OrderMode == ProductOrderMode.AllowManufacture ||
                old?.RequiresManufacturing == true && row.Quantity <= old.Quantity;
            row.ManufactureRequired = old?.IndividualManufacture ?? product?.IsStaffOnly == true;
            row.IndividualManufacture |= row.ManufactureRequired;
            if (old == null) continue;
            row.VariantLabel = string.Join(" / ", new[] { old.VariantName, old.Sku }.Where(s => !string.IsNullOrWhiteSpace(s)));
            row.Name = old.ProductName ?? "";
        }
    }
}
