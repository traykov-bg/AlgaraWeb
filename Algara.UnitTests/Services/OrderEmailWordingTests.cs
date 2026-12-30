using Algara.Data.Models;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Email;
using Algara.Web.Services.Shipping;
using Microsoft.AspNetCore.DataProtection;

namespace Algara.UnitTests.Services;

public sealed class OrderEmailWordingTests
{
    [Theory]
    [InlineData(DeliveryMethod.Pickup, 0)]
    [InlineData(DeliveryMethod.Pickup, 1)]
    [InlineData(DeliveryMethod.OwnTransport, 5)]
    [InlineData(DeliveryMethod.SpeedyOffice, 3)]
    public void PendingEstimateUsesOneConfirmationRule(DeliveryMethod method, int days)
    {
        var estimate = LeadTimes.Calculate(new(30, days, days, days, false, []), method,
            [new(1, 1, null, 1, 1, 30, true)], null);
        var text = estimate.EmailText(new Order());
        Assert.Contains("Срокът започва след потвърждение на поръчката.", text);
        Assert.Contains("The lead time starts once the order is confirmed.", text);
        Assert.DoesNotContain("служител", text);
        Assert.DoesNotContain("staff", text);
        Assert.DoesNotContain("our team confirms", text);
        Assert.Equal(method == DeliveryMethod.OwnTransport, text.Contains("часът за посещение"));
    }

    [Fact]
    public void CourierMailSeparatesRecipientFreightFromCollection()
    {
        var order = new Order { N = 15, DeliveryAmount = 8.79m };
        var plan = new OrderPaymentPlan(DeliveryMethod.EcontAddress, "OnReceipt", 0m, 128.79m,
            128.79m, 0m, 0m, 0m, false, null, null, "Поръчка 15", false) { RecipientPaysShipping = true };
        var text = plan.EmailText(order);
        Assert.Contains("Наложен платеж / Cash on delivery 120.00 EUR", text);
        Assert.Contains("Shipping paid separately to the courier 8.79 EUR", text);
        Assert.DoesNotContain("Deposit", text);
        var deferred = plan.EmailText(new Order { DeferredPaymentDays = 30 });
        Assert.Contains("отсрочено плащане", deferred);
        Assert.DoesNotContain("Cash on delivery", deferred);
    }

    [Fact]
    public void PaymentLeavingLessThanTheCourierFeeNeedsReviewBeforeCollection()
    {
        var order = new Order { DeliveryAmount = 8.79m };
        var plan = new OrderPaymentPlan(DeliveryMethod.EcontOffice, "OnReceipt", 125m, 128.79m,
            3.79m, 0m, 0m, 0m, false, null, null, "Поръчка 15", false) { RecipientPaysShipping = true };
        var text = plan.EmailText(order);
        Assert.Contains("Остатък / Balance 3.79 EUR", text);
        Assert.Contains("уточним сумата за куриера", text);
        Assert.Contains("confirm how much to pay the courier", text);
        Assert.DoesNotContain("Shipping paid separately", text);
        Assert.DoesNotContain("Cash on delivery", text);
    }

    [Fact]
    public void DepositAndSenderPaidFreightShowOneCourierBalance()
    {
        var plan = new OrderPaymentPlan(DeliveryMethod.EcontOffice, "OnReceipt", 20m, 98.79m,
            78.79m, 49.40m, 29.40m, 29.40m, false, null, null, "Поръчка 15", false);
        var text = plan.EmailText(new Order { DeliveryAmount = 8.79m });
        Assert.Contains("Капаро / Deposit 29.40 EUR", text);
        Assert.Contains("Cash on delivery 49.39 EUR", text);
        Assert.DoesNotContain("Shipping paid separately", text);
        Assert.DoesNotContain("IBAN", text);
    }

    [Theory]
    [InlineData(DeliveryMethod.Pickup, "преди вземане", "before collecting")]
    [InlineData(DeliveryMethod.EcontAddress, "преди изпращане", "before dispatch")]
    public void BalanceRequestNamesOnlyTheChosenHandover(DeliveryMethod method, string bg, string en)
    {
        var factory = new EmailOutboxFactory(new EphemeralDataProtectionProvider());
        var order = new Order { N = 15, Status = OrderStatus.Confirmed, ContactEmail = "buyer@example.test",
            DeliverySnapshot = """{"IsTest":true}""" };
        var plan = new OrderPaymentPlan(method, "BankSplit", 50m, 100m, 50m, 50m, 0m,
            50m, false, "Тест", "TEST-IBAN", "Поръчка 15", false);
        var message = OrderStatusEmail.BalanceRequest(factory, order, plan);
        Assert.StartsWith("[TEST]", message.Subject);
        Assert.True(factory.TryReadPayload(message, out var payload));
        Assert.Null(payload.ActionUrl);
        Assert.Contains(bg, payload.Text);
        Assert.Contains(en, payload.Text);
        Assert.Contains("Reference Поръчка 15", payload.Text);
        Assert.DoesNotContain("Cash on delivery", payload.Text);
        Assert.DoesNotContain("TEST-IBAN", message.Subject);
    }
}
