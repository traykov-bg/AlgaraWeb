using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    private IQueryable<InvoiceAdvance> IssuedAdvances(int companyN) =>
        db.InvoiceAdvances.AsNoTracking().Where(a => a.Invoice.CompanyN == companyN &&
            a.Invoice.InvoiceTypeN == InvoiceType.Advance && a.Invoice.Direction == DocumentDirection.Outgoing &&
            a.Invoice.Status == "Issued");

    private IQueryable<OrderPayment> AdvanceCandidates(int? orderN, int companyN) =>
        AdvancePayments(orderN).Where(p => !db.InvoiceAdvances.Any(a =>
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
        long[] ids, int companyN, bool allowNew, CancellationToken ct)
    {
        if (ids.Length == 0) return [];
        var issued = IssuedAdvances(companyN);
        var candidates = AdvanceCandidates(null, companyN);
        var payments = await db.OrderPayments.Where(p => ids.Contains(p.N) &&
                (allowNew && candidates.Any(c => c.N == p.N) || issued.Any(a => a.PaymentN == p.N)))
            .Select(p => new
            {
                p.N, p.OrderN, p.Amount, Total = p.Order.TotalAmount - p.Order.CreditedAmount,
                Reversed = p.Order.Payments.Any(t => t.ReversesN == p.N),
                Transferred = p.Order.Payments.Any(t => t.Kind == PaymentEntryKind.Allocation)
            }).ToListAsync(ct);
        var advances = await InvoicedAdvancesAsync(companyN, payments.Select(p => p.OrderN).Distinct().ToArray(), ct);
        var existing = advances.ToDictionary(a => a.PaymentN);
        var prior = advances.ToLookup(a => a.OrderN);
        return payments.ToDictionary(p => p.N, p =>
        {
            var total = prior[p.OrderN].Sum(a => a.Deduction.RemainingTotal);
            if (existing.TryGetValue(p.N, out var a))
                return new AdvancePaymentLink(new(a.Deduction.InvoiceN, a.Deduction.Number), a.Applied,
                    a.RequiresReview || p.Transferred, !a.Applied && total > p.Total, a.Deduction.RemainingTotal == 0);
            return new AdvancePaymentLink(null, false, p.Reversed || p.Transferred ||
                prior[p.OrderN].Any(x => x.RequiresReview || x.Applied), total + p.Amount > p.Total);
        });
    }

    public async Task<AdvancesPage?> AdvancesAsync(int? orderN, string? q, int page, int pageSize, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company ||
            await WarehouseCutover.ActiveCompanyAsync(db, ct) != company.N) return null;
        var payments = AdvanceCandidates(orderN, company.N);
        AdvanceOrderSummary? summary = null;
        if (orderN is int n)
        {
            var order = await db.Orders.AsNoTracking().Where(o => o.N == n && o.CreationChannel != "DirectSale" &&
                    !db.InvoiceAdvances.Any(a => a.OrderN == o.N && a.Invoice.CompanyN != company.N) &&
                    !db.Documents.Any(d => d.OrderN == o.N && d.DocumentTypeN == DocumentType.Sale &&
                        d.Store.Partner.CompanyPartnerN != company.N))
                .Select(o => new
                {
                    o.ContactName, o.Status, Total = o.TotalAmount - o.CreditedAmount,
                    Items = o.OrderItems.OrderBy(i => i.N).Select(i => i.ProductName).ToList(),
                    Received = o.Payments.Where(p => p.Kind == PaymentEntryKind.Receipt ||
                        p.Kind == PaymentEntryKind.Correction && p.Amount < 0).Sum(p => p.Amount),
                    Refunded = -o.Payments.Where(p => p.Kind == PaymentEntryKind.Refund ||
                        p.Kind == PaymentEntryKind.Correction && p.Amount > 0).Sum(p => p.Amount),
                    Transferred = o.Payments.Where(p => p.Kind == PaymentEntryKind.Allocation).Sum(p => p.Amount)
                }).SingleOrDefaultAsync(ct);
            if (order == null) return null;
            var receipt = await Documents(company.N).Where(d => d.OrderN == n && d.DocumentTypeN == DocumentType.Sale)
                .Select(d => new { d.N, d.CreatedAtUtc, d.SubmissionId }).SingleOrDefaultAsync(ct);
            var issued = IssuedAdvances(company.N).Where(a => a.OrderN == n);
            if (receipt != null)
            {
                // Payments recorded with the sale itself are not advances.
                payments = db.OrderPayments.Where(p => p.OrderN == n && p.Kind == PaymentEntryKind.Receipt &&
                    p.Amount > 0 && p.SubmissionId != receipt.SubmissionId && p.RecordedAtUtc <= receipt.CreatedAtUtc);
            }
            else if (order.Status is not (OrderStatus.Pending or OrderStatus.Confirmed))
                payments = db.OrderPayments.Where(p => p.OrderN == n && issued.Any(a => a.PaymentN == p.N));
            var advances = await InvoicedAdvancesAsync(company.N, [n], ct);
            var invoiced = advances.Sum(a => a.Deduction.RemainingTotal);
            var deductions = await db.InvoiceAdvanceDeductions.AsNoTracking().Where(d => d.Advance.OrderN == n &&
                d.Advance.Invoice.CompanyN == company.N && d.Invoice.CompanyN == company.N &&
                d.Invoice.InvoiceTypeN == InvoiceType.Sale && d.Invoice.Status == "Issued").ToListAsync(ct);
            var deducted = deductions.Sum(d => InvoiceIssuance.ReadDeduction(d).RemainingTotal);
            summary = new(n, order.ContactName, string.Join(", ", order.Items), order.Status, order.Total,
                order.Received, order.Refunded, order.Transferred, invoiced, deducted, receipt?.N,
                receipt == null ? null : await InvoiceLinkAsync(receipt.N, company.N, ct));
        }

        var search = q?.Trim().TrimStart('#', '№', ' ');
        if (search?.Length > 120) search = search[..120];
        if (!string.IsNullOrEmpty(search))
        {
            long.TryParse(search, out var number);
            payments = payments.Where(p => p.OrderN == number || p.N == number ||
                p.Order.ContactName != null && p.Order.ContactName.Contains(search) ||
                p.Order.ContactPhone != null && p.Order.ContactPhone.Contains(search));
        }
        pageSize = ReportPager.Normalize(pageSize);
        var count = await payments.CountAsync(ct);
        page = Math.Clamp(page, 1, ReportPager.PageCount(count, pageSize));
        var records = await payments.OrderByDescending(p => p.PaidOn).ThenByDescending(p => p.N)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(p => new
            {
                p.N, p.OrderN, p.Order.ContactName, p.PaidOn, p.MethodName, p.Amount,
                Adjustments = p.Order.Payments.Where(t => t.ReversesN == p.N).OrderBy(t => t.N)
                    .Select(t => new AdvanceAdjustment(t.N, t.Kind, t.PaidOn, t.MethodName, t.Amount)).ToList()
            }).ToListAsync(ct);
        var links = await AdvanceLinksAsync(records.Select(p => p.N).ToArray(), company.N, summary?.ReceiptN == null, ct);
        var rows = records.Select(p => new AdvancePaymentRow(p.N, p.OrderN, p.ContactName, p.PaidOn, p.MethodName,
            p.Amount, links.GetValueOrDefault(p.N), p.Adjustments)).ToList();
        return new(company.SiteName, search, page, pageSize, count, summary, rows);
    }
}
