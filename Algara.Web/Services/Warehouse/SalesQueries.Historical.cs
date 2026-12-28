using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    // A catalogue handover has no warehouse posting. It stays outside all ordinary
    // invoice pickers, even after the operator has looked at this separate review.
    internal async Task<HistoricalEvidence?> HistoricalAsync(int receiptN, int? recipientN, string? search,
        bool showReports, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company ||
            await WarehouseCutover.ActiveCompanyAsync(db, ct) != company.N) return null;
        var receipt = await Documents(company.N).Include(d => d.Items).SingleOrDefaultAsync(d =>
            d.N == receiptN && d.DocumentTypeN == DocumentType.Receipt && d.Direction == DocumentDirection.Outgoing &&
            d.OrderN.HasValue && d.HandoverOn.HasValue && d.Items.Any(i => i.IsCatalogueIssue), ct);
        if (receipt?.OrderN is not int orderN || receipt.HandoverOn is not DateOnly day ||
            await ReviewEvidenceAsync(company.N, orderN, ct) is not { } data || data.Entry.ReceiptN != receiptN)
            return null;

        var order = data.Order;
        var totals = InvoiceDraftTotals.Calculate(receipt.Items, []);
        var paid = data.Payments.Sum(p => p.Amount);
        var draft = await BuildSaleDraftAsync(company, receipt, totals, [], paid, order.PaymentDueOn,
            order.InvoiceDetails, recipientN, search, null, false, ct);
        if (draft == null) return null;

        var existing = await InvoiceLinkAsync(receiptN, company.N, ct);
        var closed = await db.SalesReports.Where(r => r.CompanyN == company.N && !r.IsSingle)
            .Select(r => r.Period).OrderBy(p => p).ToArrayAsync(ct);
        var problem = existing != null ? null : await HistoricalProblemAsync(data, receipt, draft, day, ct);
        var history = await HistoricalHistoryAsync(company.N, receiptN, orderN, existing, ct);
        var page = new HistoricalInvoicePage
        {
            Draft = draft, HandoverOn = day, DeliveredOn = order.DeliveredOn, Today = draft.InvoiceDate,
            Sale = totals.Total, Paid = paid, Payments = data.Payments, Existing = existing, Problem = problem,
            Periods = showReports ? await ReviewPeriodsAsync(data, ct) : [], History = history
        };
        var version = HistoricalInvoiceRules.Hash(new
        {
            data.Version, receipt.RowVersion, Sale = InvoiceIssuance.Fingerprint(draft), draft.LastNumber,
            draft.Methods, draft.Conflict, draft.RequestedDetails, existing, closed, problem, history
        });
        return new(page, closed, version);
    }

    private async Task<string?> HistoricalProblemAsync(HandoverEvidence data, Document receipt,
        InvoicePreview draft, DateOnly day, CancellationToken ct)
    {
        var order = data.Order;
        if (day >= data.Stock.Activated || day > receipt.DocumentDate || receipt.DocumentDate > draft.InvoiceDate ||
            order.Status == OrderStatus.Delivered && (order.DeliveredOn == null || order.DeliveredOn < day ||
                order.DeliveredOn > draft.InvoiceDate) || data.Entry.HasIssue || data.Stock.Reserved != 0 ||
            receipt.Items.Any(i => i.StockValue != null || !i.IsService && !i.IsCatalogueIssue))
            return "Проверете предаването, датата на доставка и изписването на стоките.";
        if (order.TotalAmount <= 0 || order.CreditedAmount != 0 || order.DebitedAmount != 0 ||
            receipt.TotalAmount != order.TotalAmount || draft.Totals.Total != order.TotalAmount ||
            draft.Deductions.Length != 0 || await Documents(draft.CompanyN).AnyAsync(d => d.SourceDocumentN == receipt.N, ct))
            return "Проверете сумата, корекциите и авансовите фактури по поръчката.";
        if (await Reported(draft.CompanyN).AnyAsync(d => d.N == receipt.N, ct) ||
            await db.SalesReportSources.AnyAsync(s => s.OrderN == order.N || s.DocumentN == receipt.N, ct))
            return "Има вече отчетена сума по поръчката. Оставете случая за сверка със счетоводството.";
        if (await db.ActiveInvoiceReceipts.AnyAsync(r => r.Document.OrderN == order.N, ct) ||
            await db.InvoiceItems.AnyAsync(i => receipt.Items.Select(line => (int?)line.N).Contains(i.DocumentItemN) &&
                i.Invoice.InvoiceTypeN == InvoiceType.Sale && i.Invoice.Status == "Issued", ct))
            return "По продажбата вече има фактура. Проверете свързаните документи.";
        return draft.Conflict;
    }

    private async Task<HandoverReviewEvent[]> HistoricalHistoryAsync(int companyN, int receiptN, int orderN,
        WarehouseOption? existing, CancellationToken ct)
    {
        var history = new List<HandoverReviewEvent>();
        var deferred = await db.Set<OrderEvent>().Where(e => e.OrderN == orderN && e.Action == HistoricalInvoiceRules.Deferred)
            .Select(e => new { e.Details, e.OccurredAtUtc }).ToArrayAsync(ct);
        foreach (var e in deferred)
        {
            if (e.Details != null && JsonSerializer.Deserialize<HistoricalInvoiceRules.Deferral>(e.Details) is { } note &&
                note.CompanyN == companyN && note.ReceiptN == receiptN)
                history.Add(new("Defer", note.Reason, new(e.OccurredAtUtc, TimeSpan.Zero), note.ActorName));
        }
        if (existing != null)
        {
            var audit = await db.InvoiceHistory.AsNoTracking().SingleOrDefaultAsync(h =>
                h.InvoiceN == existing.N && h.Action == HistoricalInvoiceRules.Reviewed, ct);
            if (audit?.Details != null && JsonSerializer.Deserialize<HistoricalInvoiceRules.Review>(audit.Details) is { } review)
                history.Add(new(review.Mode,
                    $"Данъчно събитие {review.TaxDate:dd.MM.yyyy} г. · Период {review.Period:MM.yyyy} · {review.Note}",
                    new(audit.CreatedAtUtc, TimeSpan.Zero), audit.ActorName));
        }
        return history.OrderByDescending(e => e.Created).ThenBy(e => e.Reason, StringComparer.Ordinal).ToArray();
    }
}
