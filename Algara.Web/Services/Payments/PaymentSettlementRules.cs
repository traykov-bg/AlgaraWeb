using Algara.Data.Data;
using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Payments;

public sealed record PaymentSettlement(int DocumentN, string Number, bool Credit, decimal Total,
    decimal Paid, decimal Remaining, decimal Available, decimal Offset, bool NeedsReview);

public static class PaymentSettlementRules
{
    internal sealed record Paper(int N, string Number, int? Source, decimal Amount, DateTime Created);

    public static async Task<IReadOnlyList<PaymentSettlement>> ForOrderAsync(ShopDbContext db, int orderN, CancellationToken ct)
    {
        var order = await db.Orders.AsNoTracking().Include(o => o.Payments)
            .SingleOrDefaultAsync(o => o.N == orderN, ct);
        return order == null ? [] : await ForOrderAsync(db, order, ct);
    }

    public static async Task<IReadOnlyList<PaymentSettlement>> ForOrderAsync(ShopDbContext db, Order order, CancellationToken ct)
    {
        if (order.Status is not (OrderStatus.Shipped or OrderStatus.Delivered)) return [];
        var papers = await db.ActiveDocuments.Where(d => d.OrderN == order.N && d.StandaloneInvoiceN == null &&
                d.Direction == DocumentDirection.Outgoing &&
                (d.DocumentTypeN == DocumentType.Receipt || d.DocumentTypeN == DocumentType.Credit))
            .OrderBy(d => d.N)
            .Select(d => new Paper(d.N, d.Number, d.DocumentTypeN == DocumentType.Credit ? d.SourceDocumentN : null,
                d.TotalAmount, d.OriginalCreatedAtUtc ?? d.CreatedAtUtc)).ToListAsync(ct);
        return Calculate(order, papers);
    }

    internal static IReadOnlyList<PaymentSettlement> Calculate(Order order, IReadOnlyList<Paper> papers)
    {
        var sale = papers.SingleOrDefault(d => d.Source == null);
        if (sale == null) return [];
        var credits = papers.Where(d => d.Source == sale.N).ToArray();
        var net = order.Payments.Sum(p => p.Amount);
        var used = PaymentRules.AppliedAmounts(order.Payments);
        var returned = new Dictionary<int, decimal>();
        decimal unassigned = 0m;
        foreach (var refund in order.Payments.Where(p => p.Kind == PaymentEntryKind.Refund))
        {
            // A refund of a deposit before the credit existed reduces the money
            // available on the sale. Never split older ambiguous refunds by guesswork.
            var value = Math.Max(0m, -refund.Amount - used.GetValueOrDefault(refund.N));
            if (refund.SettlementDocumentN is int id && credits.Any(d => d.N == id))
                returned[id] = returned.GetValueOrDefault(id) + value;
            else if (credits.Any(d => d.Created <= refund.RecordedAtUtc))
                unassigned += value;
        }

        var salePaid = net + returned.Values.Sum() + unassigned;
        var saleTotal = order.TotalAmount + order.DebitedAmount;
        var saleLeft = Math.Max(0m, saleTotal - salePaid);
        var excess = Math.Max(0m, net - order.AmountDue);
        var review = unassigned > 0 || credits.Sum(c => c.Amount) != order.CreditedAmount ||
            credits.Any(c => returned.GetValueOrDefault(c.N) > c.Amount);
        var result = new List<PaymentSettlement>
        {
            new(sale.N, sale.Number, false, saleTotal, salePaid, saleLeft, saleLeft, 0m, review)
        };
        foreach (var credit in credits)
        {
            var paid = returned.GetValueOrDefault(credit.N);
            var left = Math.Max(0m, credit.Amount - paid);
            var available = review ? 0m : Math.Min(left, excess);
            // Show the possible deduction on a single credit. With several credits
            // the operator chooses which to settle, so do not allocate the same gap twice.
            var offset = !review && credits.Count(c => c.Amount > returned.GetValueOrDefault(c.N)) == 1
                ? Math.Min(left, saleLeft) : 0m;
            result.Add(new(credit.N, credit.Number, true, credit.Amount, paid, left, available, offset, review));
        }
        return result;
    }

    public static string? Validate(IReadOnlyList<PaymentSettlement> papers, PaymentEntryKind kind,
        int? documentN, decimal amount)
    {
        if (kind == PaymentEntryKind.Correction)
            return documentN == null ? null : "Корекцията следва оригиналния запис. / A correction follows the original entry.";
        var refund = kind == PaymentEntryKind.Refund;
        if (documentN == null && !papers.Any(p => p.Credit)) return null;
        var target = papers.SingleOrDefault(p => p.DocumentN == documentN);
        if (target == null || target.Credit != refund)
            return refund ? "Изберете кредитна разписка по тази поръчка. / Select a credit receipt for this order."
                : "Изберете стоковата разписка по тази поръчка. / Select the sales receipt for this order.";
        if (target.NeedsReview)
            return "Проверете връзките между плащанията и разписките. / Review the payment links to the receipts.";
        return amount <= target.Available ? null :
            $"Сумата по избраната разписка е до {target.Available:N2} €. / The limit on the selected receipt is {target.Available:N2} €.";
    }
}
