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
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
[Route("admin/warehouse")]
public sealed class AdminWarehouseController(WarehouseQueries queries, WarehousePostingService service,
    StaffAccessService access, TimeProvider clock) : Controller
{
    private const string InvalidForm = "Проверете датите, количествата и сумите във формуляра.";
    private const string ChangedCompany = "Собствената фирма е променена. Проверете избраните складове и започнете отново.";

    private async Task<bool> CanPostAsync(WarehouseInput form, CancellationToken ct)
    {
        foreach (var key in WarehousePostingService.StockPermissions(form))
            if (!await access.HasPermissionAsync(User, key, ct)) return false;
        return true;
    }

    [HttpGet(""), RequireAnyPermission(PermissionCatalog.Warehouse.View, PermissionCatalog.Suppliers.View)]
    public async Task<IActionResult> Index([FromQuery] WarehouseFilter filter, CancellationToken ct)
    {
        filter.Normalize(PaymentRules.Today(clock));
        var rights = await WarehousePermissions.ReadAsync(access, User, ct);
        if (!rights.Stock && !Request.Query.ContainsKey("tab")) filter.Tab = "deliveries";
        if (!rights.CanList(filter.Tab) || filter.Operation is { } op &&
            !await CanPostAsync(new WarehouseInput { Operation = op }, ct)) return Forbid();
        if (filter.Tab == "reconcile" && filter.Operation == null)
            return RedirectToAction(nameof(Index), filter.ListController, new RouteValueDictionary(filter.Routes(true)));
        return View(await queries.LoadAsync(filter, rights, ct));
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

    [HttpGet("documents/{n:int}"), RequireAnyPermission(PermissionCatalog.Warehouse.View, PermissionCatalog.Suppliers.View)]
    public async Task<IActionResult> Document(int n, [FromQuery] WarehouseFilter filter, CancellationToken ct)
    {
        var rights = await WarehousePermissions.ReadAsync(access, User, ct);
        var page = await queries.DocumentAsync(n, rights, ct);
        if (page == null) return NotFound();
        if (page.Document.Direction == DocumentDirection.Outgoing &&
            page.Document.DocumentTypeN is DocumentType.Receipt or DocumentType.Credit)
            return RedirectToAction(nameof(Document), "AdminSales", new { n });
        if (page.Document.Direction == DocumentDirection.Incoming && page.Document.DocumentTypeN == DocumentType.Credit)
            return RedirectToAction(nameof(AdminSupplierReturnsController.Details), "AdminSupplierReturns", new { n });
        if (ListOrigin(filter) is { } origin && rights.CanList(origin.Tab)) page.Origin = origin;
        return View(page);
    }

    [HttpGet("products"), RequirePermission(PermissionCatalog.Warehouse.View)]
    public async Task<IActionResult> Products(string? q, CancellationToken ct)
        => Json(await queries.ProductsAsync(q, await access.HasPermissionAsync(User, PermissionCatalog.Prices.Cost, ct), ct));

    [HttpGet("inventory-products"), RequirePermission(PermissionCatalog.Warehouse.View, PermissionCatalog.Warehouse.Inventory)]
    public async Task<IActionResult> InventoryProducts(int storeN, CancellationToken ct)
    {
        var products = await queries.InventoryProductsAsync(storeN, await access.HasPermissionAsync(User, PermissionCatalog.Prices.Cost, ct), ct);
        return products == null ? NotFound() : Json(products);
    }

    [HttpGet("suppliers"), RequirePermission(PermissionCatalog.Suppliers.View)]
    public async Task<IActionResult> Suppliers(string? q, CancellationToken ct)
        => Json(await queries.SuppliersAsync(q, ct));

    [HttpGet("order-lines"), RequirePermission(PermissionCatalog.Warehouse.View, PermissionCatalog.Orders.View)]
    [RequireAnyPermission(PermissionCatalog.Warehouse.Transfer, PermissionCatalog.Warehouse.Production)]
    public async Task<IActionResult> OrderLines(string? q, CancellationToken ct)
        => Json(await queries.OrderLinesAsync(q, ct));

    [HttpPost("post"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Warehouse.View)]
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
        if (!await CanPostAsync(input, ct)) return Forbid();
        var rights = await WarehousePermissions.ReadAsync(access, User, ct);
        filter.Normalize(PaymentRules.Today(clock));
        if (!rights.CanList(filter.Tab)) return Forbid();
        var (n, error) = ModelState.IsValid ? await service.PostAsync(input, User, ct) : (0, InvalidForm);
        if (error == null)
        {
            TempData["WarehouseSaved"] = "Складовата операция е записана.";
            return SavedDocument(n, filter);
        }
        filter.Operation = input.Operation;
        var page = await queries.LoadAsync(filter, rights, ct, input);
        if (page.CompanyN != input.CompanyN)
        {
            ModelState.Clear();
            page = await queries.LoadAsync(new WarehouseFilter(), rights, ct);
            error = ChangedCompany;
        }
        page.Error = error;
        return View(nameof(Index), page);
    }

    [HttpPost("pay"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Prices.Purchase, PermissionCatalog.Payments.Record)]
    public async Task<IActionResult> Pay([FromForm] SupplierPaymentInput input, [FromQuery] WarehouseFilter filter, CancellationToken ct)
    {
        var error = ModelState.IsValid ? await service.PayAsync(input, User, ct) : InvalidForm;
        if (error == null)
        {
            TempData["WarehouseSaved"] = "Плащането към доставчика е записано.";
            return SavedDocument(input.DocumentN, filter);
        }
        var rights = await WarehousePermissions.ReadAsync(access, User, ct);
        var page = await queries.DocumentAsync(input.DocumentN, rights, ct);
        if (page == null || page.CompanyN != input.CompanyN || !page.IsDelivery) return NotFound();
        page.Error = error;
        page.Payment = input;
        if (ListOrigin(filter) is { } origin && rights.CanList(origin.Tab)) page.Origin = origin;
        return View(nameof(Document), page);
    }

    [HttpPost("reference"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Suppliers.Receive)]
    public async Task<IActionResult> Reference([FromForm] SupplierReferenceInput input, [FromQuery] WarehouseFilter filter, CancellationToken ct)
    {
        var error = ModelState.IsValid ? await service.ReferenceAsync(input, User, ct) : InvalidForm;
        if (error == null)
        {
            TempData["WarehouseSaved"] = "Номерът на доставчика е записан.";
            return SavedDocument(input.DocumentN, filter);
        }
        var rights = await WarehousePermissions.ReadAsync(access, User, ct);
        var page = await queries.DocumentAsync(input.DocumentN, rights, ct);
        if (page == null || page.CompanyN != input.CompanyN || !page.IsDelivery) return NotFound();
        page.Error = error;
        ModelState.Remove(nameof(SupplierReferenceInput.Version));
        page.Reference.Number = input.Number;
        if (ListOrigin(filter) is { } origin && rights.CanList(origin.Tab)) page.Origin = origin;
        return View(nameof(Document), page);
    }
}
