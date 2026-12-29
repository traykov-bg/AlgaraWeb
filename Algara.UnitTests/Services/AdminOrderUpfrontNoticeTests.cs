using Algara.Data.Models;
using Algara.Web.Services.Checkout;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Services;

public sealed class AdminOrderUpfrontNoticeTests
{
    private static readonly DateTime Now = new(2027, 1, 15, 11, 0, 0, DateTimeKind.Utc);

    private static Order Pending() => new()
    {
        Status = OrderStatus.Pending, ExpiresAtUtc = Now,
        DepositPercent = 50m, DepositRequired = true, TotalAmount = 100.01m,
        DeliverySnapshot = """{"Payment":"BankSplit","PaymentPlan":"v1","Method":0}"""
    };

    private static AdminOrderUpfrontNotice? Notice(Order order, decimal paid) =>
        AdminOrderUpfrontNotice.Create(order, paid, OrderAutomation.Assess(order, paid, false), Now);

    [Fact]
    public void PartialDepositBecomesOverdueAtTheDeadlineOnlyWithActualMoney()
    {
        var order = Pending();
        var late = Notice(order, 50m)!;
        Assert.Equal("Просрочено капаро", late.Title);
        Assert.True(late.Warning);
        Assert.Equal(.01m, late.Shortfall);
        Assert.Equal(Now, late.DeadlineUtc);
        Assert.False(Notice(order, 0m)!.Warning);
        order.ExpiresAtUtc = Now.AddTicks(1);
        Assert.False(Notice(order, 50m)!.Warning);
        order.ExpiresAtUtc = null;
        Assert.False(Notice(order, 50m)!.Warning);
    }

    [Fact]
    public void AdvanceUsesTheChosenPaymentTermsRatherThanTheOrderBalance()
    {
        var order = Pending();
        var covered = Notice(order, 50.01m)!;
        Assert.Equal("Платена сума — необходимо потвърждение", covered.Title);
        Assert.Null(covered.Shortfall);
        Assert.Null(covered.DeadlineUtc);
        order.DeliverySnapshot = """{"Payment":"BankTransfer","PaymentPlan":"v1","Method":0}""";
        var transfer = Notice(order, 50.01m)!;
        Assert.Equal("Просрочен банков превод", transfer.Title);
        Assert.Equal(50m, transfer.Shortfall);
        Assert.Equal(covered.Title, Notice(order, 100.01m)!.Title);
    }

    [Fact]
    public void UnknownTermsAndMissingPermissionDoNotInventAmounts()
    {
        var order = Pending();
        order.DeliverySnapshot = """{"Payment":"OnReceipt","Method":0}""";
        var unknown = Notice(order, 20m)!;
        Assert.Contains("проверете условията", unknown.Title);
        Assert.Null(unknown.Shortfall);
        Assert.Null(Notice(order, 0m));
        Assert.Null(AdminOrderUpfrontNotice.Create(order, null, OrderAutomation.Assess(order, 20m, false), Now));
        Assert.Null(AdminOrderUpfrontNotice.Create(order, 20m, null, Now));
    }

    [Fact]
    public void CorrectedPaymentDoesNotReverseAConfirmedOrder()
    {
        var order = Pending();
        order.Status = OrderStatus.Confirmed;
        Assert.Null(Notice(order, 50.01m));
        var correction = Notice(order, 20m)!;
        Assert.Equal("Плащане под минимума", correction.Title);
        Assert.Equal(30.01m, correction.Shortfall);
        Assert.Null(correction.DeadlineUtc);
        Assert.Equal(OrderStatus.Confirmed, order.Status);
        foreach (var status in new[] { OrderStatus.Shipped, OrderStatus.Delivered, OrderStatus.Cancelled })
        {
            order.Status = status;
            Assert.Null(Notice(order, 20m));
        }
    }

    [Theory]
    [InlineData(true, false, 1, true)]
    [InlineData(true, false, null, false)]
    [InlineData(true, false, 0, false)]
    [InlineData(true, true, 1, false)]
    [InlineData(false, false, 1, false)]
    public void SeparateAlertDependsOnSettingAndVisibleQueue(bool notify, bool selected, int? count, bool visible)
    {
        var model = new AdminOrderListViewModel { OverdueCount = count, Overdue = selected, NotifyOverdue = notify };
        Assert.Equal(visible, model.ShowOverdueAlert);
        Assert.Equal(count, model.OverdueCount);
    }
}
