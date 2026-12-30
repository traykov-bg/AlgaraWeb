using Algara.Web.Services.Checkout;
using Algara.Web.Services.Payments;
using Algara.Web.Services.Shipping;

namespace Algara.UnitTests.Services;

public class CheckoutCashLimitTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PosIsAvailableOnlyInStoreAndARequiredAdvanceStaysByBank(bool bank, bool deposit)
    {
        var policy = new CheckoutPaymentPolicy(deposit, 50m, false, bank, true, "v1", null)
            { Pickup = true, PickupPosEnabled = true };
        Assert.NotNull(policy.ForTotal(5112.99m).CashError(CheckoutPayment.StorePos));
        var restricted = policy.ForTotal(5113m);
        Assert.True(restricted.StorePosAvailable);
        Assert.True(restricted.Available);
        Assert.Null(restricted.CashError(CheckoutPayment.StorePos));
        Assert.NotNull(restricted.CashError(CheckoutPayment.Receipt));
        Assert.Equal(CheckoutPayment.StorePos, restricted.Normalize(CheckoutPayment.StorePos, 5113m));
        Assert.Equal(deposit ? 2556.50m : 0m, restricted.Deposit(5113m));
        Assert.NotNull((restricted with { Pickup = false }).CashError(CheckoutPayment.StorePos));
        Assert.NotNull((restricted with { PickupPosEnabled = false }).CashError(CheckoutPayment.StorePos));
        if (bank) Assert.Null(restricted.CashError(CheckoutPayment.Transfer));
    }

    [Fact]
    public void RevisionsKeepTheTerminalAtPickupAndCheckEachNewDestination()
    {
        static string? Revise(string choice, DeliveryMethod method, decimal total) =>
            CheckoutPayment.RevisedChoice(choice, method, total, true);
        var left = Revise(CheckoutPayment.Receipt, DeliveryMethod.Pickup, 5113m);
        var right = Revise(CheckoutPayment.StorePos, DeliveryMethod.EcontOffice, 100m);
        Assert.Equal(CheckoutPayment.StorePos, left);
        Assert.Equal(CheckoutPayment.Receipt, right);
        Assert.Null(OrderSplitService.SplitCashError(left, 5113m, right, 100m));
        Assert.NotNull(OrderSplitService.SplitCashError(left, 5113m, right, 5113m));
        Assert.Equal(CheckoutPayment.StorePos, Revise(CheckoutPayment.StorePos, DeliveryMethod.Pickup, 100m));
        Assert.Equal(CheckoutPayment.Receipt, Revise(CheckoutPayment.Receipt, DeliveryMethod.Pickup, 5112.99m));
        Assert.Equal(CheckoutPayment.Transfer, Revise(CheckoutPayment.Transfer, DeliveryMethod.Pickup, 5200m));
    }

    [Theory]
    [InlineData(511292, false)]
    [InlineData(511299, false)]
    [InlineData(511300, true)]
    [InlineData(511301, true)]
    public void TheThresholdIsInclusiveAndAppliesBeforeRoundingAnyDeposit(int cents, bool expected)
    {
        var amount = cents / 100m;
        Assert.Equal(expected, CashPaymentLimit.Applies(1, amount));
        Assert.Equal(expected, CashPaymentLimit.Applies(4, amount));
        Assert.False(CashPaymentLimit.Applies(2, amount));
        Assert.False(CashPaymentLimit.Applies(3, amount));
        var policy = new CheckoutPaymentPolicy(true, 50m, false, true, true, "", null).ForTotal(amount);
        Assert.Equal(expected, policy.CashRestricted);
        Assert.Equal(!expected, policy.ReceiptAvailable);
        Assert.Equal(expected ? "CashPaymentLimit" : null, policy.CashError(CheckoutPayment.Receipt));
        Assert.Null(policy.CashError(CheckoutPayment.Split));
        Assert.Null(policy.CashError(CheckoutPayment.Transfer));
        Assert.False(CashPaymentLimit.Reached(policy.Deposit(amount)));
        Assert.True(policy.Courier(CheckoutPayment.Split).Prepaid);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FeeCanReachThresholdAndBankCannotBeAssumedWhenUnavailable(bool bank)
    {
        var policy = new CheckoutPaymentPolicy(false, 50m, false, bank, true, "", null).ForTotal(5050m);
        Assert.Null(policy.CashError(CheckoutPayment.Receipt));
        var final = policy.ForTotal(5150m);
        Assert.Equal(bank, final.Available);
        Assert.Equal(bank ? "CashPaymentLimit" : "CashPaymentLimitNoBank", final.CashError(CheckoutPayment.Receipt));
        Assert.Equal(bank ? null : "CashPaymentLimitNoBank", final.CashError(CheckoutPayment.Transfer));
        Assert.Equal(final, final.ForTotal(5150m));
    }
}
