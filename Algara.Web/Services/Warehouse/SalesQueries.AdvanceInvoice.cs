using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    // At handover the receipt becomes the only source for a new sales invoice.
    private IQueryable<OrderPayment> AdvancePayments(int? orderN) =>
        db.OrderPayments.AsNoTracking().Where(p => (!orderN.HasValue || p.OrderN == orderN) &&
            p.Kind == PaymentEntryKind.Receipt && p.Amount > 0 &&
            (p.Order.Status == OrderStatus.Pending || p.Order.Status == OrderStatus.Confirmed) &&
            !db.Documents.Any(d => d.OrderN == p.OrderN && d.DocumentTypeN == DocumentType.Sale));

    public async Task<bool> IsAdvanceSourceAsync(long paymentN, CancellationToken ct) =>
        await CompanyAsync(ct) is { } company && await WarehouseCutover.ActiveCompanyAsync(db, ct) == company.N &&
        await AdvancePayments(null).AnyAsync(p => p.N == paymentN &&
            !db.InvoiceAdvances.Any(a => a.PaymentN == paymentN), ct);

    private Task<Partner?> RecipientAsync(int companyN, int? selected, CancellationToken ct) =>
        Customers(companyN).AsNoTracking().Include(p => p.Company).SingleOrDefaultAsync(p => p.N == selected, ct);

    private Task<long?> LastInvoiceNumberAsync(int companyN, CancellationToken ct) =>
        db.InvoiceNumbers.Where(c => c.CompanyN == companyN && c.N == InvoiceNumber.Issued)
            .Select(c => (long?)c.LastNumber).SingleOrDefaultAsync(ct);

    private sealed record InvoicedAdvance(int N, long PaymentN, int PartnerN, string Number,
        DateOnly InvoiceDate, decimal Net, decimal Vat, decimal Total, string Recipient, bool Applied);

    private Task<List<InvoicedAdvance>> InvoicedAdvancesAsync(int companyN, int orderN, CancellationToken ct) =>
        IssuedAdvances(companyN).Where(a => a.OrderN == orderN)
            .OrderBy(a => a.InvoiceN)
            .Select(a => new InvoicedAdvance(a.InvoiceN, a.PaymentN, a.Invoice.PartnerN, a.Invoice.Number,
                a.Invoice.InvoiceDate, a.Invoice.NetAmount, a.Invoice.VatAmount, a.Invoice.TotalAmount,
                a.Invoice.PartnerSnapshot, db.InvoiceAdvanceDeductions.Any(d => d.AdvanceInvoiceN == a.InvoiceN)))
            .ToListAsync(ct);

    private async Task<string?> AdvanceConflictAsync(int companyN, int orderN, List<InvoicedAdvance> advances,
        Partner? billing, long? paymentN, CancellationToken ct)
    {
        if (await db.InvoiceAdvances.AnyAsync(a => a.OrderN == orderN && a.Invoice.CompanyN != companyN, ct))
            return "Поръчката има авансова фактура от друг издател. Проверете свързаните документи.";
        if (advances.Any(a => a.Applied))
            return "По поръчката вече има приспаднат аванс. Проверете крайната фактура.";
        if (advances.Any(a => a.PartnerN != billing?.N ||
            JsonSerializer.Deserialize<InvoiceParty>(a.Recipient)?.RegistrationNumber != billing?.RegistrationNumber))
            return "Получателят трябва да съвпада с този по авансовите фактури. Проверете регистрационния номер.";
        var movements = db.OrderPayments.Where(p => p.OrderN == orderN);
        if (await AllocationConflictAsync(orderN, paymentN.HasValue || advances.Count > 0, ct))
            return "Има прехвърлено плащане между поръчки. Проверете разпределението на авансите.";
        var payments = advances.Select(a => a.PaymentN).ToList();
        if (paymentN.HasValue) payments.Add(paymentN.Value);
        if (payments.Count > 0 && await movements.AnyAsync(p => p.ReversesN.HasValue &&
                payments.Contains(p.ReversesN.Value), ct))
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
                    p.Kind == PaymentEntryKind.Allocation)
                .Select(p => new { p.Amount, p.RelatedOrderN }).ToListAsync(ct);
            if (hasAdvance && transfers.Count > 0) return true;
            var incoming = transfers.Where(p => p.Amount > 0).ToArray();
            if (incoming.Any(p => !p.RelatedOrderN.HasValue)) return true;
            orders = incoming.Select(p => p.RelatedOrderN!.Value).Distinct().ToArray();
            if (orders.Any(n => !seen.Add(n))) return true;
            if (orders.Length > 0 && await db.InvoiceAdvances.AnyAsync(a => orders.Contains(a.OrderN), ct))
                return true;
        }
        return false;
    }

    public async Task<AdvancePreview?> AdvanceAsync(long paymentN, int? recipientN, string? recipientSearch,
        CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company ||
            await WarehouseCutover.ActiveCompanyAsync(db, ct) != company.N) return null;
        var payment = await AdvancePayments(null).Include(p => p.Order)
            .SingleOrDefaultAsync(p => p.N == paymentN, ct);
        if (payment == null || await db.InvoiceAdvances.AnyAsync(a => a.PaymentN == paymentN, ct)) return null;

        var order = payment.Order;
        var prior = await InvoicedAdvancesAsync(company.N, order.N, ct);
        var selected = recipientN ?? prior.FirstOrDefault()?.PartnerN ?? order.PartnerN;
        if (selected == null && order.UserN.HasValue)
            selected = (await PaymentRules.PartnerAsync(db, order, ct))?.N;
        var partner = await RecipientAsync(company.N, selected, ct);
        if (recipientN.HasValue && partner == null) return null;
        var billing = partner?.Company ?? partner;
        var conflict = await AdvanceConflictAsync(company.N, order.N, prior, billing, payment.N, ct);
        if (payment.Amount + prior.Sum(a => a.Total) > order.AmountDue)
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

    private async Task<AdvancePayment[]> UnbilledAsync(Document receipt, List<InvoicedAdvance> advances,
        CancellationToken ct)
    {
        var entries = await db.OrderPayments.AsNoTracking().Where(p => p.OrderN == receipt.OrderN &&
                p.RecordedAtUtc <= receipt.CreatedAtUtc && p.SubmissionId != receipt.SubmissionId)
            .OrderBy(p => p.N).Select(p => new { p.N, p.OrderN, p.PaidOn, p.Kind, p.Amount, p.ReversesN }).ToListAsync(ct);
        var reversals = entries.Where(p => p.ReversesN.HasValue).ToLookup(p => p.ReversesN!.Value);
        return entries.Where(p => (p.Kind == PaymentEntryKind.Receipt && !advances.Any(a => a.PaymentN == p.N)) ||
                (p.Kind == PaymentEntryKind.Allocation && p.Amount > 0))
            .Select(p => new AdvancePayment(p.N, p.OrderN, p.PaidOn, p.Amount +
                reversals[p.N].Sum(r => r.Amount + reversals[r.N].Sum(c => c.Amount)), p.Kind == PaymentEntryKind.Allocation))
            .Where(p => p.Amount > 0).ToArray();
    }
}
