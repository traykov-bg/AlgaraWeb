using System.ComponentModel.DataAnnotations;
using Algara.Data.Models;
using Algara.Web.Services.Checkout;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Services;

public sealed class OrderAutomationTests
{
    [Fact]
    public void FullTransferIsNotExemptEvenWhenTheDepositIsWaived()
    {
        var order = new Order
        {
            TotalAmount = 849.49m, DepositRequired = true, DepositPercent = 50m,
            DebitedAmount = 10, CreditedAmount = 2,
            DeliverySnapshot = """{"Method":0,"Payment":"BankTransfer","PaymentPlan":"v1"}"""
        };
        Assert.Equal(new OrderPaymentAssessment(true, 857.49m, 432.74m, true, false),
            OrderAutomation.Assess(order, 424.75m, true));
        Assert.True(OrderAutomation.Assess(order, 857.49m, false).Sufficient);
    }

    [Fact]
    public void RecogniseStaffTermsWithoutGuessingForLegacyOrTestOrders()
    {
        var order = new Order
        {
            TotalAmount = 849.49m, DepositRequired = true, DepositPercent = 50m,
            DeliverySnapshot = """{"Method":0,"Payment":"OnReceipt"}"""
        };
        Assert.False(OrderAutomation.Assess(order, 849.49m, false).KnownTerms);
        order.CreatedByStaffId = "staff";
        Assert.True(OrderAutomation.Assess(order, 424.75m, false).Sufficient);
        Assert.True(OrderAutomation.Assess(order, .01m, true).Sufficient);
        order.DepositPercent = null;
        Assert.False(OrderAutomation.Assess(order, 849.49m, false).Sufficient);
        order.DepositPercent = 50;
        order.DeliverySnapshot = """{"Method":3,"Payment":"OnReceipt","IsTest":true}""";
        Assert.False(OrderAutomation.Assess(order, 849.49m, false).Sufficient);
    }

    [Fact]
    public void DefaultsAndChangesDoNotRewriteAnExistingOrder()
    {
        var settings = new OrderAutomationSettings();
        var now = new DateTime(2026, 12, 31, 15, 23, 0, DateTimeKind.Utc);
        var existing = new Order { ExpiresAtUtc = settings.Deadline(now) };
        Assert.True(settings.AutoConfirm && settings.NotifyOverdue);
        Assert.Equal(24, settings.ReminderHours);
        settings.ExpiryDays = 5;
        Assert.Equal(now.AddDays(5), settings.Deadline(now));
        settings.AutoCancel = false;
        Assert.Null(settings.Deadline(now));
        Assert.Equal(now.AddDays(7), existing.ExpiresAtUtc);
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(1, 0, true)]
    [InlineData(1, 23, true)]
    [InlineData(1, 24, false)]
    [InlineData(7, -1, false)]
    [InlineData(7, 24, true)]
    [InlineData(365, 8759, true)]
    [InlineData(366, 24, false)]
    public void ValidateDeadlineAndReminderWindow(int days, int hours, bool valid)
    {
        var form = OrderAutomationForm.From(new() { ExpiryDays = days, ReminderHours = hours });
        Assert.Equal(valid, Validator.TryValidateObject(form, new(form), null, true));
    }
}
