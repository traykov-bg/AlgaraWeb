using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    private IQueryable<InvoiceDetail> IssuedAdvances(int companyN) =>
        db.InvoiceAdvances.AsNoTracking().Where(a => a.Invoice.CompanyN == companyN &&
            a.Invoice.InvoiceTypeN == InvoiceType.Advance && a.Invoice.Direction == DocumentDirection.Outgoing &&
            a.Invoice.Status == "Issued" && a.PaymentN.HasValue && a.OrderN.HasValue);

    private IQueryable<OrderPayment> AdvanceCandidates(int? orderN, int companyN) =>
        AdvancePayments(orderN, companyN).Where(p => !db.InvoiceAdvances.Any(a =>
            a.OrderN == p.OrderN && a.Invoice.CompanyN != companyN));

    // Load the links for an entire payment ledger or register page in one batch.
    public async Task<Dictionary<long, AdvancePaymentLink>> PaymentAdvanceLinksAsync(
        IEnumerable<long> paymentNs, CancellationToken ct)
    {
        var ids = paymentNs.Distinct().ToArray();
        if (ids.Length == 0 || await CompanyAsync(ct) is not { } company) return [];
        return await AdvanceLinksAsync(ids, company.N, await WarehouseCutover.ActiveCompanyAsync(db, ct) == company.N, ct);
    }

    private async Task<Dictionary<long, AdvancePaymentLink>> AdvanceLinksAsync(
        long[] ids, int companyN, bool allowNew, CancellationToken ct, List<InvoicedAdvance>? orderAdvances = null)
    {
        if (ids.Length == 0) return [];
        var issued = IssuedAdvances(companyN);
        var ledger = EffectiveOrderPayments();
        var candidates = AdvanceCandidates(null, companyN);
        var external = ExternalAdvanceCandidates(companyN);
        var payments = await db.OrderPayments.Where(p => ids.Contains(p.N) && p.Kind == PaymentEntryKind.Receipt)
            .Select(p => new
            {
                p.N, p.OrderN, p.Amount, Total = p.Order.TotalAmount + p.Order.DebitedAmount - p.Order.CreditedAmount,
                CanIssue = allowNew && candidates.Any(c => c.N == p.N) && !db.InvoiceAdvances.Any(a => a.PaymentN == p.N),
                CanRegister = allowNew && external.Any(c => c.N == p.N),
                IsExternal = issued.Any(a => a.PaymentN == p.N && a.AdvanceFile != null),
                Reversed = ledger.Any(t => t.OrderN == p.OrderN && t.ReversesN == p.N),
                Transferred = p.Order.Payments.Any(t => t.Kind == PaymentEntryKind.Allocation && t.CombinedInvoiceN == null)
            }).ToListAsync(ct);
        var advances = orderAdvances ??
            await InvoicedAdvancesAsync(companyN, payments.Select(p => p.OrderN).Distinct().ToArray(), ct);
        var existing = advances.ToDictionary(a => a.PaymentN);
        var prior = advances.GroupBy(a => a.OrderN).ToDictionary(g => g.Key, g => new
        {
            Total = g.Sum(a => a.Deduction.RemainingTotal),
            Review = g.Any(a => a.RequiresReview || a.Applied)
        });
        var links = new Dictionary<long, AdvancePaymentLink>();
        foreach (var p in payments)
        {
            var order = prior.GetValueOrDefault(p.OrderN);
            var total = order?.Total ?? 0m;
            if (existing.TryGetValue(p.N, out var a))
            {
                links[p.N] = new(new(a.Deduction.InvoiceN, a.Deduction.Number), a.Applied,
                    a.RequiresReview || p.Transferred, !a.Applied && total > p.Total, a.Deduction.RemainingTotal == 0)
                    { IsExternal = p.IsExternal };
                continue;
            }
            if (!p.CanIssue && !p.CanRegister) continue;
            var changed = p.Reversed || p.Transferred || order?.Review == true;
            links[p.N] = AdvancePaymentLink.ForCandidate(p.CanIssue, p.CanRegister, changed, p.Amount, p.Total - total);
        }
        return links;
    }

    public Task<AdvancesPage?> AdvancesAsync(int? orderN, string? q, int page, int pageSize, CancellationToken ct) =>
        ListAdvancesAsync(orderN, q, page, pageSize, external: false, ct);

    private async Task<AdvancesPage?> ListAdvancesAsync(int? orderN, string? q, int page, int pageSize,
        bool external, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company ||
            await WarehouseCutover.ActiveCompanyAsync(db, ct) != company.N) return null;
        var ledger = EffectiveOrderPayments();
        var payments = external ? ExternalAdvanceCandidates(company.N) : AdvanceCandidates(orderN, company.N);
        AdvanceOrderSummary? summary = null;
        List<InvoicedAdvance>? orderAdvances = null;
        if (orderN is int n)
        {
            var reopened = ReopenedHandoverOrders(db.Documents, company.N);
            var order = await db.Orders.AsNoTracking().Where(o => o.N == n &&
                    (o.CreationChannel != "DirectSale" || reopened.Contains(o.N)) &&
                    !db.InvoiceAdvances.Any(a => a.OrderN == o.N && a.Invoice.CompanyN != company.N) &&
                    !db.ActiveDocuments.Any(d => d.OrderN == o.N && d.DocumentTypeN == DocumentType.Receipt &&
                        d.Direction == DocumentDirection.Outgoing && d.Store.Partner.CompanyPartnerN != company.N))
                .Select(o => new
                {
                    o.ContactName, o.Status, Total = o.TotalAmount + o.DebitedAmount - o.CreditedAmount,
                    Items = o.OrderItems.OrderBy(i => i.N).Select(i => i.ProductName).ToList(),
                    Received = ledger.Where(p => p.OrderN == o.N && (p.Kind == PaymentEntryKind.Receipt ||
                        p.Kind == PaymentEntryKind.Correction && p.Amount < 0)).Sum(p => p.Amount),
                    Refunded = -ledger.Where(p => p.OrderN == o.N && (p.Kind == PaymentEntryKind.Refund ||
                        p.Kind == PaymentEntryKind.Correction && p.Amount > 0)).Sum(p => p.Amount),
                    Transferred = o.Payments.Where(p => p.Kind == PaymentEntryKind.Allocation).Sum(p => p.Amount)
                }).SingleOrDefaultAsync(ct);
            if (order == null) return null;
            var receipts = await Documents(company.N).Where(d => d.OrderN == n && d.DocumentTypeN == DocumentType.Receipt)
                .Select(d => new { d.N, d.HandoverOn, Catalogue = d.Items.Any(i => i.IsCatalogueIssue), CreatedAtUtc = d.OriginalCreatedAtUtc ?? d.CreatedAtUtc,
                    SubmissionId = d.OriginalSubmissionId ?? d.SubmissionId }).Take(2).ToListAsync(ct);
            if (receipts.Count > 1) return null;
            var receipt = receipts.SingleOrDefault();
            if (external)
                payments = payments.Where(p => p.OrderN == n);
            else if (receipt is { Catalogue: false })
            {
                // Payments recorded with the sale itself are not advances.
                payments = db.OrderPayments.Where(p => p.OrderN == n && p.Kind == PaymentEntryKind.Receipt &&
                    p.Amount > 0 && p.CombinedInvoiceN == null &&
                    (!receipt.HandoverOn.HasValue || p.PaidOn <= receipt.HandoverOn) &&
                    p.SubmissionId != receipt.SubmissionId && p.RecordedAtUtc <= receipt.CreatedAtUtc);
            }
            else if (order.Status is not (OrderStatus.Pending or OrderStatus.Confirmed))
            {
                var issued = IssuedAdvances(company.N).Where(a => a.OrderN == n);
                payments = db.OrderPayments.Where(p => p.OrderN == n && issued.Any(a => a.PaymentN == p.N));
            }
            orderAdvances = await InvoicedAdvancesAsync(company.N, [n], ct);
            var invoiced = orderAdvances.Sum(a => a.Deduction.RemainingTotal);
            // The signed deduction is already net of all credits frozen at issue.
            var deducted = -await db.InvoiceAdvanceDeductions.Where(d =>
                    d.SourceInvoiceItem!.Invoice.Details!.OrderN == n && d.SourceInvoiceItem.Invoice.CompanyN == company.N &&
                    d.Invoice.CompanyN == company.N && d.Invoice.Direction == DocumentDirection.Outgoing &&
                    d.Invoice.InvoiceTypeN == InvoiceType.Sale && d.Invoice.Status == "Issued")
                .SumAsync(d => d.TotalAmount, ct);
            summary = new(n, order.ContactName, string.Join(", ", order.Items), order.Status, order.Total,
                order.Received, order.Refunded, order.Transferred, invoiced, deducted, receipt?.N,
                receipt == null ? null : await InvoiceLinkAsync(receipt.N, company.N, ct));
        }

        var search = q?.Trim().TrimStart('#', '№', ' ');
        if (search?.Length > 120) search = search[..120];
        payments = FilterAdvancePayments(payments, search);
        pageSize = ReportPager.Normalize(pageSize);
        var count = await payments.CountAsync(ct);
        page = Math.Clamp(page, 1, ReportPager.PageCount(count, pageSize));
        var records = await payments.OrderByDescending(p => p.PaidOn).ThenByDescending(p => p.N)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(p => new
            {
                p.N, p.OrderN, p.Order.ContactName, p.PaidOn, p.MethodName, p.Amount,
                Adjustments = ledger.Where(t => t.OrderN == p.OrderN && t.ReversesN == p.N).OrderBy(t => t.N)
                    .Select(t => new AdvanceAdjustment(t.N, t.Kind, t.PaidOn, t.MethodName, t.Amount)).ToList()
            }).ToListAsync(ct);
        var links = await AdvanceLinksAsync(records.Select(p => p.N).ToArray(), company.N, true, ct, orderAdvances);
        var rows = records.Select(p => new AdvancePaymentRow(p.N, p.OrderN, p.ContactName, p.PaidOn, p.MethodName,
            p.Amount, links.GetValueOrDefault(p.N), p.Adjustments)).ToList();
        return new(company.SiteName, search, page, pageSize, count, summary, rows);
    }

    public static IQueryable<OrderPayment> FilterAdvancePayments(IQueryable<OrderPayment> payments, string? search)
    {
        if (string.IsNullOrEmpty(search)) return payments;
        long.TryParse(search, out var number);
        return payments.Where(p => p.OrderN == number || p.N == number ||
            p.Order.ContactName != null && p.Order.ContactName.Contains(search) ||
            p.Order.ContactPhone != null && p.Order.ContactPhone.Contains(search));
    }
}
