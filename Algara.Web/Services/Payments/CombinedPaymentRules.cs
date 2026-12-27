using System.Security.Cryptography;
using System.Text.Json;
using Algara.Data.Models;

namespace Algara.Web.Services.Payments;

public sealed record CombinedBalance(int OrderN, DateTime Placed, int DocumentN, string Number,
    decimal Sale, decimal Paid, byte[] Version)
{
    public decimal DebitedAmount { get; init; }
    public decimal Due => Math.Max(0m, Sale - Paid);
    public decimal Excess => Math.Max(0m, Paid - Sale);
}

public sealed record PaymentShare(int OrderN, decimal Amount);
public sealed record CombinedReceipt(long N, int OrderN, DateOnly PaidOn, string Method, decimal Amount, PaymentShare[] Parts);

public sealed record CombinedPayments(int InvoiceN, int CompanyN, string Number, DateOnly InvoiceDate,
    DateOnly Today, int? ExpectedMethod, List<CombinedBalance> Orders, List<PaymentMethod> Methods)
{
    public decimal Due => Orders.Sum(o => o.Due);
    public CombinedReceipt[] History { get; set; } = [];
    public string? Ticket { get; set; }

    public string Fingerprint() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
    {
        InvoiceN, CompanyN, Number, InvoiceDate, Orders, Methods = Methods.Select(m => new { m.N, m.Name })
    })));
}

public sealed record CombinedPaymentTicket(Guid SubmissionId, string Actor, int InvoiceN, string Fingerprint);
public sealed record CombinedPaymentInput(decimal Amount, int MethodN, DateOnly PaidOn, string Location, string? Note);

public static class CombinedPaymentRules
{
    // Do not net an overpayment on one order against a debt on another.
    public static PaymentShare[] Allocate(IEnumerable<CombinedBalance> orders, decimal amount)
    {
        if (!PaymentRules.Money(amount)) return [];
        var parts = new List<PaymentShare>();
        foreach (var order in orders.OrderBy(o => o.Placed).ThenBy(o => o.OrderN))
        {
            if (order.Due == 0) continue;
            var share = Math.Min(order.Due, amount);
            parts.Add(new(order.OrderN, share));
            amount -= share;
            if (amount == 0) return parts.ToArray();
        }
        return [];
    }

    // One incoming movement, then a balanced pair of internal entries per destination.
    // The receipt owner keeps only the first share. The clock and actual method are shared.
    public static IEnumerable<OrderPayment> Entries(OrderPayment receipt, PaymentShare[] parts)
    {
        if (receipt.Kind != PaymentEntryKind.Receipt || receipt.CombinedInvoiceN == null ||
            parts.Length == 0 || parts[0].OrderN != receipt.OrderN || parts.Any(p => p.Amount <= 0) ||
            parts.Select(p => p.OrderN).Distinct().Count() != parts.Length || parts.Sum(p => p.Amount) != receipt.Amount)
            throw new ArgumentException("Invalid distribution.", nameof(parts));

        OrderPayment Transfer(int orderN, int relatedOrderN, decimal amount) => new()
        {
            SubmissionId = Guid.NewGuid(), OrderN = orderN, RelatedOrderN = relatedOrderN,
            Kind = PaymentEntryKind.Allocation, Amount = amount, AllocatedFrom = receipt,
            CombinedInvoiceN = receipt.CombinedInvoiceN, MethodN = receipt.MethodN, MethodName = receipt.MethodName,
            Location = receipt.Location, PaidOn = receipt.PaidOn, RecordedAtUtc = receipt.RecordedAtUtc,
            ActorId = receipt.ActorId, ActorName = receipt.ActorName
        };
        yield return receipt;
        foreach (var part in parts.Skip(1))
        {
            yield return Transfer(receipt.OrderN, part.OrderN, -part.Amount);
            yield return Transfer(part.OrderN, receipt.OrderN, part.Amount);
        }
    }

    public static int[] InvoiceChain(int invoiceN, IReadOnlyDictionary<int, int> predecessors)
    {
        var chain = new HashSet<int>();
        while (chain.Add(invoiceN) && predecessors.TryGetValue(invoiceN, out var previous))
            invoiceN = previous;
        return chain.ToArray();
    }

    public static CombinedReceipt[] History(IEnumerable<OrderPayment> entries)
    {
        // Keep the original distribution even if an order has since received a refund.
        return entries.GroupBy(p => p.AllocatedFromN ?? p.N).OrderByDescending(g => g.Key)
            .Select(g =>
            {
                var receipt = g.Single(p => p.Kind == PaymentEntryKind.Receipt);
                var parts = g.GroupBy(p => p.OrderN).Select(order => new PaymentShare(order.Key, order.Sum(p => p.Amount)));
                return new CombinedReceipt(receipt.N, receipt.OrderN, receipt.PaidOn, receipt.MethodName,
                    receipt.Amount, parts.ToArray());
            }).ToArray();
    }
}
