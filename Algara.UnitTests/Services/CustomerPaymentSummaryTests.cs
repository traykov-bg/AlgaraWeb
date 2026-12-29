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
