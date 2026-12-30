using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.Services.Cart;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Payments;
using Algara.Web.Services.Shipping;

namespace Algara.UnitTests.Services;

public sealed class CourierRecalculationTests
{
    private static Order StaffReceipt() => new()
    {
        CreatedByStaffId = "operator",
        Status = OrderStatus.Pending,
        DepositPercent = 50m,
        DeliverySnapshot = JsonSerializer.Serialize(new { Method = DeliveryMethod.EcontOffice, Payment = "OnReceipt" })
    };

    [Fact]
    public void StaffOrderWithoutPaymentPlanIncludesServicesAndNetReceiptsAfterAnotherEdit()
    {
        var order = StaffReceipt();
        var initial = CheckoutPayment.RevisedCourier(order, 0m, 50m, false);
        Assert.Equal(700m, initial.Collection(650m));

        var quote = new DeliveryQuote(650m, 0m, DateTimeOffset.UnixEpoch) { ServicesAmount = 50m };
        order.DeliverySnapshot = OrderSplitService.RevisedDestination(order, new() { Method = DeliveryMethod.SpeedyAddress }, quote);
        var revised = CheckoutPayment.RevisedCourier(order, 150m, 50m, false);
        Assert.Equal(550m, revised.Collection(650m));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AcceptedOfferAndStorefrontUseTheSameOutstandingAmount(bool fromOffer)
    {
        var order = StaffReceipt();
        if (fromOffer)
        {
            order.InquiryN = 9;
            order.InquiryOfferN = 12;
        }
        else
        {
            order.CreatedByStaffId = null;
            order.DeliverySnapshot = """{"Method":3,"Payment":"OnReceipt","PaymentPlan":"v1"}""";
        }

        var payment = CheckoutPayment.RevisedCourier(order, 400m, 50m, true);
        Assert.Equal(300m, payment.Collection(650m));
    }

    [Fact]
    public void PendingManufactureQuoteMatchesTheOrderMinimumAndDoesNotDeductItTwice()
    {
        var order = StaffReceipt();
        order.DepositRequired = true;
        order.TotalAmount = 650m + 50m;
        var deposit = PaymentRules.Deposit(order, exempt: false);
        Assert.Equal(350m, deposit);
        Assert.Equal(350m, CheckoutPayment.RevisedCourier(order, 0m, 50m, true).Collection(650m));
        Assert.Equal(350m, CheckoutPayment.RevisedCourier(order, deposit, 50m, true).Collection(650m));
    }

    [Theory]
    [InlineData(650, false, 600)]
    [InlineData(650, true, 350)]
    [InlineData(750, false, 400)]
    public void ConfirmedShortfallIsNotCountedAsPaidUnlessTheMinimumMustBeCoveredBeforeShipping(
        int goods, bool recheck, int expected)
    {
        var order = StaffReceipt();
        order.Status = OrderStatus.Confirmed;
        order.DepositRequired = true;
        order.TotalAmount = 700m;
        order.DepositRecheckRequired = recheck;
        var payment = CheckoutPayment.RevisedCourier(order, 100m, 50m, true);
        Assert.Equal((decimal)expected, payment.Collection(goods));
    }

    [Fact]
    public void SplitUsesOnlyEachPartsServicesAndAssignedReceipts()
    {
        var order = StaffReceipt();
        order.Status = OrderStatus.Confirmed;
        order.DepositRequired = true;
        var remaining = CheckoutPayment.RevisedCourier(order, 400m, 35m, true);
        var separated = CheckoutPayment.RevisedCourier(order, 50m, 15m, false);

        Assert.Equal(285m, remaining.Collection(650m));
        Assert.Equal(165m, separated.Collection(200m));
    }

    [Theory]
    [InlineData(false, 0, 390)]
    [InlineData(false, 100, 390)]
    [InlineData(false, 300, 350)]
    [InlineData(true, 0, 650)]
    [InlineData(true, 100, 550)]
    [InlineData(true, 700, 0)]
    public void StaffManufactureUsesTheHigherOfMinimumAndReceivedOnce(bool exempt, int paid, int expected)
    {
        var order = StaffReceipt();
        order.DepositPercent = 40m;
        order.DepositExempt = exempt;
        var payment = CheckoutPayment.RevisedCourier(order, paid, 0m, true);
        Assert.Equal((decimal)expected, payment.Collection(650m));
    }

    [Theory]
    [InlineData("BankTransfer")]
    [InlineData("BankSplit")]
    public void BankAgreementNeverTurnsIntoCollection(string choice)
    {
        var order = StaffReceipt();
        order.DeliverySnapshot = JsonSerializer.Serialize(new { Method = DeliveryMethod.EcontAddress, Payment = choice, PaymentPlan = "v1" });
        var payment = CheckoutPayment.RevisedCourier(order, 100m, 50m, true);
        Assert.True(payment.Prepaid);
        Assert.Equal(0m, payment.Collection(650m));
    }

    [Theory]
    [InlineData("operator", null)]
    [InlineData("operator", "{")]
    [InlineData("operator", """{"Method":99,"Payment":"OnReceipt"}""")]
    [InlineData("operator", """{"Method":2,"Payment":"Unknown"}""")]
    [InlineData("operator", """{"Method":2,"Payment":"OnReceipt","PaymentPlan":"v2"}""")]
    [InlineData(null, """{"Method":2,"Payment":"OnReceipt"}""")]
    public void UnrecognizedAgreementRetainsTheLegacyQuote(string? actor, string? snapshot)
    {
        var order = new Order { CreatedByStaffId = actor, DeliverySnapshot = snapshot };
        Assert.Equal(default(CourierPayment), CheckoutPayment.RevisedCourier(order, 400m, 50m, true));
    }

    [Theory]
    [InlineData(DeliveryMethod.OwnTransport, false, 0)]
    [InlineData(DeliveryMethod.OwnTransport, true, 375)]
    [InlineData(DeliveryMethod.EcontOffice, false, 0)]
    [InlineData(DeliveryMethod.EcontOffice, true, 325)]
    [InlineData(DeliveryMethod.Pickup, false, 0)]
    [InlineData(DeliveryMethod.Pickup, true, 325)]
    public void OnlyAShortfallTriggersTheMinimumOnTheFullOrder(DeliveryMethod method, bool shortfall, int expected)
    {
        var available = shortfall ? 1 : 2;
        var cart = new CartSnapshot
        {
            Lines = [new CartLine
            {
                Entry = new(7, null, 2), UnitPrice = 300m, AvailableQuantity = available,
                Availability = shortfall ? ProductAvailability.MadeToOrder : ProductAvailability.InStock
            }]
        };
        var delivery = method == DeliveryMethod.OwnTransport ? 100m : 0m;
        var quote = new DeliveryQuote(cart.GoodsSubtotal, delivery, DateTimeOffset.UnixEpoch) { ServicesAmount = 50m };
        var policy = new CheckoutPaymentPolicy(CheckoutPayment.RequiresDeposit(cart), 50m, false, true, true, "v1", 1);
        Assert.Equal(shortfall, policy.Required);
        Assert.Equal((decimal)expected, policy.Deposit(quote.Total));

        var order = new Order
        {
            DeliverySnapshot = JsonSerializer.Serialize(new { Method = method }),
            DeliveryAmount = delivery, TotalAmount = quote.Total, DepositPercent = policy.Percent,
            OrderItems =
            [
                new OrderItem { Quantity = 2, UnitPrice = 300m, ReservedQuantity = available, RequiresManufacturing = shortfall },
                new OrderItem { IsService = true, Quantity = 1, UnitPrice = 50m }
            ]
        };
        if (delivery > 0m)
            order.OrderItems.Add(new OrderItem { IsService = true, ServiceRole = ServiceProductRoles.Delivery, Quantity = 1, UnitPrice = delivery });
        order.DepositRequired = PaymentRules.RequiresDeposit(order);
        Assert.Equal(shortfall, order.DepositRequired);
        Assert.Equal((decimal)expected, PaymentRules.Deposit(order, exempt: false));
    }
}
