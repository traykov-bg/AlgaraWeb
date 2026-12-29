using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.Services.Cart;
using Algara.Web.Services.Checkout;
using Algara.Web.ViewModels;
using Algara.Web.Services.Payments;
using Algara.Web.Services.Shipping;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Services;

public sealed class CheckoutPaymentTests
{
    private static CheckoutPaymentPolicy Policy => new(true, 50m, false, true, true, "v1", 1);

    private static Order Example(string choice, OrderStatus status = OrderStatus.Pending) => new()
    {
        N = 15, Status = status, TotalAmount = 359.99m, DepositRequired = true, DepositPercent = 50m,
        DeliverySnapshot = JsonSerializer.Serialize(new { Method = DeliveryMethod.EcontOffice, Payment = choice, PaymentPlan = "v1" })
    };

    [Theory]
    [InlineData("OnlineCard")]
    [InlineData("Card")]
    [InlineData("POS")]
    [InlineData("banktransfer")]
    [InlineData(null)]
    [InlineData("")]
    public void CardsAndUnknownMethodsAreNotCheckoutOptions(string? method) =>
        Assert.False(CheckoutPayment.Supported(method));

    [Fact]
    public void OptionsFollowTheEffectiveDepositAndActiveMethods()
    {
        Assert.Equal(180m, Policy.Deposit(359.99m));
        Assert.Equal("BankSplit", Policy.Normalize("BankSplit"));
        Assert.Equal("BankTransfer", (Policy with { Exempt = true }).Normalize("BankSplit"));
        Assert.Equal("BankTransfer", (Policy with { Required = false }).Normalize("BankSplit"));
        Assert.Equal("BankTransfer", (Policy with { Percent = 100m }).Normalize("OnReceipt"));
        Assert.Equal("BankTransfer", Policy.Normalize("OnReceipt", .01m));
        Assert.Equal("BankTransfer", (Policy with { ReceiptAvailable = false }).Normalize("OnReceipt"));
        Assert.False((Policy with { BankAvailable = false }).Available);
        var cash = Policy with { BankAvailable = false, Exempt = true };
        Assert.True(cash.Available);
        Assert.Equal("OnReceipt", cash.Normalize("BankTransfer"));
        Assert.False((cash with { ReceiptAvailable = false }).Available);
    }

    [Fact]
    public void PartialAndFullTransfersGateConfirmationAndDispatch()
    {
        var order = Example("BankTransfer");
        Assert.NotNull(OrderStatusPaymentNotice.Create(order, OrderStatus.Confirmed, 180m, true, 30, false));
        Assert.Null(OrderStatusPaymentNotice.Create(order, OrderStatus.Confirmed, order.AmountDue, true, 30, false));
        order = Example("BankSplit");
        Assert.Null(OrderStatusPaymentNotice.Create(order, OrderStatus.Confirmed, 180m, false, 0, false));
        order.Status = OrderStatus.Confirmed;
        Assert.NotNull(OrderStatusPaymentNotice.Create(order, OrderStatus.Shipped, 180m, false, 0, false));
        Assert.Null(OrderStatusPaymentNotice.Create(order, OrderStatus.Shipped, 359.99m, false, 0, false));
        Assert.Null(OrderStatusPaymentNotice.Create(Example("OnReceipt", OrderStatus.Confirmed), OrderStatus.Shipped, 180m, false, 0, false));
    }

    [Fact]
    public void PaymentPlanFollowsChoiceAndNetReceiptsAfterSplit()
    {
        var order = Example("BankSplit", OrderStatus.Confirmed);
        order.DeliverySnapshot = OrderPaymentPlan.MarkRequested(order.DeliverySnapshot!);
        var next = OrderSplitService.RevisedDestination(order, new() { Method = DeliveryMethod.SpeedyOffice },
            new DeliveryQuote(199.99m, 0m, DateTimeOffset.UtcNow));
        order.DeliverySnapshot = next;
        Assert.Equal("BankSplit", CheckoutPayment.Choice(order));
        Assert.True(OrderPaymentPlan.Calculate(order, 200m, false, null)!.WaitingForReadiness);
        Assert.Equal(0m, CheckoutPayment.RevisedCourier(order, 200m, 0m, true).Collection(359.99m));
        Assert.Equal(159.99m, CheckoutPayment.RevisedCourier(Example("OnReceipt"), 200m, 0m, true).Collection(359.99m));
        Assert.Equal(0m, CheckoutPayment.RevisedCourier(Example("OnReceipt"), 400m, 0m, true).Collection(359.99m));
    }

    [Fact]
    public void QuoteBecomesStaleEvenIfOnlyTheNumberOfUnitsToMakeChanges()
    {
        var quote = new DeliveryQuote(500m, 0m, DateTimeOffset.UtcNow);
        string Token(int available) => CheckoutTokens.Fingerprint(new CartSnapshot
        {
            Lines = [new CartLine
            {
                Product = new Product(), Entry = new(7, null, 5), UnitPrice = 100m,
                AvailableQuantity = available, Availability = ProductAvailability.MadeToOrder
            }]
        }, new CheckoutForm(), quote);

        Assert.NotEqual(Token(2), Token(3));
        Assert.NotEqual(Token(2), Token(0));
        Assert.Equal(Token(2), Token(2));
    }

