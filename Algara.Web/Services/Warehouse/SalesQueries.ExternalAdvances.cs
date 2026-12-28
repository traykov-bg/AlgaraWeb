using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    public Task<AdvancesPage?> ExternalAdvancesAsync(int? orderN, string? q, int page, int pageSize, CancellationToken ct) =>
        ListAdvancesAsync(orderN, q, page, pageSize, external: true, ct);

    private IQueryable<OrderPayment> ExternalAdvanceCandidates(int companyN)
    {
        var reported = Reported(companyN).Where(d => d.DocumentTypeN == DocumentType.Receipt);
        return PaymentsForExternalAdvance(UnreportedAdvancePayments(), db.Documents, db.InvoiceAdvances,
            db.InvoiceReceipts, companyN, PaymentRules.Today(clock))
            .Where(p => !reported.Any(d => d.OrderN == p.OrderN));
    }

    // An existing external advance can still be linked after handover. Both the actual
    // payment date and the ledger timestamp must put the payment before the sale.
    public static IQueryable<OrderPayment> PaymentsForExternalAdvance(IQueryable<OrderPayment> payments,
        IQueryable<Document> documents, IQueryable<InvoiceDetail> advances,
        IQueryable<InvoiceReceipt> invoiced, int companyN, DateOnly today)
    {
        var sales = documents.Where(d => !d.IsCancelled && d.DocumentTypeN == DocumentType.Receipt &&
            d.Direction == DocumentDirection.Outgoing);
        var reopened = ReopenedHandoverOrders(documents, companyN);
        return payments.Where(p =>
            p.Kind == PaymentEntryKind.Receipt && p.Amount > 0 && p.PaidOn <= today &&
            (p.Order.CreationChannel != "DirectSale" || reopened.Contains(p.OrderN)) &&
            !advances.Any(a => !a.IsCancelled && a.PaymentN == p.N) &&
            !advances.Any(a => !a.IsCancelled && a.OrderN == p.OrderN && a.Invoice.CompanyN != companyN) &&
            !invoiced.Any(r => !r.IsCancelled && r.OrderN == p.OrderN) &&
            ((p.Order.Status == OrderStatus.Pending || p.Order.Status == OrderStatus.Confirmed) &&
                !sales.Any(d => d.OrderN == p.OrderN) ||
             (p.Order.Status == OrderStatus.Shipped || p.Order.Status == OrderStatus.Delivered) &&
                sales.Any(d => d.OrderN == p.OrderN && d.Store.Partner.CompanyPartnerN == companyN &&
                    p.SubmissionId != (d.OriginalSubmissionId ?? d.SubmissionId) &&
                    p.RecordedAtUtc <= (d.OriginalCreatedAtUtc ?? d.CreatedAtUtc) && p.PaidOn <= (d.HandoverOn ?? d.DocumentDate) &&
                    !d.Items.Any(i => i.IsCatalogueIssue) &&
                    !invoiced.Any(r => !r.IsCancelled && r.DocumentN == d.N) &&
                    !sales.Any(other => other.OrderN == p.OrderN && other.N != d.N))));
    }
}
