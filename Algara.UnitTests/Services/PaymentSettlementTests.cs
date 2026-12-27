using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using static Algara.Data.Models.PaymentEntryKind;
using Paper = Algara.Web.Services.Payments.PaymentSettlementRules.Paper;

namespace Algara.UnitTests.Services;

public sealed class PaymentSettlementTests
{
    private static readonly DateTime Day = new(2026, 12, 24);
    private static readonly Paper Sale = new(2, "1", null, 768.98m, Day.AddDays(-3));
    private static readonly Paper Credit = new(7, "5", 2, 320m, Day);
    private static OrderPayment Entry(long id, decimal amount, PaymentEntryKind kind = Receipt,
        long? source = null, int? document = null) =>
        new() { N = id, Amount = amount, OrderN = 1026, Kind = kind, ReversesN = source,
            SettlementDocumentN = document, RecordedAtUtc = Day.AddDays(3) };

    private static Order Example(decimal paid = 768.98m) => new()
    {
        N = 1026, TotalAmount = 768.98m, CreditedAmount = 320, Status = OrderStatus.Delivered,
        Payments = [Entry(12, paid, document: 2)]
    };

    [Fact]
    public void FullSaleRemainsPaidWhenCreditFiveIsSettled()
    {
        var order = Example();
        order.Payments.Add(Entry(20, -320.01m, Correction, 12, 2));
        order.Payments.Add(Entry(21, 320.01m, Correction, 20, 2));
        var before = PaymentSettlementRules.Calculate(order, [Sale, Credit]);
        Assert.Equal(0m, before[0].Remaining);
        Assert.Equal(320m, before[1].Available);
        var form = new PaymentForm { Order = order, Paid = 768.98m, Settlements = before };
        Assert.True(form.SelectSettlement(null));
        Assert.Equal(Refund, form.Kind);
        Assert.Equal(7, form.SettlementDocumentN);
        Assert.False(form.SelectSettlement(2));
        order.Payments.Add(Entry(22, -320m, Refund, 12, 7));
        var after = PaymentSettlementRules.Calculate(order, [Sale, Credit]);
        Assert.Equal(768.98m, after[0].Paid);
        Assert.Equal(320m, after[1].Paid);
        Assert.All(after, d => Assert.Equal(0m, d.Remaining));
        Assert.Equal(order.AmountDue, after[0].Paid - after[1].Paid);
        Assert.NotNull(PaymentSettlementRules.Validate(after, Refund, 7, .01m));
    }

    [Fact]
    public void TwoCreditsRequireTheOperatorToChooseAndLimitMoneyByTheSelectedCredit()
    {
        var order = Example();
        order.CreditedAmount += 199.49m;
        Paper[] papers = [Sale, Credit, new(8, "6", 2, 199.49m, Day)];
        var options = PaymentSettlementRules.Calculate(order, papers);
        var form = new PaymentForm { Order = order, Settlements = options };
        Assert.True(form.SelectSettlement(null));
        Assert.Equal(Refund, form.Kind);
        Assert.Null(form.SettlementDocumentN);
        Assert.NotNull(PaymentSettlementRules.Validate(options, Refund, null, 100m));
        Assert.NotNull(PaymentSettlementRules.Validate(options, Refund, 8, 200m));
        Assert.Null(PaymentSettlementRules.Validate(options, Refund, 7, 200m));
        Assert.NotNull(PaymentSettlementRules.Validate(options, Refund, 2, 80m));
        Assert.NotNull(PaymentSettlementRules.Validate(options, Receipt, 7, 50m));
        Assert.NotNull(PaymentSettlementRules.Validate(options, Refund, 99, 50m));
        Assert.NotNull(PaymentSettlementRules.Validate(options, Correction, 7, 50m));
        order.Payments.Add(Entry(22, -199.49m, Refund, 12, 8));
        form.Settlements = PaymentSettlementRules.Calculate(order, papers);
        Assert.False(form.SelectSettlement(8));
        Assert.True(form.SelectSettlement(null));
        Assert.Equal(7, form.SettlementDocumentN);
        Assert.Equal(320m, form.Settlements[1].Remaining);
        Assert.Equal(0m, form.Settlements[2].Remaining);
    }

    [Fact]
    public void RefundCorrectionAndItsUndoReopenOnlyTheRightCredit()
    {
        var order = Example();
        order.Payments.Add(Entry(22, -320m, Refund, 12, 7));
        order.Payments.Add(Entry(23, 100m, Correction, 22, 7));
        var reopened = PaymentSettlementRules.Calculate(order, [Sale, Credit]);
        Assert.Equal(100m, reopened[1].Available);
        Assert.Equal(768.98m, reopened[0].Paid);
        order.Payments.Add(Entry(24, -100m, Correction, 23, 7));
        Assert.Equal(0m, PaymentSettlementRules.Calculate(order, [Sale, Credit])[1].Available);
    }

    [Fact]
    public void PaymentOfGrossSaleAndRefundOfCreditHaveSeparateBalances()
    {
        var order = Example(600m);
        var options = PaymentSettlementRules.Calculate(order, [Sale, Credit]);
        Assert.Equal(168.98m, options[0].Remaining);
        Assert.Equal(168.98m, options[1].Offset);
        Assert.Equal(151.02m, options[1].Available);
        Assert.Null(PaymentSettlementRules.Validate(options, Receipt, 2, 168.98m));
        Assert.NotNull(PaymentSettlementRules.Validate(options, Receipt, 2, 168.99m));
        Assert.NotNull(PaymentSettlementRules.Validate(options, Refund, 7, 151.03m));
        order.Payments.Add(Entry(25, 168.98m, Receipt, document: 2));
        Assert.Equal(320m, PaymentSettlementRules.Calculate(order, [Sale, Credit])[1].Available);
    }

    [Fact]
    public void AmbiguousOldRefundIsNeverSilentlyAppliedToAReceipt()
    {
        var order = Example();
        order.Payments.Add(Entry(22, -120m, Refund, 12));
        var docs = PaymentSettlementRules.Calculate(order, [Sale, Credit]);
        Assert.All(docs, d => Assert.True(d.NeedsReview));
        Assert.Equal(0m, docs[1].Paid);
        Assert.NotNull(PaymentSettlementRules.Validate(docs, Refund, 7, 1));
    }

    [Fact]
    public void ARefundBeforeTheCreditAdjustsTheAdvanceOnly()
    {
        var order = Example();
        var refund = Entry(22, -120m, Refund, 12);
        refund.RecordedAtUtc = Day.AddDays(-5);
        order.Payments.Add(refund);
        var docs = PaymentSettlementRules.Calculate(order, [Sale, Credit]);
        Assert.False(docs[1].NeedsReview);
        Assert.Equal(648.98m, docs[0].Paid);
        Assert.Equal(0m, docs[1].Paid);
        Assert.Equal(200m, docs[1].Available);
        Assert.Null(PaymentSettlementRules.Validate([], Refund, null, 50m));
        Assert.NotNull(PaymentSettlementRules.Validate([], Receipt, 2, 50m));
    }
}
