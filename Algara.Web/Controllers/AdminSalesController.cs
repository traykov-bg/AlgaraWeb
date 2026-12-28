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
[RequirePermission(PermissionCatalog.Sales.View)]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
[Route("admin/documents")]
public sealed partial class AdminSalesController(SalesQueries queries, WarehousePostingService service,
    StaffAccessService access, IDataProtectionProvider protection) : Controller
{
    private sealed record Ticket(string Actor, SaleInput Input, string Fingerprint, bool SingleReport,
        bool CheckAdvance, bool ZeroInvoice, bool Late);
    private ITimeLimitedDataProtector Protector => protection.CreateProtector("Algara.Sales.Preview.v1").ToTimeLimitedDataProtector();

    [HttpGet("")]
    public async Task<IActionResult> Index([FromQuery] SalesFilter filter, CancellationToken ct) =>
        View(await queries.RegisterAsync(filter, await WarehousePermissions.ReadAsync(access, User, ct), ct));

    [HttpGet("orders"), RequirePermission(PermissionCatalog.Sales.Handover)]
    public Task<IActionResult> Orders(string? q, int page, int pageSize, CancellationToken ct) =>
        Sources(SaleSourcePurpose.Sale, q, page, pageSize, ct);

    [HttpGet("receipts"), RequirePermission(PermissionCatalog.Sales.Correct)]
    public Task<IActionResult> Receipts(string? q, int page, int pageSize, CancellationToken ct) =>
        Sources(SaleSourcePurpose.Credit, q, page, pageSize, ct);

    [HttpGet("invoice-receipts"), RequirePermission(PermissionCatalog.Sales.Issue)]
    public Task<IActionResult> InvoiceReceipts(string? q, int page, int pageSize, CancellationToken ct) =>
        Sources(SaleSourcePurpose.Invoice, q, page, pageSize, ct);

    [HttpGet("advances"), RequirePermission(PermissionCatalog.Sales.Issue)]
    public async Task<IActionResult> Advances(int? orderN, string? q, int page, int pageSize, CancellationToken ct)
    {
        if (!ModelState.IsValid) return BadRequest();
        var result = await queries.AdvancesAsync(orderN, q, page, pageSize, ct);
        return result == null ? RedirectToAction(nameof(Index)) : View(result);
    }

    [HttpGet("advances/{paymentN:long}"), RequirePermission(PermissionCatalog.Sales.Issue)]
    public async Task<IActionResult> Advance([FromRoute] long paymentN, int? recipientN, string? recipientSearch,
        CancellationToken ct)
    {
        if (!ModelState.IsValid) return BadRequest();
        var draft = await queries.AdvanceAsync(paymentN, recipientN, recipientSearch, ct);
        return await ReviewInvoiceAsync(draft, ct);
    }

    [HttpGet("invoices")]
    public async Task<IActionResult> Invoices(string? q, string? method, int page, int pageSize, CancellationToken ct,
        string? kind = null, string? status = null)
    {
        if (!ModelState.IsValid || kind is not (null or "sale" or "advance" or "credit" or "debit") ||
            status is not (null or "all" or "live" or "cancelled" or "replacement")) return BadRequest();
        var register = await queries.InvoiceRegisterAsync(q, method, page, pageSize, ct, kind, status: status);
        return register == null ? RedirectToAction(nameof(Index)) : View(register);
    }

    [HttpGet("invoices/{n:int}")]
    public async Task<IActionResult> IssuedInvoice(int n, CancellationToken ct)
    {
        var cancellation = await queries.CancellationContextAsync(n, null, ct);
        if (cancellation == null) return NotFound();
        ViewData["Cancellation"] = cancellation;
        if (await queries.IssuedDebitNoteAsync(n, ct) is { } debit)
        {
            ViewData["CanCredit"] = !cancellation.Cancelled && debit.Input.ReceiptN is int receiptN &&
                (await queries.DetailAsync(receiptN, ct))?.CanCredit == true;
            return View(nameof(DebitNote), debit);
        }
        var (note, external) = await queries.IssuedCreditNoteAsync(n, ct);
        if (external != null) return View(nameof(ExternalCreditNote), external);
        if (note != null)
        {
            var receipt = note.DocumentN is int id && await access.HasPermissionAsync(User, PermissionCatalog.Sales.Print, ct)
                ? await queries.DetailAsync(id, ct) : null;
            return View(nameof(CreditNote), new CreditNotePage(note, Receipt: receipt));
        }
        var issued = await queries.IssuedInvoiceAsync(n, ct);
        if (issued == null) return NotFound();
        if (!cancellation.Cancelled && issued is (StandalonePreview or InvoicePreview))
        {
            ViewData["DebitLinks"] = await queries.DebitLinksAsync(n, null, ct);
            ViewData["DebitSourceN"] = n;
        }
        if (issued is StandalonePreview standalone) return View("StandaloneIssued", standalone);
        if (cancellation.Cancelled) return View(nameof(Invoice), issued);
        if (issued is AdvancePreview { External: not null } &&
            int.TryParse(Request.Query["methodN"], out var methodN) && methodN > 0)
            ViewData["SaleMethodN"] = methodN;
        ViewData["CreditLinks"] = await queries.InvoiceCreditLinksAsync(n, ct, all: issued is InvoicePreview { External: not null });
        if (issued is InvoicePreview { Combined: true } combined)
        {
            ViewData["CombinedInvoiceN"] = n;
            ViewData["CreditReceipts"] = await queries.CreditableReceiptsAsync(combined, ct);
        }
        else if (issued is InvoicePreview sale)
            ViewData["CanCredit"] = (await queries.DetailAsync(sale.Receipt.N, ct))?.CanCredit == true;
        return View(nameof(Invoice), issued);
    }

    [HttpGet("credit-notes"), RequirePermission(PermissionCatalog.Sales.Correct)]
    public async Task<IActionResult> CreditNotes(int? orderN, string? q, string? state, int page, int pageSize, CancellationToken ct)
    {
        if (!ModelState.IsValid || state is not (null or "waiting" or "all" or "receipts" or "invoices" or "advances"))
            return BadRequest();
        var result = await queries.CreditNotesAsync(orderN, q, state, page, pageSize, ct);
        return result == null ? RedirectToAction(nameof(Index)) : View(result);
    }

    [HttpGet("credit-notes/invoices/{invoiceN:int}/prepare")]
    [RequirePermission(PermissionCatalog.Sales.Correct)]
    public async Task<IActionResult> CreditFromInvoice([FromRoute] int invoiceN, CancellationToken ct,
        [FromQuery] int? receiptN = null)
    {
        if (!ModelState.IsValid) return BadRequest();
        var page = await queries.FormAsync(new SaleInput { SourceInvoiceN = invoiceN, SourceDocumentN = receiptN,
            IssueCreditNote = true }, true, ct);
        if (page == null || page.Error != null)
            return CreditProblem(page?.Error ?? "Проверете избраната фактура и разписката към нея.", 409);
        return View(nameof(Prepare), page);
    }

    private sealed record CreditTicket(string Actor, CreditNoteRequest Request);
    private ITimeLimitedDataProtector CreditProtector =>
        protection.CreateProtector("Algara.CreditNote.Preview.v1").ToTimeLimitedDataProtector();

    [HttpGet("credit-note"), RequirePermission(PermissionCatalog.Sales.Correct)]
    public async Task<IActionResult> CreditNote(int? documentN, long? refundN, CancellationToken ct)
    {
        if (!ModelState.IsValid || documentN.HasValue == refundN.HasValue) return BadRequest();
        var (note, error) = await queries.CreditNoteAsync(documentN, refundN, ct);
        if (note == null) return CreditProblem(error!, 409);
        var request = new CreditNoteRequest(Guid.NewGuid(), note.CompanyN, documentN, refundN, CreditNoteRules.Fingerprint(note));
        var ticket = new CreditTicket(User.FindFirstValue(ClaimTypes.NameIdentifier)!, request);
        var token = CreditProtector.Protect(JsonSerializer.Serialize(ticket), TimeSpan.FromMinutes(30));
        return View(new CreditNotePage(note, token));
    }

    [HttpPost("credit-note/issue"), ValidateAntiForgeryToken]
    [RequirePermission(PermissionCatalog.Sales.Correct)]
    public async Task<IActionResult> IssueCreditNote([FromForm] string? token, [FromForm] bool confirmed, CancellationToken ct)
    {
        if (!confirmed || !ModelState.IsValid || string.IsNullOrWhiteSpace(token)) return BadRequest();
        CreditTicket? ticket;
        try { ticket = JsonSerializer.Deserialize<CreditTicket>(CreditProtector.Unprotect(token)); }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        { return CreditProblem("Прегледът липсва или е изтекъл. Прегледайте известието отново.", 400); }
        if (ticket == null || ticket.Actor != User.FindFirstValue(ClaimTypes.NameIdentifier)) return Forbid();
        var (invoiceN, error) = await service.IssueCreditNoteAsync(ticket.Request, User, ct);
        if (error != null) return CreditProblem(error, 409);
        TempData["InvoiceSaved"] = "Кредитното известие е издадено.";
        return RedirectToAction(nameof(IssuedInvoice), new { n = invoiceN });
    }

    private IActionResult CreditProblem(string message, int status)
    {
        ViewData["CreditNote"] = true;
        return InvoiceProblem(null, message, status);
    }

    private sealed record InvoiceTicket(string Actor, InvoiceRequest Request);
    private ITimeLimitedDataProtector InvoiceProtector =>
        protection.CreateProtector("Algara.Invoice.Preview.v2").ToTimeLimitedDataProtector();

    [HttpGet("{n:int}/invoice"), RequirePermission(PermissionCatalog.Sales.Issue)]
    public async Task<IActionResult> Invoice(int n, int? recipientN, string? recipientSearch, int? methodN,
        string? advanceCheck, CancellationToken ct)
    {
        if (!ModelState.IsValid || advanceCheck is not (null or "none" or "external" or "pending")) return BadRequest();
        var draft = await queries.InvoiceAsync(n, recipientN, recipientSearch, methodN, ct, advanceCheck == "none");
        ViewData["AdvanceCheck"] = advanceCheck;
        if (advanceCheck == "external" && draft is { NeedsAdvanceCheck: true })
            ViewData["ExternalLinks"] = await queries.PaymentAdvanceLinksAsync(
                draft.UnbilledPayments.Where(p => !p.Transferred).Select(p => p.N), ct);
        return await ReviewInvoiceAsync(draft, ct);
    }

    private async Task<IActionResult> ReviewInvoiceAsync(InvoicePage? draft, CancellationToken ct)
    {
        if (draft == null) return NotFound();
        draft.Error = InvoiceIssuance.BlockReason(draft);
        if (draft.Error == null && string.IsNullOrEmpty(draft.RecipientSearch) &&
            await access.HasPermissionAsync(User, PermissionCatalog.Sales.Issue, ct))
        {
            var request = new InvoiceRequest(Guid.NewGuid(), draft.CompanyN, (draft as InvoicePreview)?.Receipt.N,
                draft.RecipientN!.Value, draft.MethodN, InvoiceIssuance.Fingerprint(draft),
                (draft as AdvancePreview)?.Payment.N, draft is InvoicePreview { NoExternalAdvance: true });
            var ticket = new InvoiceTicket(User.FindFirstValue(ClaimTypes.NameIdentifier)!, request);
            draft.IssueToken = InvoiceProtector.Protect(JsonSerializer.Serialize(ticket), TimeSpan.FromMinutes(30));
        }
        return View(nameof(Invoice), draft);
    }

    [HttpPost("advances/{paymentN:long}/issue"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Sales.Issue)]
    public Task<IActionResult> IssueAdvance([FromRoute] long paymentN, [FromForm] string? token,
        [FromForm] bool confirmed, CancellationToken ct) =>
        PostInvoiceAsync(null, paymentN, token, confirmed, ct);

    [HttpPost("{n:int}/invoice/issue"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Sales.Issue)]
    public Task<IActionResult> IssueInvoice([FromRoute] int n, [FromForm] string? token,
        [FromForm] bool confirmed, CancellationToken ct) =>
        PostInvoiceAsync(n, null, token, confirmed, ct);

    private async Task<IActionResult> PostInvoiceAsync(int? n, long? paymentN, string? token, bool confirmed, CancellationToken ct)
    {
        if (!confirmed || !ModelState.IsValid || string.IsNullOrWhiteSpace(token)) return BadRequest();
        InvoiceTicket? ticket;
        try { ticket = JsonSerializer.Deserialize<InvoiceTicket>(InvoiceProtector.Unprotect(token)); }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        {
            return InvoiceProblem(n, "Прегледът липсва или е изтекъл. Прегледайте фактурата отново.", 400);
        }
        if (ticket == null || ticket.Actor != User.FindFirstValue(ClaimTypes.NameIdentifier)) return Forbid();
        if (ticket.Request.ReceiptN != n || ticket.Request.PaymentN != paymentN) return BadRequest();
        var (invoiceN, error) = await service.IssueInvoiceAsync(ticket.Request, User, ct);
        if (error != null) return InvoiceProblem(n, error, 409);
        TempData["InvoiceSaved"] = "Фактурата е издадена.";
        return RedirectToAction(nameof(IssuedInvoice), new { n = invoiceN });
    }

    private IActionResult InvoiceProblem(int? n, string message, int status)
    {
        Response.StatusCode = status;
        ViewData["ReceiptN"] = n;
        return View("InvoiceProblem", message);
    }

    private async Task<IActionResult> Sources(SaleSourcePurpose purpose, string? q, int page, int pageSize, CancellationToken ct)
    {
        var sources = await queries.SourcesAsync(purpose, q, page, pageSize, ct);
        return sources == null ? RedirectToAction(nameof(Index)) : View("Sources", sources);
    }

    [HttpGet("{n:int}")]
    public async Task<IActionResult> Document(int n, CancellationToken ct)
    {
        var page = await queries.DetailAsync(n, ct);
        if (page == null)
        {
            var rights = await WarehousePermissions.ReadAsync(access, User, ct);
            return await queries.CanOpenStockDocumentAsync(n, rights, ct)
                ? RedirectToAction(nameof(Document), "AdminWarehouse", new { n }) : NotFound();
        }
        if (page.Document.DocumentTypeN == DocumentType.Receipt && page.Invoice != null)
        {
            ViewData["Cancellation"] = await queries.CancellationContextAsync(page.Invoice.N, n, ct);
            if (!page.Document.IsCancelled)
            {
                ViewData["DebitLinks"] = await queries.DebitLinksAsync(page.Invoice.N,
                    page.Document.StandaloneInvoiceN.HasValue ? null : n, ct);
                ViewData["DebitSourceN"] = page.Invoice.N;
            }
        }
        if (page.Document.DocumentTypeN == DocumentType.Credit)
        {
            var link = (await queries.DocumentCreditLinksAsync([n], ct)).GetValueOrDefault(n);
            page.CreditLink = link;
            if (link?.Note is { } note)
            {
                ViewData["Cancellation"] = await queries.CancellationContextAsync(note.N, null, ct);
                if (await access.HasPermissionAsync(User, PermissionCatalog.Sales.Print, ct))
                    page.PairedNote = (await queries.IssuedCreditNoteAsync(note.N, ct, forPrint: true)).Internal;
            }
        }
        return View(page);
    }

    [HttpGet("prepare"), RequirePermission(PermissionCatalog.Sales.Handover)]
    public async Task<IActionResult> Prepare(int? orderN, int? storeN, CancellationToken ct, OrderStatus? handover = null)
    {
        var input = new SaleInput { OrderN = orderN, StoreN = storeN ?? 0,
            Status = handover == OrderStatus.Shipped ? OrderStatus.Shipped : OrderStatus.Delivered };
        if (orderN.HasValue && !await access.HasPermissionAsync(User, PermissionCatalog.Orders.View, ct)) return Forbid();
        if (!orderN.HasValue && !await access.HasPermissionAsync(User, PermissionCatalog.Orders.Create, ct)) return Forbid();
        var page = await queries.FormAsync(input, true, ct);
        if (page == null) return NotFound();
        if (page.IsLate && page.Error == HandoverReviewQueue.Left)
            return RedirectToAction(nameof(HandoverReviews), new { orderN });
        if (page.IsLate && page.Error != null && orderN.HasValue &&
            await queries.ExistingHandoverAsync(orderN.Value, ct) is int existing)
            return RedirectToAction(nameof(Document), new { n = existing });
        page.CanIssueInvoice = page.AccountingEnabled && !page.IsLate && await access.HasPermissionAsync(User, PermissionCatalog.Sales.Issue, ct);
        if (!page.CanIssueInvoice) input.IssueInvoice = false;
        if (!await access.HasPermissionAsync(User, PermissionCatalog.Payments.Record, ct)) input.Payment = "none";
        return View(page);
    }

    [HttpGet("{n:int}/credit"), RequirePermission(PermissionCatalog.Sales.Correct)]
    public async Task<IActionResult> Credit(int n, CancellationToken ct)
    {
        var page = await queries.FormAsync(new SaleInput { SourceDocumentN = n }, true, ct);
        return page == null ? NotFound() : View(nameof(Prepare), page);
    }

    [HttpGet("products"), RequirePermission(PermissionCatalog.Sales.Handover, PermissionCatalog.Orders.Create)]
    public async Task<IActionResult> Products(int storeN, string? q, CancellationToken ct) =>
        Json(await queries.ProductsAsync(storeN, q, ct));

    [HttpGet("customers")]
    public async Task<IActionResult> Customers(string? q, CancellationToken ct)
    {
        if (!await access.HasPermissionAsync(User, PermissionCatalog.Sales.Handover, ct) &&
            !await access.HasPermissionAsync(User, PermissionCatalog.Sales.Issue, ct)) return Forbid();
        return Json(await queries.CustomersAsync(q, ct));
    }

    private async Task<bool> CanPostSaleAsync(SaleInput input, CancellationToken ct)
    {
        if (input.OrderN.HasValue && !await access.HasPermissionAsync(User, PermissionCatalog.Orders.View, ct)) return false;
        foreach (var permission in WarehousePostingService.SalePermissions(input))
            if (!await access.HasPermissionAsync(User, permission, ct)) return false;
        return true;
    }

    [HttpPost("preview"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Preview([FromForm] SaleInput input, CancellationToken ct)
    {
        if (input.SourceDocumentN.HasValue && (input.OrderN.HasValue || input.IssueInvoice) ||
            input.IssueCreditNote && !input.SourceDocumentN.HasValue ||
            input.SourceInvoiceN.HasValue && !input.IssueCreditNote)
            return BadRequest();
        var canIssue = await access.HasPermissionAsync(User, PermissionCatalog.Sales.Issue, ct);
        if (!await CanPostSaleAsync(input, ct)) return Forbid();
        var page = await queries.FormAsync(input, false, ct);
        if (input.SourceInvoiceN.HasValue && page?.CreditSource == null)
            return CreditProblem("Фактурата или остатъкът за кредитиране са променени. Изберете фактурата отново.", 409);
        if (page == null) return Conflict("Данните са променени. Отворете формуляра отново.");
        if (page.IsLate && page.Error != null && input.OrderN.HasValue &&
            await queries.ExistingHandoverAsync(input.OrderN.Value, ct) is int existing)
            return RedirectToAction(nameof(Document), new { n = existing });
        page.CanIssueInvoice = page.AccountingEnabled && !page.IsLate && canIssue;
        if (!ModelState.IsValid || !page.SalesActive || page.Error != null) return View(nameof(Prepare), page);
        var (preview, fingerprint, error) = await service.PreviewAsync(input, ct);
        page.Error = error;
        if (preview != null && fingerprint != null)
        {
            page.Preview = preview;
            var ticket = new Ticket(User.FindFirstValue(ClaimTypes.NameIdentifier)!, input, fingerprint,
                preview.SingleReport != null, preview.PairedInvoice?.NeedsAdvanceCheck == true,
                preview.PairedInvoice?.Totals.Total == 0, preview.Document.HandoverOn.HasValue);
            page.Token = Protector.Protect(JsonSerializer.Serialize(ticket), TimeSpan.FromMinutes(30));
        }
        return View(nameof(Prepare), page);
    }

    [HttpPost("issue"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Issue([FromForm] string? token, [FromForm] bool confirmed, CancellationToken ct,
        [FromForm] bool noExternalAdvance = false, [FromForm] bool confirmZero = false)
    {
        Ticket? preview;
        try { preview = JsonSerializer.Deserialize<Ticket>(Protector.Unprotect(token ?? "")); }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        { return BadRequest("Прегледът липсва или е изтекъл. Прегледайте разписката отново."); }
        if (preview == null || preview.Actor != User.FindFirstValue(ClaimTypes.NameIdentifier)) return Forbid();
        if (!await CanPostSaleAsync(preview.Input, ct)) return Forbid();
        if (!ModelState.IsValid || !confirmed && (preview.Late || preview.Input.IssueCreditNote || preview.Input.IssueInvoice) ||
            preview.CheckAdvance && !noExternalAdvance || preview.ZeroInvoice && !confirmZero) return BadRequest();
        var (n, error) = await service.IssueAsync(preview.Input, preview.Fingerprint, User, ct, noExternalAdvance, confirmZero);
        if (error == null)
        {
            TempData["SaleSaved"] = preview.Input.IssueCreditNote ? "Кредитната разписка и кредитното известие са издадени." :
                preview.SingleReport ? "Стоковата разписка и „Отчет продажба“ са издадени." :
                preview.Input.IssueInvoice ? "Стоковата разписка и фактурата са издадени." : "Разписката е издадена.";
            return RedirectToAction(nameof(Document), new { n });
        }
        var page = await queries.FormAsync(preview.Input, false, ct);
        if (preview.Input.SourceInvoiceN.HasValue && page?.CreditSource == null) return CreditProblem(error, 409);
        if (page == null) return Conflict(error);
        page.CanIssueInvoice = page.AccountingEnabled && !page.IsLate && await access.HasPermissionAsync(User, PermissionCatalog.Sales.Issue, ct);
        page.Error = error;
        return View(nameof(Prepare), page);
    }
}
