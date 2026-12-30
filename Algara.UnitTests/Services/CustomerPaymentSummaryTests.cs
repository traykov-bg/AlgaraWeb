using System.Text.Json;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Shipping;
using Algara.Web.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Services;

public sealed class CustomerPaymentSummaryTests
{
    private static Order Example(DeliveryMethod method, string choice, bool ready = false) => new()
    {
        N = 1048,
        Status = OrderStatus.Pending,
        TotalAmount = 360m,
        DepositRequired = true,
        DepositPercent = 50m,
        DeliverySnapshot = JsonSerializer.Serialize(new { Method = method, PaymentPlan = "v1", Payment = choice, BalanceRequested = ready })
    };

    private static CustomerPaymentSummary Summary(Order order, decimal paid, Partner? account = null) =>
        new(order, Assert.IsType<OrderPaymentPlan>(OrderPaymentPlan.Calculate(order, paid, false, account)));

    [Fact]
    public void LegacyPaymentSectionHasNoEmptyHeadingOrAssumedPaymentMethod()
    {
        var order = new Order { Status = OrderStatus.Pending };
        Assert.True(CustomerPaymentSummary.ShowLegacyTerms(order, false));
        order.Status = OrderStatus.Delivered;
        Assert.False(CustomerPaymentSummary.ShowLegacyTerms(order, true));
        order.DepositRequired = true;
        Assert.False(CustomerPaymentSummary.ShowLegacyTerms(order, true));
        order.DepositPercent = 30;
        Assert.True(CustomerPaymentSummary.ShowLegacyTerms(order, true));
        order.DepositRequired = false;
        order.DeferredPaymentDays = 10;
        Assert.True(CustomerPaymentSummary.ShowLegacyTerms(order, false));
        order.Status = OrderStatus.Cancelled;
        Assert.False(CustomerPaymentSummary.ShowLegacyTerms(order, true));
    }

    [Theory]
    [InlineData(DeliveryMethod.Pickup, "CashDesk")]
    [InlineData(DeliveryMethod.OwnTransport, "CashTeam")]
    [InlineData(DeliveryMethod.EcontOffice, "PayCourier")]
    [InlineData(DeliveryMethod.EcontAddress, "PayCourier")]
    [InlineData(DeliveryMethod.SpeedyOffice, "PayCourier")]
    [InlineData(DeliveryMethod.SpeedyAddress, "PayCourier")]
    public void ShowsOnlyTheBalanceToBeCollectedAfterTheDeposit(DeliveryMethod method, string key)
    {
        var order = Example(method, "OnReceipt");
        var summary = Summary(order, 49.99m);
        Assert.True(summary.Pending);
        Assert.True(summary.ShowTransfer);
        Assert.False(summary.HasBankDetails);
        Assert.Equal("PayDeposit", summary.TransferKey);
        Assert.True(summary.ShowCollection);
        Assert.Equal(key, summary.CollectionKey);
        Assert.Equal(180m, summary.LaterAmount);

        order.Status = OrderStatus.Confirmed;
        summary = Summary(order, 200m);
        Assert.False(summary.ShowTransfer);
        Assert.True(summary.ShowCollection);
        Assert.Equal(160m, summary.LaterAmount);
    }

    [Theory]
    [InlineData(DeliveryMethod.EcontOffice)]
    [InlineData(DeliveryMethod.SpeedyAddress)]
    public void CourierChargeAndCollectionAddUpToTheOutstandingAmount(DeliveryMethod method)
    {
        var order = Example(method, "OnReceipt");
        order.DepositRequired = false;
        order.DeliveryAmount = 8.79m;
        order.DeliverySnapshot = JsonSerializer.Serialize(new
        {
            Method = method, PaymentPlan = "v1", Payment = "OnReceipt", RecipientPaysShipping = true
        });
        var summary = Summary(order, 25m);
        Assert.True(summary.ShowCollection);
        Assert.Equal(8.79m, summary.SeparateCourierFee);
        Assert.False(summary.CourierFeeIncluded);
        Assert.False(summary.VerifyCourierBalance);
        var cod = summary.Plan.CourierCollection(order.DeliveryAmount);
        Assert.Equal(326.21m, cod);
        Assert.Equal(summary.LaterAmount, cod + summary.SeparateCourierFee);

        // A later payment can leave less outstanding than the original carrier charge.
        Assert.True(Summary(order, 355m).VerifyCourierBalance);
        Assert.False(Summary(order, 360m).VerifyCourierBalance);
    }

    [Fact]
    public void AgreedDeliveryChargeIsNotRequestedAgainWhenTheShopPaysTheCourier()
    {
        var order = Example(DeliveryMethod.EcontAddress, "OnReceipt");
        order.DeliveryAmount = 10m;
        order.DeliverySnapshot = """{"Payment":"OnReceipt","PaymentPlan":"v1","Method":3,"RecipientPaysShipping":false}""";
        var summary = Summary(order, 0m);
        Assert.True(summary.CourierFeeIncluded);
        Assert.Null(summary.SeparateCourierFee);
        Assert.Equal(summary.LaterAmount, summary.Plan.CourierCollection(order.DeliveryAmount));
        Assert.Equal(180m, summary.LaterAmount);
        order.DeliveryAmount = 0m;
        Assert.False(Summary(order, 0m).CourierFeeIncluded);
    }

