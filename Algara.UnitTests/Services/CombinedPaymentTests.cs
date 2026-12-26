using Algara.Data.Models;
using Algara.Web.Services.Payments;

namespace Algara.UnitTests.Services;

public class CombinedPaymentTests
{
    private static CombinedBalance Order(int n, int day, decimal sale, decimal paid) =>
        new(n, new DateTime(2026, 12, day), n + 100, n.ToString(), sale, paid, [1]);

    private static CombinedBalance[] Orders() =>
        [Order(583, 15, 190, 70), Order(580, 7, 448, 368), Order(581, 3, 10, 10)];

    [Fact]
    public void AppliesOldestFirstWithOrderNumberBreakingTiesAndNoOverpaymentOffsets()
    {
        Assert.Equal(new[] { new PaymentShare(580, 80), new PaymentShare(583, 70) },
            CombinedPaymentRules.Allocate(Orders(), 150));
        var ties = new[] { Order(2, 1, 150, 100), Order(1, 1, 10, 0), Order(3, 1, 2, 15) };
        Assert.Equal(new[] { new PaymentShare(1, 10), new PaymentShare(2, 0.01m) },
            CombinedPaymentRules.Allocate(ties, 10.01m));
        Assert.Equal(60, CombinedPaymentRules.Allocate(ties, 60).Sum(p => p.Amount));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(200.01)]
    [InlineData(199.999)]
    public void RejectsExcessAndInvalidAmountsEntirely(decimal amount) =>
        Assert.Empty(CombinedPaymentRules.Allocate(Orders(), amount));

    [Fact]
    public void ReceiptIsCountedOnceAndThePositiveShareIsRefundableOnItsOwnOrder()
    {
        var receipt = new OrderPayment
        {
            N = 15, CombinedInvoiceN = 9, OrderN = 580, SubmissionId = Guid.NewGuid(),
            Kind = PaymentEntryKind.Receipt, Amount = 150, MethodN = 1, MethodName = "В брой"
        };
        var parts = CombinedPaymentRules.Allocate(Orders(), receipt.Amount);
        var entries = CombinedPaymentRules.Entries(receipt, parts).ToList();
        Assert.Equal(3, entries.Count);
        Assert.Equal(3, entries.Select(e => e.SubmissionId).Distinct().Count());
        Assert.Same(receipt, Assert.Single(entries, e => e.Kind == PaymentEntryKind.Receipt));
        Assert.Equal(150, entries.Sum(e => e.Amount));
        Assert.Equal(80, entries.Where(e => e.OrderN == 580).Sum(e => e.Amount));
        var other = Assert.Single(entries, e => e.OrderN == 583);
        Assert.Equal(70, other.Amount);
        Assert.True(PaymentRules.CanReverse(PaymentEntryKind.Refund, other));
        Assert.False(PaymentRules.CanReverse(PaymentEntryKind.Refund, entries[1]));
        foreach (var e in entries.Skip(1))
        {
            Assert.Same(receipt, e.AllocatedFrom);
            Assert.Equal(9, e.CombinedInvoiceN);
            e.AllocatedFromN = receipt.N;
        }
        var original = Assert.Single(CombinedPaymentRules.History(entries));
        Assert.Equal(parts, original.Parts);
        Assert.Equal(150, original.Amount);
        entries.Add(new OrderPayment { Kind = PaymentEntryKind.Refund, ReversesN = receipt.N, Amount = -30, OrderN = 580 });
        Assert.Equal(50, receipt.Amount - PaymentRules.AppliedAmounts(entries)[receipt.N]);
    }

    [Fact]
    public void DebitOnOneSettledOrderReopensOnlyThatReceiptForCombinedPayments()
    {
        var orders = new List<CombinedBalance> { Order(580, 7, 448, 448), Order(583, 15, 190, 190) };
        var page = new CombinedPayments(1, 2, "0000000001", new(2026, 12, 21), new(2026, 12, 21), 1, orders, []);
        var previous = page.Fingerprint();
        var affected = new Algara.Data.Models.Order { TotalAmount = 190m, DebitedAmount = 60m };
        orders[1] = orders[1] with { Sale = affected.AmountDue, DebitedAmount = affected.DebitedAmount };
        Assert.NotEqual(previous, page.Fingerprint());
        Assert.Equal(60m, page.Due);
        Assert.Equal(0m, orders[0].Due);
        Assert.Equal(new PaymentShare(583, 25m), Assert.Single(CombinedPaymentRules.Allocate(orders, 25m)));
        orders[1] = orders[1] with { Paid = 215m };
        Assert.Empty(CombinedPaymentRules.Allocate(orders, 35.01m));
        Assert.Equal(new PaymentShare(583, 35m), Assert.Single(CombinedPaymentRules.Allocate(orders, 35m)));
    }

    [Fact]
    public void ReviewIncludesOrderVersionsAndBalancesEvenIfTotalDueDoesNotChange()
    {
        var page = new CombinedPayments(1, 2, "0000000001", new(2026, 12, 21), new(2026, 12, 21), 1,
            Orders().ToList(), []);
        var original = page.Fingerprint();
        page.Orders[0] = page.Orders[0] with { Version = [2] };
        Assert.NotEqual(original, page.Fingerprint());
        page.Orders[0] = page.Orders[0] with { Version = [1], Paid = 80 };
        page.Orders[1] = page.Orders[1] with { Paid = 358 };
        Assert.Equal(200, page.Due);
        Assert.NotEqual(original, page.Fingerprint());
    }
}
