using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;
using static Algara.Web.Services.Warehouse.SalesReportRules;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    // Prepare the report before the handover changes the order, reserves a number or creates a payment.
    // The same query runs under the posting locks immediately before issue.
    public async Task<(SalesReportData? Data, string? Error)> SingleReportAsync(
        Document document, Order order, CancellationToken ct)
    {
        if (document.DocumentTypeN != DocumentType.Receipt || document.Direction != DocumentDirection.Outgoing ||
            document.DocumentDate != ReportToday || document.OrderN.GetValueOrDefault() != order.N ||
            await CompanyAsync(ct) is not { } company ||
            !await Stores(company.N).AnyAsync(s => s.N == document.StoreN, ct))
            return (null, "Проверете фирмата, склада и датата на стоковата разписка.");
        var retail = await RetailPartnerRegistry.ResolveAsync(db, ct);
        if (retail == null || document.PartnerN != retail.N)
            return (null, "За „Отчет продажба“ изберете „Клиент на дребно“.");

        var period = First(document.DocumentDate);
        var closed = (await db.SalesReports.Where(r => !r.IsSingle && r.CompanyN == company.N)
            .Select(r => r.Period).ToArrayAsync(ct)).ToHashSet();
        if (closed.Contains(period))
            return (null, "Месечният отчет за продажбите е приключен. Проверете периода.");

        ReportPayment[] payments = [];
        ReportEntry[] history = [];
        if (order.N > 0)
        {
            if (await db.InvoiceAdvances.AnyAsync(a => a.OrderN == order.N, ct))
                return (null, "Има авансова фактура. Изберете получателя по аванса за окончателно фактуриране.");
            if (await db.ActiveInvoiceReceipts.AnyAsync(r => r.OrderN == order.N, ct) ||
                await db.SalesReportSources.AnyAsync(s => s.OrderN == order.N &&
                    (s.DocumentN != null || s.Report.CompanyN != company.N), ct))
                return (null, "Проверете вече издадените документи по поръчката.");
            payments = await ReportPayments([order.N], document.DocumentDate).ToArrayAsync(ct);
            history = await ReportHistory(company.N, [order.N]).ToArrayAsync(ct);
        }

        // Choosing the single report explicitly settles the order's request for a document.
        // Count only amounts already recognized in a prior monthly report. This month's
        // ordinary receipts and their reversals are covered by the full value of the sale.
        var buyer = new ReportBuyer("retail", retail.SiteName);
        var direct = order.CreationChannel == "DirectSale" && (order.N == 0 ||
            !await ReopenedHandoverOrders(db.Documents, company.N).ContainsAsync(order.N, ct));
        var source = new ReportOrder(order.N, retail.N, null, false, order.Status, direct, order.TotalAmount, false,
            payments.Any(p => p.Kind == PaymentEntryKind.Allocation));
        var sale = new ReportHandover(document.N, order.N, document.Number, document.DocumentDate,
            document.CreatedAtUtc == default ? DateTime.MaxValue : document.CreatedAtUtc,
            document.SubmissionId, document.PartnerN);
        var account = new ReportAccount(period, source, buyer, [sale], [], [], [], history, closed, []);
        DepositResolution? decision = null;
        if (account.ReviewPayments(payments).Length > 0)
        {
            // Validate the decision against the order before this proposed handover.
            // Only the remaining balance is deducted here. The refund itself stays
            // in the monthly report, which will also see the new handover.
            var draft = await ReportDraftAsync(company, period, document.DocumentDate, ct);
            var review = draft.DepositReviews.SingleOrDefault(r => r.OrderN == order.N);
            if (review is not { Resolved: true })
                return (null, "Първо прегледайте корекциите по капарото в месечния отчет или издайте само стокова разписка.");
            var entry = await db.DepositReviews.AsNoTracking().SingleAsync(r => r.N == review.Revision, ct);
            decision = Decision(entry);
        }
        var rows = account.Build([document], payments, decision)
            .Where(d => d.Type == "sale" || d.Type == "deduct" && d.FromNumber != null).ToArray();
        if (rows[0].Reason is { } reason) return (null, reason);
        var data = new SalesReportData(company.N, company.SiteName, company.RegistrationNumber ?? "", company.VatNumber,
            string.Join(", ", new[] { company.City, company.Address }.Where(s => !string.IsNullOrWhiteSpace(s))),
            Month(period), document.DocumentDate, rows) { Included = rows.Select(r => r.Key).ToArray() };
        return (data with { Version = Fingerprint(data) }, null);
    }
}
