using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    private Task<WarehouseOption?> InvoiceLinkAsync(int receiptN, int companyN, CancellationToken ct) =>
        db.ActiveInvoiceReceipts.Where(r => r.DocumentN == receiptN && r.Invoice.CompanyN == companyN &&
                r.Invoice.Direction == DocumentDirection.Outgoing)
            .Select(r => new WarehouseOption(r.InvoiceN, r.Invoice.Number)).SingleOrDefaultAsync(ct);

    public static IQueryable<Document> ReceiptsForInvoice(IQueryable<Document> documents, IQueryable<Order> orders,
        IQueryable<InvoiceReceipt> invoiced, bool externalSale = false) =>
        documents.Where(d => !d.IsCancelled && d.DocumentTypeN == DocumentType.Receipt && d.Direction == DocumentDirection.Outgoing &&
            !d.Items.Any(i => i.IsCatalogueIssue) && !invoiced.Any(r => !r.IsCancelled && r.DocumentN == d.N) &&
            orders.Any(o => o.N == d.OrderN &&
            (o.Status == OrderStatus.Delivered || o.Status == OrderStatus.Shipped) &&
            o.TotalAmount > (externalSale ? 0m : o.CreditedAmount)));

    private IQueryable<Document> AvailableReceipts(int companyN, IQueryable<Document> documents, bool externalSale = false)
    {
        var reported = Reported(companyN);
        return ReceiptsForInvoice(documents, db.Orders, db.InvoiceReceipts, externalSale)
            .Where(d => !reported.Any(r => r.N == d.N));
    }

    public async Task<bool> IsInvoiceSourceAsync(int n, CancellationToken ct, bool externalSale = false) =>
        await CompanyAsync(ct) is { } company && await WarehouseCutover.ActiveCompanyAsync(db, ct) == company.N &&
        await AvailableReceipts(company.N, Documents(company.N), externalSale).AnyAsync(d => d.N == n, ct);

    public async Task<InvoicePage?> IssuedInvoiceAsync(int n, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company) return null;
        if (await StandaloneSales(company.N, includeCancelled: true).AnyAsync(i => i.N == n, ct))
            return await StandaloneAsync(company.N, n, ct, includeCancelled: true);
        var invoice = await db.Invoices.AsNoTracking().Include(i => i.Receipts).ThenInclude(r => r.Document)
            .Include(i => i.Details)
            .Include(i => i.Items).ThenInclude(l => l.Details)
            .Include(i => i.Items).ThenInclude(l => l.SourceInvoiceItem).ThenInclude(s => s!.Invoice)
            .AsSplitQuery().SingleOrDefaultAsync(i => i.N == n && i.CompanyN == company.N &&
                (i.InvoiceTypeN == InvoiceType.Sale || i.InvoiceTypeN == InvoiceType.Advance) &&
                i.Direction == DocumentDirection.Outgoing && (i.Status == "Issued" || i.Status == "Cancelled"), ct);
        if (invoice == null) return null;
        if (invoice.InvoiceTypeN == InvoiceType.Sale)
        {
            if (invoice.Receipts.Count == 0) return null;
            var sale = InvoiceIssuance.Read(invoice);
            // Cancelling just the invoice leaves its receipts available. A later replacement
            // can cancel individual receipts of the same sale, even on a combined invoice.
            if (invoice.Status == "Cancelled")
                sale.CancelledReceipts = await db.InvoiceReceipts.Where(r => r.InvoiceN == n && r.Document.IsCancelled)
                    .Select(r => r.DocumentN).ToHashSetAsync(ct);
            if (!sale.Combined) sale.External = await ExternalSaleInfoAsync(sale, n, invoice.CreatedAtUtc, ct);
            return sale;
        }
        if (invoice.Details == null) return null;
        var page = InvoiceIssuance.ReadAdvance(invoice);
        if (invoice.Status == "Cancelled") return page;
        var original = await db.ExternalAdvanceFiles.Where(f => f.InvoiceN == n)
            .Select(f => f.FileName).SingleOrDefaultAsync(ct);
        if (original != null)
        {
            var receipt = await Documents(company.N).Where(d => d.OrderN == page.OrderN &&
                    d.DocumentTypeN == DocumentType.Receipt)
                .Select(d => new { d.N, d.Number }).SingleOrDefaultAsync(ct);
            page.External = new(n, original, invoice.CreatedAtUtc, receipt?.N, receipt?.Number);
        }
        page.FinalInvoice = await db.InvoiceAdvanceDeductions.Where(d => d.SourceInvoiceItem!.InvoiceN == n &&
                d.Invoice.CompanyN == company.N && d.Invoice.Direction == DocumentDirection.Outgoing)
            .Select(d => new WarehouseOption(d.InvoiceN, d.Invoice.Number)).SingleOrDefaultAsync(ct);
        var current = (await InvoicedAdvancesAsync(company.N, [page.OrderN], ct))
            .SingleOrDefault(a => a.Deduction.InvoiceN == n);
        page.CreditNotes = current?.Deduction.CreditNotes ?? [];
        page.RequiresReview = current == null || current.RequiresReview ||
            await AllocationConflictAsync(page.OrderN, true, ct);
        return page;
    }

    // Read a fresh projection for each preview. Nothing here allocates an invoice number or changes the sale.
    public async Task<InvoicePreview?> InvoiceAsync(int n, int? recipientN, string? recipientSearch,
        int? methodN, CancellationToken ct, bool noExternalAdvance = false) =>
        (await LoadSaleAsync(n, recipientN, recipientSearch, methodN, ct, noExternalAdvance, external: false))?.Draft;

    public Task<ExternalSalePage?> ExternalSaleAsync(int n, int? recipientN, string? recipientSearch,
        int? methodN, CancellationToken ct) =>
        LoadSaleAsync(n, recipientN, recipientSearch, methodN, ct, noExternalAdvance: false, external: true);

    private async Task<ExternalSalePage?> LoadSaleAsync(int n, int? recipientN, string? recipientSearch,
        int? methodN, CancellationToken ct, bool noExternalAdvance, bool external)
    {
        if (await CompanyAsync(ct) is not { } company ||
            await WarehouseCutover.ActiveCompanyAsync(db, ct) != company.N) return null;
        var receipt = await AvailableReceipts(company.N, Documents(company.N), external)
            .Include(d => d.Items).SingleOrDefaultAsync(d => d.N == n, ct);
        if (receipt == null) return null;

        var credits = await Documents(company.N).Where(d => d.SourceDocumentN == n && d.DocumentTypeN == DocumentType.Credit)
            .Include(d => d.Items).OrderBy(d => d.N).ToListAsync(ct);
        var totals = InvoiceDraftTotals.Calculate(receipt.Items, credits.SelectMany(d => d.Items));
        var order = await db.Orders.Where(o => o.N == receipt.OrderN).Select(o => new
        {
            o.InvoiceDetails, o.PaymentDueOn, o.TotalAmount, o.CreditedAmount,
            Paid = o.Payments.Sum(p => (decimal?)p.Amount) ?? 0m
        }).SingleAsync(ct);
        if (totals.Total != order.TotalAmount - order.CreditedAmount || totals.Total < 0 ||
            !external && totals.Total == 0) return null;
        var currentTotal = totals.Total;
        ExternalSaleCredit[] corrections = [];
        if (external)
        {
            // A late registration starts from the original lines, before any credit receipts.
            totals = InvoiceDraftTotals.Calculate(receipt.Items, []);
            if (totals.Total != order.TotalAmount || totals.Total != receipt.TotalAmount ||
                credits.Sum(c => c.TotalAmount) != order.CreditedAmount ||
                !TryReadCredits(receipt, credits, out corrections)) return null;
        }

        var draft = await BuildSaleDraftAsync(company, receipt, totals, external ? [] : credits.Select(d => d.Number).ToArray(),
            order.Paid, order.PaymentDueOn, order.InvoiceDetails, recipientN, recipientSearch, methodN, noExternalAdvance, ct);
        return draft == null ? null : new(draft, corrections, currentTotal, order.Paid);
    }

    // A direct sale has no order key until posting. A payment collected at the till
    // belongs to the handover and is never an advance against the new invoice.
    internal Task<InvoicePreview?> JointInvoiceAsync(Partner company, Document receipt, Order order,
        int? methodN, CancellationToken ct) =>
        BuildSaleDraftAsync(company, receipt, InvoiceDraftTotals.Calculate(receipt.Items, []), [],
            receipt.PaidAtIssue, receipt.DueOn, order.InvoiceDetails, receipt.PartnerN, null, methodN, false, ct);

    private async Task<InvoicePreview?> BuildSaleDraftAsync(Partner company, Document receipt, InvoiceDraftTotals totals,
        string[] credits, decimal paid, DateOnly? paymentDue, string? requested, int? recipientN, string? recipientSearch,
        int? methodN, bool noExternalAdvance, CancellationToken ct)
    {
        // A delivery site can differ from its billing company. A retail placeholder is never a recipient.
        var orderN = receipt.OrderN.GetValueOrDefault();
        var advances = orderN == 0 ? [] : await InvoicedAdvancesAsync(company.N, [orderN], ct);
        var selected = recipientN ?? advances.FirstOrDefault()?.PartnerN ?? receipt.PartnerN;
        var partner = await RecipientAsync(company.N, selected, ct);
        if (recipientN.HasValue && partner == null) return null;
        var billing = partner?.Company ?? partner;
        var conflict = orderN == 0 ? null : await AdvanceConflictAsync(company.N, orderN, advances, billing, null, ct);
        var unbilled = orderN == 0 ? [] : await UnbilledAsync(receipt, advances, ct);
        var deductions = advances.Select(a => a.Deduction).ToArray();
        var methods = await db.PaymentMethods.Where(m => m.IsActive).OrderBy(m => m.N)
            .Select(m => new WarehouseOption(m.N, m.Name)).ToListAsync(ct);
        var method = methods.FirstOrDefault(m => m.N == (methodN ?? receipt.PayType));
        if (methodN is not (null or 0) && method == null) return null;
        var lastNumber = await LastInvoiceNumberAsync(company.N, ct);
        var search = recipientSearch?.Trim();
        if (search?.Length > 120) search = search[..120];
        return new InvoicePreview
        {
            Receipt = new(receipt.N, orderN, receipt.Number, receipt.DocumentDate, receipt.DepositAtIssue),
            Totals = totals.Deduct(deductions), InvoiceDate = PaymentRules.Today(clock), LastNumber = lastNumber,
            Deductions = deductions, UnbilledPayments = unbilled, Conflict = conflict,
            NoExternalAdvance = noExternalAdvance &&
                (unbilled.Length > 0 || receipt.DepositAtIssue > deductions.Sum(a => a.Total)),
            DueOn = totals.Total > paid ? paymentDue ?? receipt.DueOn : null,
            Store = Party(receipt.IssuerSnapshot, true), Methods = methods,
            MethodN = method?.N, PaymentMethod = method?.Name, CompanyN = company.N,
            Issuer = InvoiceParty.From(company), RequestedDetails = requested,
            Recipient = billing == null ? null : InvoiceParty.From(billing), BillingPartnerN = billing?.N,
            RecipientN = partner?.N, RecipientSearch = search,
            Matches = string.IsNullOrEmpty(search) ? [] : await CustomersAsync(search, ct),
            CreditNumbers = credits
        };
    }
}
