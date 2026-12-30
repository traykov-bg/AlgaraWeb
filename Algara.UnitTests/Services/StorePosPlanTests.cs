using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.Controllers;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Shipping;
using Algara.Web.ViewModels;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Services;

public sealed class StorePosPlanTests
{
    private static Order Pickup(bool deposit = false, decimal total = 5113m) => new()
    {
        N = 15, Status = OrderStatus.Pending, TotalAmount = total, DepositRequired = deposit, DepositPercent = 50m,
        DeliverySnapshot = JsonSerializer.Serialize(new { Method = DeliveryMethod.Pickup, Payment = "StorePos", PaymentPlan = "v1" })
    };

    private static OrderPaymentPlan Plan(Order order, decimal paid = 0m) =>
        Assert.IsType<OrderPaymentPlan>(OrderPaymentPlan.Calculate(order, paid, false, null));

    private static PaymentForm Form(Order order, decimal paid = 0m) => new()
    {
        Order = order, Paid = paid, Kind = PaymentEntryKind.Receipt,
        Methods = [new() { N = 1 }, new() { N = 2 }, new() { N = 3 }, new() { N = 4 }]
    };

    [Fact]
    public void StorePosIsAnInStoreInstructionAndDoesNotRecordOrConfirmAnything()
    {
        var order = Pickup();
        var plan = Plan(order);
        Assert.True(plan.IsPickupPos);
        Assert.False(plan.IsBank);
        Assert.Equal(0m, plan.BankDue);
        var summary = new CustomerPaymentSummary(order, plan);
        Assert.False(summary.ShowTransfer);
        Assert.True(summary.ShowCollection);
        Assert.Equal("StorePos", summary.CollectionKey);
        Assert.Equal(5113m, summary.LaterAmount);
        Assert.Contains("с карта на ПОС терминал в магазина", plan.EmailText());
        Assert.Contains("in-store POS terminal", plan.EmailText());

        var form = Form(order);
        AdminPaymentsController.SuggestReceipt(form, plan);
        Assert.Equal(3, form.MethodN);
        Assert.Equal("ПОС терминал в магазина", form.Location);
        Assert.Equal("5113.00", form.Amount);
        Assert.Empty(order.Payments);
        Assert.Equal(OrderStatus.Pending, order.Status);
    }

    [Fact]
    public void DepositIsSuggestedByBankThenOnlyTheBalanceIsCollectedByPos()
    {
        var order = Pickup(deposit: true);
        var plan = Plan(order, 100m);
        var summary = new CustomerPaymentSummary(order, plan);
        Assert.Equal("PayDeposit", summary.TransferKey);
        Assert.True(summary.ShowTransfer);
        Assert.Equal(2456.50m, plan.BankDue);
        Assert.Equal("StorePos", summary.CollectionKey);
        Assert.Equal(2556.50m, summary.LaterAmount);
        Assert.Contains("Капаро / Deposit 2456.50 EUR", plan.EmailText());
        Assert.Contains("2556.50 EUR · с карта на ПОС терминал", plan.EmailText());
        var form = Form(order, 100m);
        AdminPaymentsController.SuggestReceipt(form, plan);
        Assert.Equal(2, form.MethodN);
        Assert.Equal("2456.50", form.Amount);

        order.Status = OrderStatus.Confirmed;
        form = Form(order, 2556.50m);
        AdminPaymentsController.SuggestReceipt(form, Plan(order, form.Paid));
        Assert.Equal(3, form.MethodN);
        Assert.Equal("2556.50", form.Amount);

        var paid = Plan(order, order.TotalAmount);
        Assert.False(new CustomerPaymentSummary(order, paid).ShowCollection);
        Assert.DoesNotContain("ПОС", paid.EmailText());
        form = Form(order, order.TotalAmount);
        AdminPaymentsController.SuggestReceipt(form, paid);
        Assert.Null(form.MethodN);
    }

    [Fact]
    public void SmallerSplitOrderKeepsTheAgreedPickupPosMethod()
    {
        var order = Pickup(total: 450m);
        order.Status = OrderStatus.Confirmed;
        order.SplitFromN = 9;
        var plan = Plan(order, 150m);
        var form = Form(order, 150m);
        AdminPaymentsController.SuggestReceipt(form, plan);
        Assert.True(plan.IsPickupPos);
        Assert.Equal(3, form.MethodN);
        Assert.Equal("300.00", form.Amount);
    }

    [Fact]
    public void InactivePosDoesNotDefaultToCashOrAnotherMethod()
    {
        var order = Pickup();
        var form = Form(order);
        form.Methods.Single(m => m.N == 3).IsActive = false;
        AdminPaymentsController.SuggestReceipt(form, Plan(order));
        Assert.Null(form.MethodN);
        Assert.Empty(form.Amount);
        Assert.Empty(form.Location);
    }

    [Theory]
    [InlineData(PaymentEntryKind.Refund)]
    [InlineData(PaymentEntryKind.Correction)]
    [InlineData(PaymentEntryKind.Receipt)]
    public void DoesNotChangeReversalsOrAnExistingSelection(PaymentEntryKind kind)
    {
        var order = Pickup();
        var form = Form(order);
        form.Kind = kind;
        int? existing = kind == PaymentEntryKind.Receipt ? 2 : null;
        form.MethodN = existing;
        AdminPaymentsController.SuggestReceipt(form, Plan(order));
        Assert.Equal(existing, form.MethodN);
        Assert.Empty(form.Amount);
    }

    [Theory]
    [InlineData(DeliveryMethod.Pickup, "OnReceipt", 1)]
    [InlineData(DeliveryMethod.OwnTransport, "OnReceipt", 1)]
    [InlineData(DeliveryMethod.EcontOffice, "OnReceipt", 4)]
    [InlineData(DeliveryMethod.Pickup, "BankTransfer", 2)]
    public void OtherMethodsKeepTheirDefaults(DeliveryMethod method, string choice, int expected)
    {
        var order = Pickup(total: 300m);
        order.DeliverySnapshot = JsonSerializer.Serialize(new { Method = method, Payment = choice, PaymentPlan = "v1" });
        var plan = Plan(order);
        var form = Form(order);
        AdminPaymentsController.SuggestReceipt(form, plan);
        Assert.False(plan.IsPickupPos);
        Assert.Equal(expected, form.MethodN);
        Assert.DoesNotContain("ПОС", plan.EmailText());
    }
}
