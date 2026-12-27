using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Services;
using Algara.Web.Services.Inquiries;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Algara.Web.Controllers;

[Authorize(Policy = "Staff")]
[RequirePermission(PermissionCatalog.Settings.Manage, PermissionCatalog.Partners.View, PermissionCatalog.Payments.View)]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
[Route("admin/supplier-invoices")]
public sealed class AdminSupplierInvoicesController(SupplierInvoiceQueries queries, WarehousePostingService service,
    StaffAccessService access, IDataProtectionProvider protection, IOptions<MvcOptions> options) : Controller
{
    private sealed record Ticket(string Actor, SupplierInvoiceInput Input, string Fingerprint);
    private ITimeLimitedDataProtector Protector =>
        protection.CreateProtector("Algara.SupplierInvoice.Preview.v1").ToTimeLimitedDataProtector();
    private const string InvalidForm = "Проверете датите, редовете и сумите.";
    private Task<bool> AllowedAsync(int typeN, CancellationToken ct) =>
        access.HasPermissionAsync(User, WarehousePostingService.SupplierPermission(typeN), ct);

    [HttpGet("")]
    public async Task<IActionResult> Index(string? q, int? typeN, int page, CancellationToken ct)
        => View(await queries.RegisterAsync(q, typeN, page, ct));

    [HttpGet("create")]
    public async Task<IActionResult> Create(int? supplierN, int? deliveryN, [FromQuery] int[] selected,
        bool expense, int? sourceN, CancellationToken ct, int typeN = InvoiceType.Sale)
    {
        if (!ModelState.IsValid) return BadRequest();
        if (!await AllowedAsync(typeN, ct)) return Forbid();
        var input = new SupplierInvoiceInput
        {
            TypeN = typeN, SupplierN = supplierN ?? 0, SourceN = sourceN, Expense = expense
        };
        var form = await queries.FormAsync(input, deliveryN, selected, true, ct);
        if (form == null) return NotFound();
        // Keep delivery selection within the MVC collection binding limit. Never truncate a selection.
        if (form.Input.Rows.Count > options.Value.MaxModelBindingCollectionSize)
        {
            form.Input.Rows.Clear();
            form.Error = "Избрани са прекалено много редове за един формуляр. Изберете по-малко доставки.";
        }
        ModelState.Clear();
        return View(form);
    }

    [HttpPost("preview"), ValidateAntiForgeryToken, RequestFormLimits(ValueCountLimit = 4096)]
    public async Task<IActionResult> Preview([FromForm] SupplierInvoiceInput input, CancellationToken ct)
    {
        if (!await AllowedAsync(input.TypeN, ct)) return Forbid();
        var form = await queries.FormAsync(input, null, [], false, ct);
        if (form == null) return BadRequest();
        if (!ModelState.IsValid) form.Error = InvalidForm;
        if (form.Error != null) return View(nameof(Create), form);
        var ticket = new Ticket(User.FindFirstValue(ClaimTypes.NameIdentifier)!, input, SupplierInvoiceRules.Fingerprint(form));
        form.Token = Protector.Protect(JsonSerializer.Serialize(ticket), TimeSpan.FromMinutes(30));
        return View(form);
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

    [HttpPost("edit"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit([FromForm] string? token, CancellationToken ct)
    {
        if (ReadTicket(token) is not { } ticket) return Expired();
        if (!await AllowedAsync(ticket.Input.TypeN, ct)) return Forbid();
        var form = await queries.FormAsync(ticket.Input, null, [], false, ct);
        if (form == null) return NotFound();
        return View(nameof(Create), form);
    }

    private IActionResult Expired()
    {
        TempData["Error"] = "Прегледът липсва или е изтекъл. Започнете отново от получените документи.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("save"), ValidateAntiForgeryToken, RequestSizeLimit(12 * 1024 * 1024)]
    public async Task<IActionResult> Save([FromForm] string? token, [FromForm] bool confirmed,
        IFormFile? original, CancellationToken ct)
    {
        if (ReadTicket(token) is not { } ticket) return Expired();
        if (!await AllowedAsync(ticket.Input.TypeN, ct)) return Forbid();

        async Task<IActionResult> ProblemAsync(string error, int status = 400)
        {
            var page = await queries.FormAsync(ticket.Input, null, [], false, ct);
            if (page == null) return NotFound();
            Response.StatusCode = status;
            page.Error = error;
            return View(nameof(Create), page);
        }

        if (!ModelState.IsValid || !confirmed) return await ProblemAsync("Сверете данните и потвърдете завеждането.");
        // Browsers include an empty file part even when the optional input is untouched.
        var files = Request.Form.Files.Count(f => f.Length != 0 || !string.IsNullOrEmpty(f.FileName));
        if (files != (original == null ? 0 : 1))
            return await ProblemAsync("Изберете само един оригинал.");
        PreparedPrivateDocument? file = null;
        if (original != null)
        {
            try { file = await PrivateDocumentUploads.PrepareOriginalAsync(original, ct); }
            catch (ProductImageValidationException)
            { return await ProblemAsync("Изберете валиден PDF или снимка (JPEG, PNG, WebP) до 5 MB."); }
        }
        var (n, error) = await service.ReceiveInvoiceAsync(ticket.Input, ticket.Fingerprint, file, User, ct);
        return error == null ? Saved(n, "Документът от доставчика е заведен.") : await ProblemAsync(error, 409);
    }

    [HttpGet("{n:int}")]
    public async Task<IActionResult> Details(int n, CancellationToken ct)
        => await queries.DetailsAsync(n, ct) is { } page ? View(page) : NotFound();

    [HttpGet("{n:int}/original")]
    public async Task<IActionResult> Original(int n, CancellationToken ct)
    {
        if (await queries.FileAsync(n, ct) is not { } file ||
            PrivateDocumentUploads.ContentType(Path.GetExtension(file.FileName)) is not { } type) return NotFound();
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers["Content-Security-Policy"] = "frame-ancestors 'none'";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        return File(file.Contents, type, file.FileName);
    }

    [HttpPost("reference"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Reference([FromForm] int n, [FromForm] int companyN, [FromForm] string? number,
        [FromForm] string? previous, CancellationToken ct)
    {
        var page = await queries.DetailsAsync(n, ct);
        if (page == null || page.Invoice.CompanyN != companyN) return NotFound();
        if (!await AllowedAsync(page.Invoice.InvoiceTypeN, ct)) return Forbid();
        var (_, error) = await service.SupplierInvoiceReferenceAsync(companyN, n, page.Invoice.InvoiceTypeN,
            previous, number, User, ct);
        return error == null ? Saved(n, "Оригиналният номер е записан.") : await ShowErrorAsync(n, error, ct);
    }

    [HttpPost("pay"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Payments.Record)]
    public async Task<IActionResult> Pay([FromForm] int n, [FromForm] int companyN, [FromForm] Guid submissionId,
        [ModelBinder(typeof(InquiryPriceBinder))] decimal amount, [FromForm] DateOnly paidOn, [FromForm] int methodN, [FromForm] string? note, CancellationToken ct)
    {
        if (!ModelState.IsValid) return await ShowErrorAsync(n, InvalidForm, ct);
        var (_, error) = await service.PayExpenseAsync(companyN, n, submissionId, amount, paidOn, methodN, note, User, ct);
        return error == null ? Saved(n, "Плащането към доставчика е записано.") : await ShowErrorAsync(n, error, ct);
    }

    private async Task<IActionResult> ShowErrorAsync(int n, string error, CancellationToken ct)
    {
        var page = await queries.DetailsAsync(n, ct);
        if (page == null) return NotFound();
        page.Error = error;
        Response.StatusCode = 409;
        return View(nameof(Details), page);
    }

    private IActionResult Saved(int n, string message)
    {
        TempData["SupplierSaved"] = message;
        return RedirectToAction(nameof(Details), new { n });
    }
}
