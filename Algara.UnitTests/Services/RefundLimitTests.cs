using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using static Algara.Data.Models.PaymentEntryKind;

namespace Algara.UnitTests.Services;

public sealed class RefundLimitTests
{
    private static OrderPayment Entry(long id, decimal amount, PaymentEntryKind kind = Receipt, long? source = null) =>
        new() { N = id, OrderN = 1026, Kind = kind, Amount = amount, ReversesN = source };

    private static Order Sale(OrderStatus status = OrderStatus.Delivered) => new()
    {
        N = 1026, Status = status, TotalAmount = 768.98m, CreditedAmount = 320m,
        Payments = [Entry(12, 768.98m)]
    };

    private static decimal Limit(Order order, long id, PaymentEntryKind action = Refund) =>
        PaymentRules.ReversalLimit(order, order.Payments.Sum(p => p.Amount), action,
            order.Payments.Single(p => p.N == id));

    [Theory]
    [InlineData(OrderStatus.Shipped)]
    [InlineData(OrderStatus.Delivered)]
    public void Order1026RefundAndCorrectionUseDifferentLimitsBeforeAndAfterSettlement(OrderStatus status)
    {
        var order = Sale(status);
        var original = Assert.Single(order.Payments);
        Assert.Equal(448.98m, order.AmountDue);
        Assert.Equal(320m, Limit(order, 12));
        Assert.Equal(768.98m, Limit(order, 12, Correction));
        Assert.Null(PaymentRules.ReversalError(order, 768.98m, Refund, original, 320m));
        Assert.NotNull(PaymentRules.ReversalError(order, 768.98m, Refund, original, 320.01m));
        order.Payments.Add(Entry(13, -320m, Refund, 12));
        Assert.Equal(0m, Limit(order, 12));
        Assert.Equal(448.98m, Limit(order, 12, Correction));
        Assert.NotNull(PaymentRules.ReversalError(order, 448.98m, Refund, original, 0.01m));
        Assert.NotNull(PaymentRules.ReversalError(order, 448.98m, Refund, original, 320m));
        Assert.NotNull(PaymentRules.ReversalError(order, 448.98m, Correction, original, 320m));
        Assert.Null(PaymentRules.ReversalError(order, 448.98m, Correction, original, 320m, confirmDebt: true));
        Assert.Equal(0m, Limit(order, 13, Correction));
    }

    [Fact]
    public void OnlyTheOutstandingCreditIsRefundableAfterEachPartialRefund()
    {
        var order = Sale();
        order.Payments.Add(Entry(13, -120m, Refund, 12));
        Assert.Equal(200m, Limit(order, 12));
        order.Payments.Add(Entry(14, -199.99m, Refund, 12));
        Assert.Equal(0.01m, Limit(order, 12));
        order.Payments.Add(Entry(15, -0.01m, Refund, 12));
        Assert.Equal(0m, Limit(order, 12));
        order.CreditedAmount += 10.01m;
        Assert.Equal(10.01m, Limit(order, 12));
    }

    [Theory]
    [InlineData(OrderStatus.Pending)]
    [InlineData(OrderStatus.Confirmed)]
    [InlineData(OrderStatus.Cancelled)]
    public void AdvanceAndCancellationRefundsRemainIndependentOfTheSalePrice(OrderStatus status)
    {
        var order = Sale(status);
        order.CreditedAmount = 0m;
        order.Payments = [Entry(12, 200m), Entry(13, -50m, Refund, 12)];
        Assert.Equal(150m, Limit(order, 12));
        Assert.Equal(50m, Limit(order, 13, Correction));
        order.Payments.Add(Entry(14, 20m, Correction, 13));
        Assert.Equal(170m, Limit(order, 12));
        Assert.Equal(30m, Limit(order, 13, Correction));
    }

    [Fact]
    public void ReopenedHandoverUsesAdvanceRulesAgain()
    {
        var order = Sale(OrderStatus.Shipped);
        order.CreationChannel = "DirectSale";
        order.CreditedAmount = 0m;
        Assert.Equal(0m, Limit(order, 12));
        order.Status = OrderStatus.Confirmed;
        Assert.Equal(768.98m, Limit(order, 12));
    }

    [Fact]
    public void AdditionalDebitsAndUnpaidBalancesReduceAvailableExcessToZero()
    {
        var order = Sale();
        order.DebitedAmount = 319.99m;
        Assert.Equal(0.01m, Limit(order, 12));
        order.DebitedAmount = 320m;
        Assert.Equal(0m, Limit(order, 12));
        order.DebitedAmount = 400m;
        Assert.Equal(0m, Limit(order, 12));
        Assert.Equal(768.98m, Limit(order, 12, Correction));
    }

    [Fact]
    public void SeveralReceiptsShareOneOverpaymentAndRetainSeparateSourceBalances()
    {
        var order = Sale();
        order.Payments = [Entry(12, 200m), Entry(13, 568.98m)];
        Assert.Equal(200m, Limit(order, 12));
        Assert.Equal(320m, Limit(order, 13));
        order.Payments.Add(Entry(14, -150m, Refund, 12));
        Assert.Equal(50m, Limit(order, 12));
        Assert.Equal(170m, Limit(order, 13));
        order.Payments.Add(Entry(15, -170m, Refund, 13));
        Assert.Equal(0m, Limit(order, 12));
        Assert.Equal(0m, Limit(order, 13));
    }

    [Fact]
    public void AnAllocationCanOnlySettleTheExcessOnTheReceivingOrder()
    {
        var order = Sale();
        var outgoing = Entry(13, -200m, Allocation);
        outgoing.AllocatedFromN = 12;
        order.Payments.Add(outgoing);
        Assert.Equal(120m, Limit(order, 12));
        Assert.Equal(0m, Limit(order, 13));
        Assert.Equal(568.98m, Limit(order, 12, Correction));

        var incoming = Entry(14, 200m, Allocation);
        incoming.OrderN = 1027;
        var other = new Order { N = 1027, TotalAmount = 200m, Status = OrderStatus.Shipped,
            CreditedAmount = 12.35m, Payments = [incoming] };
        Assert.Equal(12.35m, Limit(other, 14));
        Assert.Equal(0m, Limit(other, 14, Correction));
        Assert.Equal(0m, PaymentRules.ReversalLimit(order, 568.98m, Refund, incoming));
        Assert.Equal(0m, PaymentRules.ReversalLimit(other, 200m, Refund, order.Payments.First()));
    }

    [Fact]
    public void AdvanceLinkCannotReopenRefundsOnASettledSale()
    {
        var form = new PaymentForm { Order = Sale(), Paid = 768.98m, Methods = [new() { N = 1 }] };
        form.PrepareAdvanceRefund(12, 768.98m);
        Assert.Equal(320m, form.AdvanceRefundLimit);
        form.PrepareAdvanceRefund(12, 120m);
        Assert.Equal(120m, form.AdvanceRefundLimit);
        var settled = new PaymentForm { Order = Sale(), Paid = 448.98m, Methods = form.Methods };
        settled.Order.Payments.Add(Entry(13, -320m, Refund, 12));
        settled.PrepareAdvanceRefund(12, 768.98m);
        Assert.Equal(0m, settled.AdvanceRefundLimit);
        Assert.Null(settled.ReversesN);
    }
}
