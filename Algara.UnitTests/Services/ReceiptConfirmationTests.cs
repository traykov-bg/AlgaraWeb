using System.Text.Json;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Services;

public sealed class ReceiptConfirmationTests
{
    private static readonly DateTime Deadline = new(2027, 1, 21, 14, 30, 0, DateTimeKind.Utc);

    private static Order Pending(string method = "BankSplit", bool deposit = true) => new()
    {
        N = 14, Status = OrderStatus.Pending, ExpiresAtUtc = Deadline,
        DepositRequired = deposit, DepositPercent = 50m, TotalAmount = 849.49m,
        DeliverySnapshot = JsonSerializer.Serialize(new { Payment = method, PaymentPlan = "v1", Method = 0 })
    };

    private static OrderPayment Received(decimal amount) => new()
    {
        N = 12, OrderN = 14, Kind = PaymentEntryKind.Receipt, Amount = amount,
        RecordedAtUtc = Deadline.AddMinutes(-1), PaidOn = DateOnly.FromDateTime(Deadline.AddDays(-2))
    };

    [Theory]
    [InlineData(OrderStatus.Pending, PaymentEntryKind.Receipt, true)]
    [InlineData(OrderStatus.Confirmed, PaymentEntryKind.Receipt, false)]
    [InlineData(OrderStatus.Shipped, PaymentEntryKind.Receipt, false)]
    [InlineData(OrderStatus.Delivered, PaymentEntryKind.Receipt, false)]
    [InlineData(OrderStatus.Cancelled, PaymentEntryKind.Receipt, false)]
    [InlineData(OrderStatus.Pending, PaymentEntryKind.Correction, false)]
    [InlineData(OrderStatus.Pending, PaymentEntryKind.Allocation, false)]
    [InlineData(OrderStatus.Pending, PaymentEntryKind.Refund, false)]
    public void OnlyAnIncomingReceiptOnAPendingOrderCanTriggerConfirmation(
        OrderStatus status, PaymentEntryKind kind, bool expected)
    {
        var order = Pending();
        order.Status = status;
        var payment = Received(1m);
        payment.Kind = kind;
        Assert.Equal(expected, ReceiptConfirmation.IsCandidate(order, payment));
        payment.Amount = 0m;
        Assert.False(ReceiptConfirmation.IsCandidate(order, payment));
        payment.Amount = 1m;
        payment.OrderN++;
        Assert.False(ReceiptConfirmation.IsCandidate(order, payment));
    }

    // Guest orders have no partner lookup. Never open a database connection.
    private static ShopDbContext Context() =>
        new(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);

    [Theory]
    [InlineData("BankSplit", true, 42475)]
    [InlineData("OnReceipt", true, 42475)]
    [InlineData("BankTransfer", true, 84949)]
    [InlineData("BankTransfer", false, 84949)]
    public async Task EarlierPaymentsCountTowardsTheCorrectThreshold(string method, bool deposit, int cents)
    {
        using var db = Context();
        var order = Pending(method, deposit);
        var threshold = cents / 100m;
        var partial = new ReceiptConfirmationAttempt(Received(threshold - 100.01m), 100m);
        Assert.False(await partial.EligibleAsync(db, order, threshold - 0.01m, default));
        Assert.Equal(ReceiptConfirmationState.Shortfall, partial.Result.State);
        Assert.Equal(0.01m, partial.Result.Shortfall);
        Assert.Equal(method == "BankTransfer", partial.Result.FullTransfer);
        var final = new ReceiptConfirmationAttempt(Received(0.01m), threshold - 0.01m);
        Assert.True(await final.EligibleAsync(db, order, threshold, default));
    }

    [Fact]
    public async Task NoAdvanceStillRequiresAnActualReceiptAndUnchangedBalance()
    {
        using var db = Context();
        var order = Pending("OnReceipt", false);
        var payment = Received(0.01m);
        var attempt = new ReceiptConfirmationAttempt(payment, 0m);
        Assert.True(await attempt.EligibleAsync(db, order, 0.01m, default));
        Assert.False(await attempt.EligibleAsync(db, order, 0m, default));
        Assert.False(await attempt.EligibleAsync(db, order, 1m, default));
        payment.N = 0;
        Assert.False(await attempt.EligibleAsync(db, order, 0.01m, default));
    }

    [Fact]
    public async Task ABackdatedPaymentCannotRestoreAReleasedHoldAutomatically()
    {
        using var db = Context();
        var order = Pending();
        var payment = Received(424.75m);
        payment.RecordedAtUtc = Deadline;
        var first = new ReceiptConfirmationAttempt(payment, 0m);
        Assert.False(await first.EligibleAsync(db, order, 424.75m, default));
        Assert.Equal(ReceiptConfirmationState.Expired, first.Result.State);
        order.Payments.Add(Received(0.01m));
        var topUp = new ReceiptConfirmationAttempt(payment, 0.01m);
        Assert.True(await topUp.EligibleAsync(db, order, 424.76m, default));
        order.ExpiresAtUtc = null;
        Assert.True(await new ReceiptConfirmationAttempt(payment, 0m).EligibleAsync(db, order, 424.75m, default));
    }

    [Fact]
    public async Task LateReceiptsDoNotRestoreAReleasedHoldEvenIfTheirSumIsSufficient()
    {
        using var db = Context();
        var order = Pending();
        var initial = Received(100m);
        initial.RecordedAtUtc = Deadline;
        order.Payments.Add(initial);
        var payment = Received(324.75m);
        payment.RecordedAtUtc = Deadline.AddMinutes(2);
        var topUp = new ReceiptConfirmationAttempt(payment, 100m);
        Assert.False(await topUp.EligibleAsync(db, order, 424.75m, default));
        Assert.Equal(ReceiptConfirmationState.Expired, topUp.Result.State);
        initial.RecordedAtUtc = Deadline.AddHours(-2);
        order.Payments.Add(new() { N = 13, Amount = -100m, Kind = PaymentEntryKind.Refund, RecordedAtUtc = Deadline });
        order.Payments.Add(new() { N = 14, Amount = 100m, RecordedAtUtc = Deadline.AddMinutes(1) });
        Assert.True(ReceiptConfirmation.WasExpired(order, 100m, payment.RecordedAtUtc));
    }

    [Fact]
    public async Task MissingPaymentPlanDoesNotAuthorizeAutomaticConfirmation()
    {
        using var db = Context();
        var order = Pending();
        order.DeliverySnapshot = null;
        var attempt = new ReceiptConfirmationAttempt(Received(849.49m), 0m);
        Assert.False(await attempt.EligibleAsync(db, order, 849.49m, default));
        Assert.Equal(ReceiptConfirmationState.UnknownTerms, attempt.Result.State);
    }
}
