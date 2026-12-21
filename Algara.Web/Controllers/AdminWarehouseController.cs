using Algara.Identity.Authorization;
using Algara.Data.Models;
using Algara.Web.Authorization;
using Algara.Web.Services.Payments;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json;

namespace Algara.Web.Controllers;

[Authorize(Policy = "Staff")]
[RequirePermission(PermissionCatalog.Settings.Manage, PermissionCatalog.Partners.View, PermissionCatalog.Payments.View)]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
[Route("admin/warehouse")]
public sealed class AdminWarehouseController(WarehouseQueries queries, WarehousePostingService service,
    StaffAccessService access, TimeProvider clock) : Controller
{
    private const string InvalidForm = "Проверете датите, количествата и сумите във формуляра.";
    private const string ChangedCompany = "Собствената фирма е променена. Проверете избраните складове и започнете отново.";

    [HttpGet("")]
    public async Task<IActionResult> Index([FromQuery] WarehouseFilter filter, CancellationToken ct)
    {
        filter.Normalize(PaymentRules.Today(clock));
        if (filter.Tab == "reconcile" && filter.Operation == null)
            return RedirectToAction(nameof(Index), filter.ListController, new RouteValueDictionary(filter.Routes(true)));
        return View(await queries.LoadAsync(filter, ct));
    }

    private WarehouseFilter? ListOrigin(WarehouseFilter filter)
    {
        if (!Request.Query.ContainsKey("tab")) return null;
        filter.Operation = null;
        filter.Normalize(PaymentRules.Today(clock));
        return filter;
    }

    private IActionResult SavedDocument(int n, WarehouseFilter filter)
    {
        var routes = new RouteValueDictionary();
        if (ListOrigin(filter) is { } origin)
            foreach (var (key, value) in origin.Routes()) routes[key] = value;
        routes["n"] = n;
        return RedirectToAction(nameof(Document), routes);
    }

    [HttpGet("documents/{n:int}")]
    public async Task<IActionResult> Document(int n, [FromQuery] WarehouseFilter filter, CancellationToken ct)
    {
        var page = await queries.DocumentAsync(n, ct);
        if (page == null) return NotFound();
        if (page.Document.DocumentTypeN is DocumentType.Sale or DocumentType.Credit)
            return RedirectToAction(nameof(Document), "AdminSales", new { n });
        page.Origin = ListOrigin(filter);
        return View(page);
    }

    [HttpGet("products")]
    public async Task<IActionResult> Products(string? q, CancellationToken ct)
        => Json(await queries.ProductsAsync(q, ct));

    [HttpGet("inventory-products")]
    public async Task<IActionResult> InventoryProducts(int storeN, CancellationToken ct)
    {
        var products = await queries.InventoryProductsAsync(storeN, ct);
        return products == null ? NotFound() : Json(products);
    }

    [HttpGet("suppliers")]
    public async Task<IActionResult> Suppliers(string? q, CancellationToken ct)
        => Json(await queries.SuppliersAsync(q, ct));

    [HttpGet("order-lines"), RequirePermission(PermissionCatalog.Orders.View)]
    public async Task<IActionResult> OrderLines(string? q, CancellationToken ct)
        => Json(await queries.OrderLinesAsync(q, ct));

    [HttpPost("post"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Post([FromForm] WarehouseInput input, [FromQuery] WarehouseFilter filter, CancellationToken ct)
    {
        // One JSON form field keeps large counts independent of MVC's form key and collection limits.
        if (Request.Form.TryGetValue("InventoryLines", out var payload))
        {
            if (input.Operation != "inventory" || input.Lines.Count != 0 || payload.Count != 1)
                return BadRequest();
            try
            {
                var lines = JsonSerializer.Deserialize<List<WarehouseLineInput>>(payload[0] ?? "", JsonSerializerOptions.Web);
                if (lines == null || lines.Any(line => line == null)) return BadRequest();
                input.Lines = lines;
            }
            catch (JsonException)
            {
                ModelState.AddModelError("InventoryLines", "Проверете редовете за инвентаризация и преброените количества.");
            }
        }
        else if (input.Operation == "inventory")
        {
            // An omitted quantity on the original indexed form must never count as zero.
            for (var i = 0; i < input.Lines.Count; i++)
                if (!Request.Form.ContainsKey($"Lines[{i}].Quantity"))
                    ModelState.AddModelError($"Lines[{i}].Quantity", "Въведете преброеното количество.");
        }
        if (input.Lines.Any(x => x.OrderItemN.HasValue) &&
            !await access.HasPermissionAsync(User, PermissionCatalog.Orders.View, ct)) return Forbid();
        var (n, error) = ModelState.IsValid ? await service.PostAsync(input, User, ct) : (0, InvalidForm);
        if (error == null)
        {
            TempData["WarehouseSaved"] = "Складовата операция е записана.";
            return SavedDocument(n, filter);
        }
        filter.Operation = input.Operation;
        var page = await queries.LoadAsync(filter, ct, input);
        if (page.CompanyN != input.CompanyN)
        {
            ModelState.Clear();
            page = await queries.LoadAsync(new WarehouseFilter(), ct);
            error = ChangedCompany;
        }
        page.Error = error;
        return View(nameof(Index), page);
    }

    [HttpPost("pay"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Payments.Record)]
    public async Task<IActionResult> Pay([FromForm] SupplierPaymentInput input, [FromQuery] WarehouseFilter filter, CancellationToken ct)
    {
        var error = ModelState.IsValid ? await service.PayAsync(input, User, ct) : InvalidForm;
        if (error == null)
        {
            TempData["WarehouseSaved"] = "Плащането към доставчика е записано.";
            return SavedDocument(input.DocumentN, filter);
        }
        var page = await queries.DocumentAsync(input.DocumentN, ct);
        if (page == null || page.CompanyN != input.CompanyN || page.Document.DocumentTypeN != DocumentType.Delivery) return NotFound();
        page.Error = error;
        page.Payment = input;
        page.Origin = ListOrigin(filter);
        return View(nameof(Document), page);
    }

    [HttpPost("reference"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Reference([FromForm] SupplierReferenceInput input, [FromQuery] WarehouseFilter filter, CancellationToken ct)
    {
        var error = ModelState.IsValid ? await service.ReferenceAsync(input, User, ct) : InvalidForm;
        if (error == null)
        {
            TempData["WarehouseSaved"] = "Номерът на доставчика е записан.";
            return SavedDocument(input.DocumentN, filter);
        }
        var page = await queries.DocumentAsync(input.DocumentN, ct);
        if (page == null || page.CompanyN != input.CompanyN || page.Document.DocumentTypeN != DocumentType.Delivery) return NotFound();
        page.Error = error;
        ModelState.Remove(nameof(SupplierReferenceInput.Version));
        page.Reference.Number = input.Number;
        page.Origin = ListOrigin(filter);
        return View(nameof(Document), page);
    }
}
