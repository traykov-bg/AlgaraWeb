using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    private sealed class CreditCandidate
    {
        public int InvoiceN { get; init; }
        public int OrderN { get; init; }
        public int? ReceiptN { get; init; }
        public string? ReceiptNumber { get; init; }
        public string? Store { get; init; }
        public long? PaymentN { get; init; }
        public decimal Total { get; init; }
        public bool Combined { get; init; }
        public decimal Used { get; init; }
        public decimal Limit { get; init; }
    }

    private IQueryable<CreditCandidate> CreditSales(int companyN)
    {
        // The invoice already reflects discounts, prior credits and deducted advances. Only
        // subtract subsequent receipts, regardless of whether a note has since been issued.
        var afterIssue = db.Database.SqlQuery<int>($"""
            SELECT d.N AS [Value] FROM Documents d
            JOIN InvoiceReceipts r ON r.DocumentN = d.SourceDocumentN AND r.OrderN = d.OrderN
            JOIN Invoices i ON i.N = r.InvoiceN AND i.CompanyN = {companyN}
                AND i.Direction = {(int)DocumentDirection.Outgoing} AND i.InvoiceTypeN = {InvoiceType.Sale}
            WHERE d.DocumentTypeN = {DocumentType.Credit} AND d.IsCancelled = 0 AND d.Direction = {(int)DocumentDirection.Outgoing}
              AND r.IsCancelled = 0 AND i.Status = N'Issued'
              AND NOT EXISTS (SELECT 1 FROM OPENJSON(r.CreditNumbers) j WHERE j.[value] = d.Number)
            """);
        var credits = Documents(companyN).Where(d => afterIssue.Contains(d.N));
        var increases = Debits(companyN).SelectMany(d => d.Invoice.Items)
            .Where(l => l.LineType == InvoiceLineType.Debit);
        // Compare in cents: SQL Server widens decimal SUM to precision 38, so adding a
        // price to that sum can otherwise round away the last cent before comparison.
        return from r in db.ActiveInvoiceReceipts
               join o in db.Orders on r.OrderN equals o.N
               join part in CreditReceiptTotals(companyN) on r.DocumentN equals part.DocumentN
               where r.Document.Store.Partner.CompanyPartnerN == companyN &&
                     r.Document.OrderN == r.OrderN && r.Document.DocumentTypeN == DocumentType.Receipt &&
                     r.Document.Direction == DocumentDirection.Outgoing
               select new CreditCandidate
               {
                   InvoiceN = r.InvoiceN, OrderN = r.OrderN, ReceiptN = r.DocumentN,
                   ReceiptNumber = r.Number, Store = r.Store, Total = part.Total, Combined = r.DocumentDate != null,
                   Used = credits.Where(d => d.SourceDocumentN == r.DocumentN).Sum(d => d.TotalAmount),
                   Limit = r.Document.Store.Partner.IsActive &&
                       (o.Status == OrderStatus.Delivered || o.Status == OrderStatus.Shipped) &&
                       r.Invoice.Items.Any(line => line.LineType == InvoiceLineType.Sale && line.VatRate == 20m &&
                           (r.DocumentDate == null || line.ReceiptDocumentN == r.DocumentN) &&
                           (long)(line.TotalAmount * 100) + increases.Where(l => l.SourceInvoiceItemN == line.N &&
                               l.Invoice.Details!.SourceInvoiceN == r.InvoiceN && l.Invoice.Details.DocumentN == r.DocumentN)
                               .Sum(l => (long)(l.TotalAmount * 100)) >
                           credits.Where(d => d.SourceDocumentN == r.DocumentN &&
                               d.Items.Any(t => t.SourceDocumentItemN == line.DocumentItemN)).Sum(d => (long)(d.TotalAmount * 100)))
                       ? o.TotalAmount + part.PriceIncreases - o.CreditedAmount : 0m
               };
    }

    private IQueryable<CreditCandidate> CreditAdvances(int companyN, DateOnly today)
    {
        // A refund is a real, signed ledger entry. A credit note for that same entry must
        // not consume the advance again. Transfers have no reliable source payment.
        var ledger = EffectiveOrderPayments();
        return IssuedAdvances(companyN).Where(a =>
                a.Invoice.Items.Any(l => l.LineType == InvoiceLineType.Advance && l.VatRate == 20m) &&
                a.Payment!.Kind == PaymentEntryKind.Receipt &&
                a.Payment.Amount == a.Invoice.TotalAmount && a.Payment.PaidOn == a.Invoice.TaxDate &&
                !db.InvoiceAdvanceDeductions.Any(d => d.SourceInvoiceItem!.InvoiceN == a.InvoiceN) &&
                !ledger.Any(t => t.OrderN == a.OrderN &&
                    (t.Kind == PaymentEntryKind.Allocation && t.CombinedInvoiceN == null ||
                     t.ReversesN == a.PaymentN && (t.Kind != PaymentEntryKind.Refund || t.Amount >= 0 ||
                         t.PaidOn < a.Invoice.TaxDate || t.PaidOn > today || t.RecordedAtUtc < a.Invoice.CreatedAtUtc ||
                         ledger.Any(c => c.ReversesN == t.N)))))
            .Select(a => new CreditCandidate
            {
                InvoiceN = a.InvoiceN, OrderN = a.OrderN!.Value, PaymentN = a.PaymentN, Total = a.Invoice.TotalAmount,
                Combined = false, ReceiptN = null,
                Used = -a.Order!.Payments.Where(t => t.Kind == PaymentEntryKind.Refund && t.ReversesN == a.PaymentN)
                    .Sum(t => t.Amount),
                // As in PaymentRules.ReversalLimit, only excess funds can be returned
                // after handover. Subtract in cents to preserve the last cent of a SQL SUM.
                Limit = (a.Order!.Payments.Sum(t => (long)(t.Amount * 100)) -
                    (a.Order.Status == OrderStatus.Shipped || a.Order.Status == OrderStatus.Delivered
                        ? (long)((a.Order.TotalAmount + a.Order.DebitedAmount - a.Order.CreditedAmount) * 100)
                        : 0L)) / 100m
            });
    }

    public Task<CreditInvoiceSources?> CreditInvoiceSourcesAsync(bool advances, int? orderN, string? q,
        int page, int pageSize, CancellationToken ct) =>
        ReadCreditInvoicesAsync(advances, null, orderN, q, page, pageSize, ct);

    public async Task<CreditInvoiceSource?> CreditInvoiceSourceAsync(bool advances, int invoiceN, CancellationToken ct,
        int? receiptN = null)
    {
        var result = await ReadCreditInvoicesAsync(advances, invoiceN, null, null, 1, ReportPager.DefaultSize, ct, receiptN);
        return result?.Rows.SingleOrDefault();
    }

    private async Task<CreditInvoiceSources?> ReadCreditInvoicesAsync(bool advances, int? invoiceN, int? orderN,
        string? q, int page, int pageSize, CancellationToken ct, int? receiptN = null)
    {
        if (await CompanyAsync(ct) is not { } company ||
            await WarehouseCutover.ActiveCompanyAsync(db, ct) != company.N) return null;
        var today = PaymentRules.Today(clock);
        var debits = Debits(company.N);
        var invoices = IssuedBy(company.N, advances ? InvoiceType.Advance : InvoiceType.Sale)
            .Where(i => i.InvoiceDate <= today && i.TaxDate <= today &&
                (i.TotalAmount > 0 || !advances && i.TotalAmount == 0 && debits.Any(d => d.SourceInvoiceN == i.N)) &&
                i.PayType > 0 && !string.IsNullOrWhiteSpace(i.PaymentMethod) &&
                !db.InvoiceCreditNotes.Any(c => c.SourceInvoiceN == i.N &&
                    (c.Invoice.CompanyN != company.N || c.Invoice.Direction != DocumentDirection.Outgoing ||
                     c.Invoice.InvoiceTypeN != InvoiceType.Credit ||
                     c.Invoice.Status != "Issued")));
        if (invoiceN.HasValue) invoices = invoices.Where(i => i.N == invoiceN);
        var sources = advances ? CreditAdvances(company.N, today) : CreditSales(company.N);
        // Never guess a source for a combined invoice, even if only one receipt still has a balance.
        if (receiptN.HasValue) sources = sources.Where(s => s.ReceiptN == receiptN);
        else if (!advances && invoiceN.HasValue) invoices = invoices.Where(i => i.Receipts.Count == 1);
        if (orderN.HasValue) sources = sources.Where(s => s.OrderN == orderN);
        var pending = CreditSources(company.N, true).Where(c => c.Status == CreditNoteLink.Waiting);
        var query = from i in invoices
                    join s in sources on i.N equals s.InvoiceN
                    where s.Total > s.Used && s.Limit > 0 ||
                          pending.Any(c => c.SourceInvoiceN == i.N && (advances || c.SaleN == s.ReceiptN))
                    select new { i.N, i.Number, i.InvoiceDate, i.PartnerSnapshot, Source = s };
        var search = q?.Trim().TrimStart('#', '№', ' ');
        if (search?.Length > 120) search = search[..120];
        if (!string.IsNullOrEmpty(search))
        {
            var matches = db.Database.SqlQuery<int>($"""
                SELECT N AS [Value] FROM Invoices WHERE CompanyN = {company.N}
                AND CHARINDEX({search}, JSON_VALUE(PartnerSnapshot, '$.Name') COLLATE Cyrillic_General_CI_AS) > 0
                """);
            var number = !search.StartsWith('0') && long.TryParse(search, out var n) && n > 0 ? n : 0L;
            query = advances
                ? query.Where(i => i.Number.Contains(search) || matches.Contains(i.N) ||
                    number > 0 && (i.Source.OrderN == number || i.Source.PaymentN == number))
                : query.Where(i => i.Number.Contains(search) || matches.Contains(i.N) ||
                    number > 0 && i.Source.OrderN == number || i.Source.ReceiptNumber!.Contains(search));
        }

        pageSize = ReportPager.Normalize(pageSize);
        var count = invoiceN.HasValue ? 1 : await query.CountAsync(ct);
        page = Math.Clamp(page, 1, ReportPager.PageCount(count, pageSize));
        var sorted = query.OrderByDescending(i => i.InvoiceDate).ThenByDescending(i => i.N);
        if (!advances) sorted = sorted.ThenBy(i => i.Source.ReceiptN);
        var records = await sorted.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var ids = records.Select(i => i.N).ToArray();
        List<CreditNoteLink> links = ids.Length == 0 ? [] : await pending
            .Where(c => c.SourceInvoiceN.HasValue && ids.Contains(c.SourceInvoiceN.Value))
            .OrderBy(c => c.Date).ThenBy(c => c.DocumentN).ThenBy(c => c.RefundN).ToListAsync(ct);
        var byReceipt = links.ToLookup(c => (c.SourceInvoiceN!.Value, c.SaleN));
        var rows = records.Select(i => new CreditInvoiceSource(i.N, i.Number, i.InvoiceDate,
            JsonSerializer.Deserialize<InvoiceParty>(i.PartnerSnapshot)?.Name, i.Source.OrderN, i.Source.ReceiptN,
            i.Source.ReceiptNumber, i.Source.Store, i.Source.PaymentN, i.Source.Total,
            Math.Max(0m, Math.Min(i.Source.Total - i.Source.Used, i.Source.Limit)),
            byReceipt[(i.N, i.Source.ReceiptN)].ToList(), i.Source.Combined)).ToList();
        return new(company.SiteName, advances, orderN, search, page, pageSize, count, rows);
    }
}
