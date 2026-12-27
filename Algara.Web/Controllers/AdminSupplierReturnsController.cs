using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;

namespace Algara.Web.Controllers;

[Authorize(Policy = "Staff")]
[RequirePermission(PermissionCatalog.Prices.Purchase)]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
[Route("admin/supplier-returns")]
public sealed class AdminSupplierReturnsController(SupplierReturnQueries queries, WarehousePostingService posting,
    IDataProtectionProvider protection) : Controller
{
    private sealed record Ticket(string Actor, SupplierReturnInput Input, string Fingerprint);
    private ITimeLimitedDataProtector Protector =>
        protection.CreateProtector("Algara.SupplierReturn.Preview.v1").ToTimeLimitedDataProtector();

    [HttpGet("create"), RequirePermission(PermissionCatalog.Suppliers.Return)]
    public async Task<IActionResult> Create(int? deliveryN, CancellationToken ct)
    {
        if (!ModelState.IsValid) return BadRequest();
        var page = await queries.FormAsync(new() { DeliveryN = deliveryN ?? 0 }, true, ct);
        if (page == null) return NotFound();
        ModelState.Clear();
        return View(page);
    }

    [HttpPost("preview"), ValidateAntiForgeryToken, RequestFormLimits(ValueCountLimit = 4096)]
    [RequirePermission(PermissionCatalog.Suppliers.Return)]
    public async Task<IActionResult> Preview([FromForm] SupplierReturnInput input, CancellationToken ct)
    {
        var page = await queries.FormAsync(input, false, ct);
        if (page == null) return BadRequest();
        if (!ModelState.IsValid) page.Error = "Проверете въведените количества и редове.";
        if (page.Error != null) return View(nameof(Create), page);
        page.Token = Protector.Protect(JsonSerializer.Serialize(new Ticket(User.FindFirstValue(ClaimTypes.NameIdentifier)!,
            input, SupplierReturnRules.Fingerprint(page))), TimeSpan.FromMinutes(30));
        return View(page);
    }

    private Ticket? ReadTicket(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        try
        {
            var ticket = JsonSerializer.Deserialize<Ticket>(Protector.Unprotect(token));
            return ticket?.Actor == User.FindFirstValue(ClaimTypes.NameIdentifier) ? ticket : null;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException) { return null; }
    }

    [HttpPost("edit"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Suppliers.Return)]
    public async Task<IActionResult> Edit([FromForm] string? token, CancellationToken ct)
    {
        if (ReadTicket(token) is not { } ticket) return Expired();
        var page = await queries.FormAsync(ticket.Input, false, ct);
        return page == null ? NotFound() : View(nameof(Create), page);
    }

    [HttpPost("confirm"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Suppliers.Return)]
    public async Task<IActionResult> Confirm([FromForm] string? token, [FromForm] bool confirmed, CancellationToken ct)
    {
        if (ReadTicket(token) is not { } ticket) return Expired();
        if (!confirmed || !ModelState.IsValid) return BadRequest();
        var (n, error) = await posting.ReturnToSupplierAsync(ticket.Input, ticket.Fingerprint, User, ct);
        if (error == null)
        {
            TempData["SupplierReturnSaved"] = "Връщането е записано. Стоката е изписана и задължението е коригирано.";
            return RedirectToAction(nameof(Details), new { n });
        }
        TempData["SupplierReturnError"] = error;
        return RedirectToAction(nameof(Create), new { deliveryN = ticket.Input.DeliveryN });
    }

    private IActionResult Expired()
    {
        TempData["SupplierReturnError"] = "Прегледът липсва или е изтекъл. Изберете доставката отново.";
        return RedirectToAction(nameof(Create));
    }

    [HttpGet("{n:int}")]
    public async Task<IActionResult> Details(int n, CancellationToken ct)
    {
        var page = await queries.DetailsAsync(n, ct);
        return page == null ? NotFound() : View(page);
    }

    [HttpPost("reference"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Suppliers.Return)]
    public async Task<IActionResult> Reference([FromForm] int companyN, [FromForm] int n, [FromForm] string? previous,
        [FromForm] string? number, CancellationToken ct)
    {
        if (!ModelState.IsValid) return BadRequest();
        var (_, error) = await posting.ReturnReferenceAsync(companyN, n, previous, number, User, ct);
        if (error != null) TempData["SupplierReturnError"] = error;
        else TempData["SupplierReturnSaved"] = "Оригиналният номер е записан.";
        return RedirectToAction(nameof(Details), new { n });
    }
}
