using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    public async Task<(ExternalCreditNotePage? Page, string? Error)> ExternalCreditNoteAsync(
        int? documentN, long? refundN, CancellationToken ct)
    {
        var (note, error) = await CreditNoteAsync(documentN, refundN, ct, external: true);
        if (note == null) return (null, error);
        var last = await LastInvoiceNumberAsync(note.CompanyN, ct);
        if (last is null or < 0 or > InvoiceNumber.MaxIssuedNumber)
            return (null, "Проверете фирмената номерация на фактурите в „Служебни регистри“.");

        var page = await ExternalNotePageAsync(note, last.Value, ct);
        return page == null ? (null, InvalidOrigin) : (page, null);
    }

    private async Task<ExternalCreditNotePage?> ExternalNotePageAsync(CreditNotePreview note,
        long last, CancellationToken ct, int? invoiceN = null, string? fileName = null, DateTime? registeredAt = null)
    {
        var advance = note.RefundN.HasValue;
        var source = await IssuedBy(note.CompanyN, advance ? InvoiceType.Advance : InvoiceType.Sale)
            .Where(i => i.N == note.SourceInvoiceN && i.Number == note.SourceNumber && i.InvoiceDate == note.SourceDate)
            .Select(i => new
            {
                i.TotalAmount,
                External = db.ExternalSaleFiles.Any(f => f.InvoiceN == i.N) ||
                    db.ExternalAdvanceFiles.Any(f => f.InvoiceN == i.N),
                PaymentN = i.Details != null && i.Details.OrderN == note.OrderN ? i.Details.PaymentN : null,
                Receipt = i.Receipts.Where(r => r.OrderN == note.OrderN &&
                        db.ActiveDocuments.Any(d => d.N == note.DocumentN && d.SourceDocumentN == r.DocumentN &&
                            d.Direction == DocumentDirection.Outgoing && d.DocumentTypeN == DocumentType.Credit) &&
                        r.Document.Store.Partner.CompanyPartnerN == note.CompanyN)
                    .Select(r => new { r.DocumentN, r.Number, r.DocumentDate }).FirstOrDefault()
            }).SingleOrDefaultAsync(ct);
        if (source == null || (advance ? source.PaymentN == null : source.Receipt == null)) return null;

        var debited = advance ? 0m : await Debits(note.CompanyN).Where(d => d.SourceInvoiceN == note.SourceInvoiceN)
            .SumAsync(d => d.Invoice.TotalAmount, ct);
        decimal? receiptTotal = null, receiptAfterCredit = null;
        if (source.Receipt is { DocumentDate: not null } receipt)
        {
            var part = await CreditReceiptTotals(note.CompanyN).SingleAsync(r => r.DocumentN == receipt.DocumentN, ct);
            receiptTotal = part.Total;
            receiptAfterCredit = part.Remaining + (invoiceN == null ? note.Total : 0m);
        }
        var other = await db.InvoiceCreditNotes.Where(c => c.SourceInvoiceN == note.SourceInvoiceN &&
                c.InvoiceN != invoiceN && c.Invoice.CompanyN == note.CompanyN && c.Invoice.Status == "Issued" &&
                c.Invoice.Direction == DocumentDirection.Outgoing && c.Invoice.InvoiceTypeN == InvoiceType.Credit)
            .OrderBy(c => c.InvoiceN)
            .Select(c => new ExternalNoteReference(c.InvoiceN, c.Invoice.Number, c.Invoice.InvoiceDate, c.Invoice.TotalAmount, c.OrderN))
            .ToArrayAsync(ct);
        var order = await db.Orders.Where(o => o.N == note.OrderN)
            .Select(o => new { Total = o.TotalAmount + o.DebitedAmount - o.CreditedAmount,
                Paid = o.Payments.Sum(p => (decimal?)p.Amount) ?? 0m })
            .SingleAsync(ct);

        // Project the balance of linked advances only while the sale is still open for invoicing.
        decimal? toInvoice = null;
        if (advance)
        {
            var advances = await InvoicedAdvancesAsync(note.CompanyN, [note.OrderN], ct,
                pendingRefundN: invoiceN == null ? note.RefundN : null);
            if (advances.Any(a => a.Deduction.InvoiceN == note.SourceInvoiceN) &&
                advances.All(a => !a.Applied && !a.RequiresReview && a.PartnerN == note.PartnerN) &&
                !await db.ActiveInvoiceReceipts.AnyAsync(r => r.OrderN == note.OrderN, ct) &&
                !await AllocationConflictAsync(note.OrderN, true, ct))
            {
                var after = order.Total - advances.Sum(a => a.Deduction.RemainingTotal)
                    - (invoiceN == null ? note.Total : 0m);
                if (after >= 0) toInvoice = after;
            }
        }

        return new(note, last, source.TotalAmount, source.External, source.Receipt?.DocumentN,
            source.Receipt?.Number, source.PaymentN, order.Total, order.Paid, toInvoice, other,
            InvoiceN: invoiceN, FileName: fileName, RegisteredAtUtc: registeredAt,
            ReceiptTotal: receiptTotal, ReceiptAfterCredit: receiptAfterCredit, DebitedAmount: debited);
    }
}