    [Theory]
    [InlineData(true, 0, 8000)]
    [InlineData(false, 20, 6875)]
    [InlineData(false, 90, 0)]
    public void SplitReadyGoodsUseTheirOwnDepositAndFreightTerms(bool recipientPaysShipping, int allocated, int expectedCents)
    {
        var order = Example("OnReceipt", OrderStatus.Confirmed);
        var payment = CheckoutPayment.RevisedCourier(order, allocated, 0m, false);
        var quote = new DeliveryQuote(80m, 8.75m, DateTimeOffset.UtcNow)
            { RecipientPaysShipping = recipientPaysShipping };
        order.DeliverySnapshot = OrderSplitService.RevisedDestination(order, new() { Method = DeliveryMethod.EcontOffice }, quote);
        order.TotalAmount = quote.Total;
        order.DepositRequired = false;
        var plan = OrderPaymentPlan.Calculate(order, allocated, false, null)!;
        Assert.Equal(expectedCents / 100m, plan.CourierCollection(quote.DeliveryAmount));
        Assert.Equal(expectedCents / 100m, payment.Collection(recipientPaysShipping ? quote.GoodsAmount : quote.Total));
    }

    private static Partner Merchant() => new()
    {
        N = 99, TransferRecipient = "Sample recipient", TransferIban = "BG52TEST12345678000001",
        TransferBank = "Example Bank", TransferBic = "TESTBGSF"
    };

    [Fact]
    public void TransferDataIsOptionalButRequiresACompleteAccount()
    {
        var form = new PartnerForm { SiteName = "Site" };
        IEnumerable<string> Errors() => form.Validate(new ValidationContext(form)).SelectMany(e => e.MemberNames);
        Assert.Empty(Errors());
        form.TransferBank = "Example";
        Assert.Contains("TransferRecipient", Errors());
        Assert.Contains("TransferIban", Errors());
        form.TransferIban = "bg52 test 1234 5678 0000 01";
        form.TransferRecipient = "Recipient";
        Assert.Empty(Errors());
        form.TransferBic = "testbgsfxxx";
        Assert.Empty(Errors());
        form.TransferBic = "TEST1GSF";
        Assert.Contains("TransferBic", Errors());
        form.TransferIban = "BG52TEST12345678000002";
        Assert.Contains("TransferIban", Errors());
        form.TransferBank = "Example\r\nUnexpected";
        Assert.Contains("TransferBank", Errors());
        Assert.True(TransferAccount.ValidIban("DE89370400440532013000"));
    }

    [Fact]
    public void NoBankDetailsInPartnerJsonOrOrderCustomerSnapshot()
    {
        var merchant = Merchant();
        foreach (var json in new[] { JsonSerializer.Serialize(merchant), OrderPartnerSnapshot.Create(merchant) })
        {
            Assert.DoesNotContain(merchant.TransferRecipient!, json);
            Assert.DoesNotContain(merchant.TransferIban!, json);
            Assert.DoesNotContain(merchant.TransferBank!, json);
            Assert.DoesNotContain(merchant.TransferBic!, json);
        }
    }

    [Fact]
    public void OnlyTheAgreedOfferActivatesInstructionsOnStaffOrders()
    {
        var order = Example("OnReceipt");
        order.DeliverySnapshot = """{"Payment":"OnReceipt","Method":0}""";
        Assert.Null(OrderPaymentPlan.Calculate(order, 25m, false, Merchant()));
        order.InquiryN = 9;
        Assert.Null(OrderPaymentPlan.Calculate(order, 25m, false, Merchant()));
        order.InquiryOfferN = 11;
        var plan = OrderPaymentPlan.Calculate(order, 25m, false, Merchant())!;
        Assert.Equal(155m, plan.BankDue);
        Assert.Equal(334.99m, plan.Remaining);
        Assert.Contains("155.00 EUR", plan.EmailText());
        Assert.Contains("179.99 EUR", plan.EmailText());
        Assert.Contains("Поръчка 15", plan.EmailText());
        Assert.Contains(Merchant().TransferIban!, plan.EmailText());
        Assert.Null(OrderPaymentPlan.Calculate(order, 25m, true, Merchant())!.Iban);
        order.Status = OrderStatus.Cancelled;
        Assert.Null(OrderPaymentPlan.Calculate(order, 25m, false, Merchant()));
    }

    [Fact]
    public void ChangingTheCompanyCannotRedirectPaymentOnExistingOrSplitOrders()
    {
        var order = Example("BankTransfer");
        order.DeliverySnapshot = """{"Method":0,"Payment":"BankTransfer","PaymentPlan":"v1","MerchantN":99}""";
        var merchant = Merchant();
        Assert.Equal(merchant.TransferIban, OrderPaymentPlan.Calculate(order, 0m, false, merchant)!.Iban);
        merchant.N++;
        Assert.Null(OrderPaymentPlan.Calculate(order, 0m, false, merchant)!.Iban);
        order.DeliverySnapshot = OrderSplitService.RevisedDestination(order, new() { Method = DeliveryMethod.Pickup },
            new DeliveryQuote(199.99m, 0m, DateTimeOffset.UtcNow));
        Assert.Null(OrderPaymentPlan.Calculate(order, 0m, false, merchant)!.Iban);
        Assert.Equal(Merchant().TransferIban, OrderPaymentPlan.Calculate(order, 0m, false, Merchant())!.Iban);
    }
}
