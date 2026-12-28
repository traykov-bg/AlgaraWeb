using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    private const string ReportedDepositConflict =
        "По поръчката има капаро в приключен отчет за продажбите. Преди фактуриране е нужна счетоводна проверка.";

    private IQueryable<OrderPayment> UnreportedAdvancePayments() =>
        db.OrderPayments.AsNoTracking().Where(p => !db.SalesReportSources.Any(s => s.PaymentN == p.N));

    // Refunds and deductions in later reports reduce the original deposit. Never
    // offset money belonging to another issuer or another order.
    public static IQueryable<int> UnsettledDepositOrders(IQueryable<SalesReportSource> sources) =>
        sources.Where(s => s.PaymentN.HasValue)
            .GroupBy(s => new { s.Report.CompanyN, s.OrderN })
            // A separately settled earlier error releases the corresponding deposit without
            // reducing this month's turnover. Its original payment is immutable.
            .Where(g => g.Sum(s => s.Kind == "PriorCorrection" ? s.Payment!.Amount : s.TotalAmount) != 0m)
            .Select(g => g.Key.OrderN);

    // At handover the receipt becomes the only source for a new sales invoice.
    private IQueryable<OrderPayment> AdvancePayments(int? orderN, int companyN)
    {
        var reopened = ReopenedHandoverOrders(db.Documents, companyN);
        return UnreportedAdvancePayments().Where(p => (!orderN.HasValue || p.OrderN == orderN) &&
            p.Kind == PaymentEntryKind.Receipt && p.Amount > 0 &&
            (p.Order.CreationChannel != "DirectSale" || reopened.Contains(p.OrderN)) &&
            (p.Order.Status == OrderStatus.Pending || p.Order.Status == OrderStatus.Confirmed) &&
            !db.ActiveDocuments.Any(d => d.OrderN == p.OrderN && d.DocumentTypeN == DocumentType.Receipt &&
                d.Direction == DocumentDirection.Outgoing));
    }

    public async Task<bool> IsAdvanceSourceAsync(long paymentN, CancellationToken ct) =>
        await CompanyAsync(ct) is { } company && await WarehouseCutover.ActiveCompanyAsync(db, ct) == company.N &&
        await AdvancePayments(null, company.N).AnyAsync(p => p.N == paymentN &&
            !db.InvoiceAdvances.Any(a => a.PaymentN == paymentN), ct);

    private Task<Partner?> RecipientAsync(int companyN, int? selected, CancellationToken ct) =>
        Customers(companyN).AsNoTracking().Include(p => p.Company).SingleOrDefaultAsync(p => p.N == selected, ct);

    private Task<long?> LastInvoiceNumberAsync(int companyN, CancellationToken ct) =>
        db.InvoiceNumbers.Where(c => c.CompanyN == companyN && c.N == InvoiceNumber.Issued)
            .Select(c => (long?)c.LastNumber).SingleOrDefaultAsync(ct);

    private sealed record InvoicedAdvance(int OrderN, long PaymentN, int PartnerN, string Recipient,
        AdvanceDeduction Deduction, bool Applied, bool RequiresReview);

    // Load the same payment and credit history for a draft, an issued advance or a whole register page.
    private async Task<List<InvoicedAdvance>> InvoicedAdvancesAsync(int companyN, int[] orderNs, CancellationToken ct,
        long? pendingRefundN = null)
    {
        if (orderNs.Length == 0) return [];
        var invoices = await IssuedAdvances(companyN).Where(a => orderNs.Contains(a.OrderN!.Value))
            .OrderBy(a => a.InvoiceN)
            .Select(a => new
            {
                a.InvoiceN, OrderN = a.OrderN!.Value, PaymentN = a.PaymentN!.Value, a.Invoice.PartnerN, a.Invoice.PartnerSnapshot,
                ItemN = a.Invoice.Items.Where(l => l.LineType == InvoiceLineType.Advance).Select(l => l.N).FirstOrDefault(),
                a.Invoice.Number, a.Invoice.InvoiceDate, a.Invoice.NetAmount, a.Invoice.VatAmount, a.Invoice.TotalAmount,
                Paid = a.Invoice.Items.Count == 1 && a.Payment!.Kind == PaymentEntryKind.Receipt &&
                    a.Payment.Amount == a.Invoice.TotalAmount &&
                    a.Payment.PaidOn == a.Invoice.TaxDate,
                Applied = db.InvoiceAdvanceDeductions.Any(d => d.SourceInvoiceItem!.InvoiceN == a.InvoiceN)
            }).ToListAsync(ct);
        if (invoices.Count == 0) return [];
        var paymentIds = invoices.Select(a => a.PaymentN).ToArray();
        var ledger = EffectiveOrderPayments();
        var reversals = await ledger.Where(p => p.ReversesN.HasValue && paymentIds.Contains(p.ReversesN.Value))
            .Select(p => new
            {
                p.N, p.OrderN, p.ReversesN, p.Kind, p.Amount, p.PaidOn,
                Corrected = ledger.Any(t => t.ReversesN == p.N)
            }).ToListAsync(ct);
        var invoiceIds = invoices.Select(a => a.InvoiceN).ToArray();
        var notes = await db.InvoiceCreditNotes.Where(c => invoiceIds.Contains(c.SourceInvoiceN!.Value))
            .OrderBy(c => c.InvoiceN)
            .Select(c => new
            {
                SourceInvoiceN = c.SourceInvoiceN!.Value, c.SourceNumber, c.SourceDate, c.OrderN, RefundN = c.PaymentN, c.Invoice.PartnerN,
                c.Invoice.TaxDate, c.Invoice.PartnerSnapshot,
                Issued = c.Invoice.CompanyN == companyN && c.Invoice.InvoiceTypeN == InvoiceType.Credit &&
                    c.Invoice.Direction == DocumentDirection.Outgoing && c.Invoice.Status == "Issued",
                Credit = new AdvanceCredit(c.InvoiceN, c.Invoice.Number, c.Invoice.InvoiceDate,
                    c.Invoice.NetAmount, c.Invoice.VatAmount, c.Invoice.TotalAmount)
            })
            .ToListAsync(ct);

        var byPayment = reversals.ToLookup(p => p.ReversesN!.Value);
        var byInvoice = notes.ToLookup(c => c.SourceInvoiceN);
        var today = PaymentRules.Today(clock);
        var result = new List<InvoicedAdvance>();
        foreach (var a in invoices)
        {
            var pending = byPayment[a.PaymentN].ToDictionary(p => p.N);
            var credits = new List<AdvanceCredit>();
            var review = !a.Paid || a.ItemN == 0;
            foreach (var note in byInvoice[a.InvoiceN])
            {
                // Only an exact match to an uncorrected refund settles that particular reversal.
                if (!note.Issued || note.SourceNumber != a.Number || note.SourceDate != a.InvoiceDate ||
                    note.OrderN != a.OrderN || note.PartnerN != a.PartnerN ||
                    JsonSerializer.Deserialize<InvoiceParty>(note.PartnerSnapshot)?.RegistrationNumber !=
                        JsonSerializer.Deserialize<InvoiceParty>(a.PartnerSnapshot)?.RegistrationNumber ||
                    note.RefundN is not long id || !pending.Remove(id, out var refund) || refund.Corrected ||
                    refund.OrderN != a.OrderN || refund.Kind != PaymentEntryKind.Refund ||
                    refund.Amount != note.Credit.Total || refund.PaidOn != note.TaxDate)
                {
                    review = true;
                    continue;
                }
                credits.Add(note.Credit);
            }
            var deduction = new AdvanceDeduction(a.InvoiceN, a.Number, a.InvoiceDate,
                a.NetAmount, a.VatAmount, a.TotalAmount, credits.Count == 0 ? null : credits.ToArray())
                { SourceInvoiceItemN = a.ItemN };
            if (!deduction.IsValid(today))
            {
                review = true;
                deduction = deduction with { CreditNotes = null };
            }
            // Only the external note preview can project settlement of the refund being reviewed.
            if (pendingRefundN is long refundN) pending.Remove(refundN);
            result.Add(new(a.OrderN, a.PaymentN, a.PartnerN, a.PartnerSnapshot,
                deduction, a.Applied, review || pending.Count != 0));
        }
        return result;
    }

    private async Task<string?> AdvanceConflictAsync(int companyN, int orderN, List<InvoicedAdvance> advances,
        Partner? billing, long? paymentN, CancellationToken ct)
    {
        if (await UnsettledDepositOrders(db.SalesReportSources).ContainsAsync(orderN, ct))
            return ReportedDepositConflict;
        var foreign = await db.InvoiceAdvances.AnyAsync(a => a.OrderN == orderN && a.Invoice.CompanyN != companyN, ct);
        var transfers = await AllocationConflictAsync(orderN, paymentN.HasValue || advances.Count > 0, ct);
        var reversed = paymentN.HasValue && await EffectiveOrderPayments().AnyAsync(p => p.ReversesN == paymentN, ct);
        return AdvanceConflict(advances, billing, foreign, transfers, reversed);
    }

    private static string? AdvanceConflict(List<InvoicedAdvance> advances, Partner? billing,
        bool foreign, bool transfers, bool reversed)
    {
        if (foreign)
            return "Поръчката има авансова фактура от друг издател. Проверете свързаните документи.";
        if (advances.Any(a => a.Applied))
            return "По поръчката вече има приспаднат аванс. Проверете фактурата по разписка.";
        if (advances.Any(a => a.PartnerN != billing?.N ||
            JsonSerializer.Deserialize<InvoiceParty>(a.Recipient)?.RegistrationNumber != billing?.RegistrationNumber))
            return "Получателят трябва да съвпада с този по авансовите фактури. Проверете регистрационния номер.";
        if (transfers)
            return "Има прехвърлено плащане между поръчки. Проверете разпределението на авансите.";
        if (advances.Any(a => a.RequiresReview) || reversed)
            return "Има връщане или корекция по авансово плащане. Проверете свързаните фактури и известия.";
        return null;
    }

    // A split transfers an amount, without identifying which payment it came from.
    // Walk incoming transfers back through earlier splits before clearing a sale for invoicing.
    private async Task<bool> AllocationConflictAsync(int orderN, bool hasAdvance, CancellationToken ct)
    {
        var seen = new HashSet<int> { orderN };
        int[] orders = [orderN];
        while (orders.Length > 0)
        {
            var transfers = await db.OrderPayments.Where(p => orders.Contains(p.OrderN) &&
                    p.Kind == PaymentEntryKind.Allocation && p.CombinedInvoiceN == null)
                .Select(p => new { p.Amount, p.RelatedOrderN }).ToListAsync(ct);
            if (hasAdvance && transfers.Count > 0) return true;
            var incoming = transfers.Where(p => p.Amount > 0).ToArray();
            if (incoming.Any(p => !p.RelatedOrderN.HasValue)) return true;
            orders = incoming.Select(p => p.RelatedOrderN!.Value).Distinct().ToArray();
            if (orders.Any(n => !seen.Add(n))) return true;
            if (orders.Length > 0 && (await db.InvoiceAdvances.AnyAsync(a => orders.Contains(a.OrderN!.Value), ct) ||
                await UnsettledDepositOrders(db.SalesReportSources).AnyAsync(n => orders.Contains(n), ct)))
                return true;
        }
        return false;
    }

    public async Task<AdvancePreview?> AdvanceAsync(long paymentN, int? recipientN, string? recipientSearch,
        CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company ||
            await WarehouseCutover.ActiveCompanyAsync(db, ct) != company.N) return null;
        var payment = await AdvancePayments(null, company.N).Include(p => p.Order)
            .SingleOrDefaultAsync(p => p.N == paymentN, ct);
        if (payment == null || await db.InvoiceAdvances.AnyAsync(a => a.PaymentN == paymentN, ct)) return null;
        var prior = await InvoicedAdvancesAsync(company.N, [payment.OrderN], ct);
        return await BuildAdvanceAsync(company, payment, prior, recipientN, recipientSearch, ct);
    }

    private async Task<AdvancePreview?> BuildAdvanceAsync(Partner company, OrderPayment payment,
        List<InvoicedAdvance> prior, int? recipientN, string? recipientSearch, CancellationToken ct)
    {
        var order = payment.Order;
        var selected = recipientN ?? prior.FirstOrDefault()?.PartnerN ?? order.PartnerN;
        if (selected == null && order.UserN.HasValue)
            selected = (await PaymentRules.PartnerAsync(db, order, ct))?.N;
        var partner = await RecipientAsync(company.N, selected, ct);
        if (recipientN.HasValue && partner == null) return null;
        var billing = partner?.Company ?? partner;
        var conflict = await AdvanceConflictAsync(company.N, order.N, prior, billing, payment.N, ct);
        if (conflict == null && payment.Amount + prior.Sum(a => a.Deduction.RemainingTotal) > order.AmountDue)
            conflict = "Избраното плащане и вече фактурираните аванси надвишават стойността на поръчката.";
        var search = recipientSearch?.Trim();
        if (search?.Length > 120) search = search[..120];
        return new AdvancePreview
        {
            CompanyN = company.N, Issuer = InvoiceParty.From(company),
            RecipientN = partner?.N, BillingPartnerN = billing?.N,
            Recipient = billing == null ? null : InvoiceParty.From(billing),
            RecipientSearch = search, RequestedDetails = order.InvoiceDetails,
            Matches = string.IsNullOrEmpty(search) ? [] : await CustomersAsync(search, ct),
            Payment = new(payment.N, order.N, payment.PaidOn, payment.Amount),
            MethodN = payment.MethodN, PaymentMethod = payment.MethodName,
            InvoiceDate = PaymentRules.Today(clock), LastNumber = await LastInvoiceNumberAsync(company.N, ct),
            Name = $"Аванс по поръчка №{order.N}", Totals = InvoiceDraftTotals.ForAdvance(payment.Amount),
            Conflict = conflict
        };
    }

    private IQueryable<OrderPayment> EarlierPayments() => EffectiveOrderPayments().AsNoTracking()
        .Where(p => p.CombinedInvoiceN == null);

    private async Task<AdvancePayment[]> UnbilledAsync(Document receipt, List<InvoicedAdvance> advances,
        CancellationToken ct)
    {
        var entries = await EarlierPayments().Where(p => p.OrderN == receipt.OrderN &&
                (!receipt.HandoverOn.HasValue || p.PaidOn <= receipt.HandoverOn) &&
                p.RecordedAtUtc <= (receipt.OriginalCreatedAtUtc ?? receipt.CreatedAtUtc) &&
                p.SubmissionId != (receipt.OriginalSubmissionId ?? receipt.SubmissionId))
            .OrderBy(p => p.N).Select(p => new EarlierEntry(p.N, p.OrderN, p.PaidOn, p.Kind, p.Amount, p.ReversesN)).ToListAsync(ct);
        return Unbilled(entries, advances);
    }

    private sealed record EarlierEntry(long N, int OrderN, DateOnly PaidOn, PaymentEntryKind Kind, decimal Amount, long? ReversesN);

    private static AdvancePayment[] Unbilled(IEnumerable<EarlierEntry> entries, List<InvoicedAdvance> advances)
    {
        var reversals = entries.Where(p => p.ReversesN.HasValue).ToLookup(p => p.ReversesN!.Value);
        return entries.Where(p => (p.Kind == PaymentEntryKind.Receipt && !advances.Any(a => a.PaymentN == p.N)) ||
                (p.Kind == PaymentEntryKind.Allocation && p.Amount > 0))
            .Select(p => new AdvancePayment(p.N, p.OrderN, p.PaidOn, p.Amount +
                reversals[p.N].Sum(r => r.Amount + reversals[r.N].Sum(c => c.Amount)), p.Kind == PaymentEntryKind.Allocation))
            .Where(p => p.Amount > 0).ToArray();
    }
}