    [Theory]
    [InlineData(DeliveryMethod.EcontOffice, "BankTransfer", OrderStatus.Pending, 0)]
    [InlineData(DeliveryMethod.SpeedyOffice, "BankSplit", OrderStatus.Confirmed, 0)]
    [InlineData(DeliveryMethod.SpeedyAddress, "OnReceipt", OrderStatus.Confirmed, 30)]
    [InlineData(DeliveryMethod.EcontAddress, "OnReceipt", OrderStatus.Delivered, 0)]
    [InlineData(DeliveryMethod.OwnTransport, "OnReceipt", OrderStatus.Pending, 0)]
    public void NonCourierCollectionsDoNotDisplayACourierBreakdown(
        DeliveryMethod method, string payment, OrderStatus status, int deferredDays)
    {
        var order = Example(method, payment);
        order.Status = status;
        order.DeferredPaymentDays = deferredDays;
        order.DeliveryAmount = 10m;
        var summary = Summary(order, 180m);
        Assert.False(summary.CourierFeeIncluded);
        Assert.Null(summary.SeparateCourierFee);
        Assert.False(summary.VerifyCourierBalance);
    }

    [Fact]
    public void ApprovedOfferShowsTheAgreedOrderDepositAndTransferInstructions()
    {
        var order = Example(DeliveryMethod.Pickup, "OnReceipt");
        order.InquiryN = 51;
        order.InquiryOfferN = 75;
        order.DeliverySnapshot = """{"Payment":"OnReceipt","Method":0}""";
        var account = new Partner
        {
            TransferRecipient = "Sample", TransferIban = "BG76DEMO00000000000000",
            TransferBank = "Example Bank", TransferBic = "DEMOBG22"
        };
        var summary = Summary(order, 0m, account);
        Assert.True(summary.ShowTransfer);
        Assert.True(summary.HasBankDetails);
        Assert.Equal(account.TransferBank, summary.Plan.Bank);
        Assert.Equal(account.TransferBic, summary.Plan.Bic);
        Assert.Equal("CashDesk", summary.CollectionKey);
        Assert.Equal("PayDeposit", summary.TransferKey);
        Assert.Equal(50m, summary.DepositPercent);
        Assert.Equal(180m, summary.LaterAmount);
        var covered = Summary(order, 180m, account);
        Assert.False(covered.ShowTransfer);
        Assert.False(covered.HasBankDetails);
        Assert.Null(covered.Plan.Bank);
        Assert.Null(covered.Plan.Bic);
    }

    [Fact]
    public void FullTransferIsNotCombinedWithASecondDepositOrCashCollection()
    {
        var order = Example(DeliveryMethod.Pickup, "BankTransfer");
        var summary = Summary(order, 0m);
        Assert.True(summary.ShowTransfer);
        Assert.Equal("PayFull", summary.TransferKey);
        Assert.False(summary.ShowCollection);
        Assert.False(summary.HasBankDetails);
        summary = Summary(order, 45m);
        Assert.Equal("PayBalance", summary.TransferKey);
        Assert.False(summary.ShowCollection);
        summary = Summary(order, 360m);
        Assert.False(summary.ShowTransfer);
        Assert.False(summary.ShowCollection);
    }

    [Fact]
    public void SecondTransferAppearsOnlyWhenTheTeamRequestsIt()
    {
        var order = Example(DeliveryMethod.SpeedyOffice, "BankSplit");
        order.Status = OrderStatus.Confirmed;
        var waiting = Summary(order, 180m);
        Assert.False(waiting.ShowTransfer);
        Assert.True(waiting.ShowCollection);
        Assert.Equal("PayBalance", waiting.CollectionKey);
        Assert.Equal(180m, waiting.LaterAmount);

        order.DeliverySnapshot = Example(DeliveryMethod.SpeedyOffice, "BankSplit", ready: true).DeliverySnapshot;
        var ready = Summary(order, 180m);
        Assert.True(ready.ShowTransfer);
        Assert.Equal("PayBalance", ready.TransferKey);
        Assert.False(ready.ShowCollection);
    }

    [Fact]
    public void DeferredOrDeliveredOrderDoesNotPromptForCashAtHandover()
    {
        var order = Example(DeliveryMethod.OwnTransport, "OnReceipt");
        order.Status = OrderStatus.Confirmed;
        order.DeferredPaymentDays = 30;
        var deferred = Summary(order, 180m);
        Assert.False(deferred.ShowCollection);
        Assert.Equal(30, deferred.DeferredDays);
        order.Status = OrderStatus.Delivered;
        order.DeferredPaymentDays = 0;
        order.PaymentDueOn = new DateOnly(2026, 12, 31);
        var delivered = Summary(order, 180m);
        Assert.False(delivered.ShowCollection);
        Assert.False(delivered.ShowTransfer);
        Assert.Equal(order.PaymentDueOn, delivered.DueOn);
    }

    [Fact]
    public async Task CancelledOrderDoesNotReadOrDisplayTransferDetails()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var order = Example(DeliveryMethod.Pickup, "BankTransfer");
        order.Status = OrderStatus.Cancelled;
        Assert.Null(await CustomerPaymentSummary.LoadAsync(db, order, CancellationToken.None));
    }
}
