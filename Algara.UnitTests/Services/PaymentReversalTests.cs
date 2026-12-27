using Algara.Data.Models;
using Algara.Web.Services.Payments;

namespace Algara.UnitTests.Services;

public sealed class PaymentReversalTests
{
    private static OrderPayment Entry(long n, PaymentEntryKind kind, decimal amount, long? source = null) =>
        new() { N = n, OrderN = 19, Kind = kind, Amount = amount, ReversesN = source };

    [Fact]
    public void CancellingARefundRestoresOnlyTheOriginalDepositAndKeepsTheRefundConsumed()
    {
        OrderPayment[] payments =
        [
            Entry(4, PaymentEntryKind.Receipt, 650),
            Entry(5, PaymentEntryKind.Correction, -100, 4),
            Entry(6, PaymentEntryKind.Refund, -100, 4),
            Entry(7, PaymentEntryKind.Correction, 100, 6),
            Entry(8, PaymentEntryKind.Correction, -100, 4),
            Entry(9, PaymentEntryKind.Correction, -100, 4),
            Entry(10, PaymentEntryKind.Receipt, 100)
        ];

        var used = PaymentRules.AppliedAmounts(payments.AsEnumerable().Reverse());

        Assert.Equal(350m, payments[0].Amount - used[4]);
        Assert.Equal(100m, used[6]);
        Assert.DoesNotContain(10L, used.Keys);
        Assert.Equal(450m, payments.Sum(p => p.Amount));
    }

    [Fact]
    public void MultiplePartialCorrectionsReleaseOnlyTheCancelledPortionToTheCent()
    {
        OrderPayment[] payments =
        [
            Entry(1, PaymentEntryKind.Receipt, 200),
            Entry(2, PaymentEntryKind.Refund, -100, 1),
            Entry(3, PaymentEntryKind.Refund, -35, 1),
            Entry(4, PaymentEntryKind.Correction, 39.99m, 2),
            Entry(5, PaymentEntryKind.Correction, 0.01m, 2)
        ];

        var used = PaymentRules.AppliedAmounts(payments);
        Assert.Equal(95m, used[1]);
        Assert.Equal(40m, used[2]);
        Assert.DoesNotContain(3L, used.Keys);

        var next = Entry(6, PaymentEntryKind.Refund, -105, 1);
        var exhausted = PaymentRules.AppliedAmounts(payments.Append(next));
        Assert.Equal(200m, exhausted[1]);
        Assert.Equal(40m, exhausted[2]);
    }

    [Fact]
    public void RepeatedRefundsAndCancellationsCannotReleaseMoreThanTheOriginalPayment()
    {
        OrderPayment[] payments =
        [
            Entry(1, PaymentEntryKind.Receipt, 100),
            Entry(2, PaymentEntryKind.Refund, -100, 1),
            Entry(3, PaymentEntryKind.Correction, 100, 2),
            Entry(4, PaymentEntryKind.Refund, -100, 1),
            Entry(5, PaymentEntryKind.Correction, 100, 4)
        ];

        var used = PaymentRules.AppliedAmounts(payments);
        Assert.Equal(0m, used[1]);
        Assert.Equal(100m, used[2]);
        Assert.Equal(100m, used[4]);
    }

    [Fact]
    public void ReversingARefundOfAnAllocationDoesNotReleaseTheDistributedAmountOnThePayingOrder()
    {
        var receipt = Entry(1, PaymentEntryKind.Receipt, 150);
        receipt.CombinedInvoiceN = 42;
        var parts = CombinedPaymentRules.Entries(receipt, [new(19, 80), new(20, 70)]).ToList();
        var incoming = Assert.Single(parts, p => p.OrderN == 20);
        incoming.N = 3;
        foreach (var allocation in parts.Where(p => p.Kind == PaymentEntryKind.Allocation))
            allocation.AllocatedFromN = receipt.N;
        parts.Add(new() { N = 4, OrderN = 20, Kind = PaymentEntryKind.Refund, ReversesN = 3, Amount = -70 });
        parts.Add(new() { N = 5, OrderN = 20, Kind = PaymentEntryKind.Correction, ReversesN = 4, Amount = 25 });

        var used = PaymentRules.AppliedAmounts(parts);
        Assert.Equal(80m, receipt.Amount - used[1]);
        Assert.Equal(25m, incoming.Amount - used[3]);
        Assert.Equal(25m, used[4]);
        Assert.Equal(45m, PaymentRules.AppliedAmounts(parts.Where(p => p.OrderN == 20))[3]);
    }
}
