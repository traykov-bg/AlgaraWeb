using Algara.Data.Models;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using static Algara.Web.Services.Payments.CashReceiptRules;

namespace Algara.UnitTests.Services;

public sealed class CashReceiptRulesTests
{
    private static readonly DateOnly PaidOn = new(2026, 12, 31);
    private const decimal Limit = CashPaymentLimit.Threshold;

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void FullSaleIncludingServicesGovernsEvenASmallDeposit(int method)
    {
        Assert.Null(Error(method, Limit - .01m, Limit - .01m));
        Assert.Equal(CashPaymentLimit.Message, Error(method, .01m, Limit));
        Assert.NotNull(Error(method, Limit, 20m));
        Assert.NotNull(Error(method, 50m, 5100m + 100m));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    public async Task OtherPaymentMethodsNeedNoCashCheckOrExtraData(int method)
    {
        Assert.Null(Error(method, 10000m, 10000m));
        Assert.Null(await OrderErrorAsync(null!, method, 10000m, [15], default));
    }

    [Fact]
    public void ADepositOrAnEarlierTransferDoesNotReduceTheStandaloneInvoiceBasis()
    {
        var row = new StandalonePaymentRow(4, 1, "0000000004", PaidOn, null, Limit - 1m, 2, "Банка", "{}")
        {
            DebitedAmount = 1m, History = [new StandalonePayment { Amount = Limit - .01m, MethodN = 2 }]
        };
        var input = new StandalonePaymentInput(.01m, 1, PaidOn, "Каса", null);
        Assert.Equal(.01m, row.Due);
        Assert.Equal(CashPaymentLimit.Message, input.Error(row, PaidOn));
        Assert.NotNull((input with { MethodN = 4 }).Error(row, PaidOn));
        Assert.Null((input with { MethodN = 3 }).Error(row, PaidOn));
        Assert.NotNull((input with { PaidOn = PaidOn.AddDays(1) }).Error(row, PaidOn.AddDays(1)));
    }

    private static Order Example(string payment, bool staff = false) => new()
    {
        CreatedByStaffId = staff ? "staff" : null,
        DeliverySnapshot = System.Text.Json.JsonSerializer.Serialize(new { Method = 0, Payment = payment, PaymentPlan = staff ? null : "v1" })
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OrdersBelowTheLimitAreCheckedIndividuallyAfterSplitting(bool staff)
    {
        var choice = CheckoutPayment.Choice(Example(CheckoutPayment.Receipt, staff), includeStaff: true);
        Assert.Equal(CheckoutPayment.Receipt, choice);
        Assert.Null(OrderSplitService.SplitCashError(choice, 3000m, choice, 2500m));
        Assert.Null(OrderSplitService.SplitCashError(choice, Limit - .01m, choice, Limit - .01m));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AChargeReachingTheLimitOnEitherPartIdentifiesTheAffectedOrder(bool staff)
    {
        var choice = CheckoutPayment.Choice(Example(CheckoutPayment.Receipt, staff), includeStaff: true);
        Assert.Equal(CheckoutPayment.Receipt, choice);
        var total = 5100m + 13m;
        Assert.Contains("оставащата поръчка", OrderSplitService.SplitCashError(choice, total, choice, 20m));
        Assert.Contains("отделената поръчка", OrderSplitService.SplitCashError(choice, 20m, choice, total));
    }

    [Theory]
    [InlineData(CheckoutPayment.Transfer)]
    [InlineData(CheckoutPayment.Split)]
    public void AnAgreedBankPaymentDoesNotBlockSplitting(string payment)
    {
        Assert.Null(OrderSplitService.SplitCashError(payment, Limit, payment, Limit + 1m));
    }
}
