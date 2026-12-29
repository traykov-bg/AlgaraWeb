using Algara.Data.Models;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Email;
using Algara.Web.Services.Shipping;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.DataProtection;

namespace Algara.UnitTests.Services;

public class OrderExpiryTests
{
    private static readonly DateTime Now = new(2027, 6, 9, 10, 0, 0, DateTimeKind.Utc);

    private static Order Pending(int n, DateTime? deadline) => new()
    {
        N = n, ContactEmail = "buyer@example.test", ExpiresAtUtc = deadline,
        Status = OrderStatus.Pending, CreatedAt = Now.AddDays(-2)
    };

    [Fact]
    public void ReminderWindowExcludesExpiredUndatedAlreadyNotifiedAndConfirmedOrders()
    {
        var orders = new[]
        {
            Pending(1, Now.AddHours(24)), Pending(2, Now.AddHours(24).AddTicks(1)),
            Pending(3, Now), Pending(4, null), Pending(5, Now.AddHours(2)), Pending(6, Now.AddHours(1)),
            Pending(7, Now.AddHours(1)), Pending(8, Now.AddMinutes(1)), Pending(9, Now.AddMinutes(1))
        };
        orders[4].Status = OrderStatus.Confirmed;
        orders[6].Status = OrderStatus.Cancelled;
        orders[8].ContactEmail = null;
        OrderEvent[] history =
        [
            new() { OrderN = 6, Action = OrderExpiryService.Reminder },
            new() { OrderN = 1, Action = "Submitted" }
        ];
        var due = OrderExpiryService.ReminderCandidates(orders.AsQueryable(), history.AsQueryable(), Now, 24);
        Assert.Equal(new[] { 8, 1 }, due.Select(o => o.N).ToArray());
        Assert.Empty(OrderExpiryService.ReminderCandidates(orders.AsQueryable(), history.AsQueryable(), Now, 0));
    }

    [Fact]
    public void AnyPositiveNetReceiptProtectsOrderAndFullRefundReopensEligibility()
    {
        var order = Pending(1, Now.AddHours(1));
        var unpaid = OrderExpiryService.AwaitingExpiry(new[] { order }.AsQueryable(), Now);
        Assert.Single(unpaid);
        order.Payments.Add(new OrderPayment { Amount = 25m });
        order.Payments.Add(new OrderPayment { Amount = -24.99m });
        Assert.Empty(unpaid);
        order.Payments.Add(new OrderPayment { Amount = -0.01m });
        Assert.Single(unpaid);
        order.Status = OrderStatus.Confirmed;
        Assert.Empty(unpaid);
    }

    [Theory]
    [InlineData(0, null, 1, "ExpiryUnknown")]
    [InlineData(0, 0, 1, "ExpiryNoAdvance")]
    [InlineData(0, 25, 1, "ExpiryAdvance")]
    [InlineData(0, 25, 0, "ExpiryElapsed")]
    [InlineData(0, null, -1, "ExpiryElapsed")]
    [InlineData(1, null, -1, "ExpiryPaid")]
    [InlineData(1, 0, -1, "ExpiryPaid")]
    [InlineData(1, 24, -1, "ExpiryPartial")]
    public void CustomerNoticeDistinguishesPartialPaidLegacyAndElapsedCases(
        int paid, int? upfront, int deltaHours, string expected)
    {
        var expiry = new CustomerExpiryNotice(Now.AddHours(deltaHours), paid, upfront);
        Assert.Equal(expected, expiry.MessageKey(Now));
        Assert.Equal(expected == "ExpiryElapsed", expiry.Elapsed(Now));
    }

    [Fact]
    public void NewOrderEmailUsesRealSofiaDeadlineAndDoesNotDemandAnUnnecessaryTransfer()
    {
        var order = Pending(7, Now);
        var plan = new OrderPaymentPlan(DeliveryMethod.Pickup, "OnReceipt", 0m, 20m, 20m, 0m,
            0m, 0m, false, null, null, "Поръчка 7", false);
        var initial = OrderStatusEmail.PendingNotice(order, plan);
        Assert.Contains("09.06.2027 13:00", initial);
        Assert.Contains("Не се изисква авансово плащане", initial);
        Assert.Contains("No advance payment is required", initial);
        Assert.Contains("contact us before paying again", OrderStatusEmail.PendingNotice(order, plan with { UpfrontDue = 10m }));
        Assert.DoesNotContain("No advance", OrderStatusEmail.PendingNotice(order, null));
        Assert.Empty(OrderStatusEmail.PendingNotice(order, plan with { Paid = 0.01m }));
        order.ExpiresAtUtc = null;
        Assert.Empty(OrderStatusEmail.PendingNotice(order, plan));
    }

    [Fact]
    public void ReminderIsPrivateExpiresAtTheDeadlineAndRequiresAnEmail()
    {
        var now = DateTime.UtcNow;
        var factory = new EmailOutboxFactory(new EphemeralDataProtectionProvider());
        var order = Pending(23, now.AddHours(2));
        var terms = new OrderPaymentAssessment(true, 0m, 0m, false, false);
        var reminder = OrderStatusEmail.ExpiryReminder(factory, order, terms, now)!;
        Assert.Equal(order.ExpiresAtUtc, reminder.ExpiresAtUtc);
        Assert.Contains("Напомняне", reminder.Subject);
        Assert.True(factory.TryReadPayload(reminder, out var payload));
        Assert.Equal(order.N, payload.ExpiryReminderOrderN);
        Assert.Null(payload.ActionUrl);
        Assert.Contains("No advance payment is required", payload.Text);
        Assert.Null(OrderStatusEmail.ExpiryReminder(factory, order, terms, order.ExpiresAtUtc!.Value));
        order.ContactEmail = null;
        Assert.Null(OrderStatusEmail.ExpiryReminder(factory, order, terms, now));
    }
}
