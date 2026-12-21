using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;

namespace Algara.Web.Controllers;

[Authorize(Policy = "Staff")]
[RequirePermission(PermissionCatalog.Settings.Manage, PermissionCatalog.Partners.View,
    PermissionCatalog.Orders.View, PermissionCatalog.Payments.View)]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
[Route("admin/documents")]
public sealed class AdminSalesController(SalesQueries queries, WarehousePostingService service,
    StaffAccessService access, IDataProtectionProvider protection) : Controller
{
    private sealed record Ticket(string Actor, SaleInput Input, string Fingerprint);
    private ITimeLimitedDataProtector Protector => protection.CreateProtector("Algara.Sales.Preview.v1").ToTimeLimitedDataProtector();

    [HttpGet("")]
    public async Task<IActionResult> Index([FromQuery] SalesFilter filter, CancellationToken ct) =>
        View(await queries.RegisterAsync(filter, ct));

    [HttpGet("orders"), RequirePermission(PermissionCatalog.Orders.ChangeStatus)]
    public Task<IActionResult> Orders(string? q, int page, int pageSize, CancellationToken ct) =>
        Sources(false, q, page, pageSize, ct);

    [HttpGet("receipts"), RequirePermission(PermissionCatalog.Payments.Correct)]
    public Task<IActionResult> Receipts(string? q, int page, int pageSize, CancellationToken ct) =>
        Sources(true, q, page, pageSize, ct);

    private async Task<IActionResult> Sources(bool credit, string? q, int page, int pageSize, CancellationToken ct)
    {
        var sources = await queries.SourcesAsync(credit, q, page, pageSize, ct);
        return sources == null ? RedirectToAction(nameof(Index)) : View("Sources", sources);
    }

    [HttpGet("{n:int}")]
    public async Task<IActionResult> Document(int n, CancellationToken ct)
    {
        var page = await queries.DetailAsync(n, ct);
        if (page == null) return NotFound();
        return page.Document.DocumentTypeN is DocumentType.Sale or DocumentType.Credit
            ? View(page) : RedirectToAction(nameof(Document), "AdminWarehouse", new { n });
    }

    [HttpGet("prepare")]
    public async Task<IActionResult> Prepare(int? orderN, int? storeN, CancellationToken ct)
    {
        var input = new SaleInput { OrderN = orderN, StoreN = storeN ?? 0 };
        if (!await access.HasPermissionAsync(User, WarehousePostingService.SalePermission(input), ct)) return Forbid();
        var page = await queries.FormAsync(input, true, ct);
        if (page == null) return NotFound();
        if (!await access.HasPermissionAsync(User, PermissionCatalog.Payments.Record, ct)) input.Payment = "none";
        return View(page);
    }

    [HttpGet("{n:int}/credit"), RequirePermission(PermissionCatalog.Payments.Correct)]
    public async Task<IActionResult> Credit(int n, CancellationToken ct)
    {
        var page = await queries.FormAsync(new SaleInput { SourceDocumentN = n }, true, ct);
        return page == null ? NotFound() : View(nameof(Prepare), page);
    }

    [HttpGet("products"), RequirePermission(PermissionCatalog.Orders.Create)]
    public async Task<IActionResult> Products(int storeN, string? q, CancellationToken ct) =>
        Json(await queries.ProductsAsync(storeN, q, ct));

    [HttpGet("customers"), RequirePermission(PermissionCatalog.Orders.Create)]
    public async Task<IActionResult> Customers(string? q, CancellationToken ct) =>
        Json(await queries.CustomersAsync(q, ct));

    [HttpPost("preview"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Preview([FromForm] SaleInput input, CancellationToken ct)
    {
        if (!await access.HasPermissionAsync(User, WarehousePostingService.SalePermission(input), ct) ||
            WarehousePostingService.RecordsPayment(input) && !await access.HasPermissionAsync(User, PermissionCatalog.Payments.Record, ct))
            return Forbid();
        var page = await queries.FormAsync(input, false, ct);
        if (page == null) return Conflict("Данните са променени. Отворете формуляра отново.");
        if (!ModelState.IsValid || !page.SalesActive || page.Error != null) return View(nameof(Prepare), page);
        var (preview, fingerprint, error) = await service.PreviewAsync(input, ct);
        page.Error = error;
        if (preview != null && fingerprint != null)
        {
            page.Preview = preview;
            var ticket = new Ticket(User.FindFirstValue(ClaimTypes.NameIdentifier)!, input, fingerprint);
            page.Token = Protector.Protect(JsonSerializer.Serialize(ticket), TimeSpan.FromMinutes(30));
        }
        return View(nameof(Prepare), page);
    }

    [HttpPost("issue"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Issue([FromForm] string? token, CancellationToken ct)
    {
        Ticket? preview;
        try { preview = JsonSerializer.Deserialize<Ticket>(Protector.Unprotect(token ?? "")); }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        { return BadRequest("Прегледът липсва или е изтекъл. Прегледайте разписката отново."); }
        if (preview == null || preview.Actor != User.FindFirstValue(ClaimTypes.NameIdentifier)) return Forbid();
        var (n, error) = await service.IssueAsync(preview.Input, preview.Fingerprint, User, ct);
        if (error == null)
        {
            TempData["SaleSaved"] = "Разписката е издадена.";
            return RedirectToAction(nameof(Document), new { n });
        }
        var page = await queries.FormAsync(preview.Input, false, ct);
        if (page == null) return Conflict(error);
        page.Error = error;
        return View(nameof(Prepare), page);
    }
}
