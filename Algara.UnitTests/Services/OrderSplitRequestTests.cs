using Algara.Data.Models;
using Algara.Web.Controllers;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Email;
using Algara.Web.Services.Shipping;
using Microsoft.AspNetCore.Mvc;

namespace Algara.UnitTests.Services;

public sealed class OrderSplitRequestTests
{
    private static Order Mixed() => new()
    {
        N = 7, Status = OrderStatus.Confirmed, SubmissionId = Guid.NewGuid(),
        OrderItems =
        [
            new() { N = 33, ProductN = 9, Quantity = 4, ReservedQuantity = 3, RequiresManufacturing = true },
            new() { N = 34, ProductN = 10, Quantity = 1, RequiresManufacturing = true },
            new() { N = 35, ProductN = 11, Quantity = 1, IsService = true }
        ]
    };

    private static LeadEstimate Timing() => LeadTimes.Calculate(
        new LeadCalendar(30, 5, 5, 1, false, []), DeliveryMethod.OwnTransport,
        [new(33, 9, null, 4, 3, 15, true), new(34, 10, null, 1, 0, 30, false)], new DateOnly(2027, 1, 11));

    private static LeadEstimate PendingTiming() => LeadTimes.Calculate(
        new LeadCalendar(30, 5, 5, 1, false, []), DeliveryMethod.OwnTransport,
        [new(0, 10, null, 1, 0, 30, false), new(0, 9, null, 4, 3, 15, true)], null);

    [Theory]
    [InlineData(OrderStatus.Pending, true, false)]
    [InlineData(OrderStatus.Confirmed, true, true)]
    [InlineData(OrderStatus.Shipped, false, false)]
    [InlineData(OrderStatus.Delivered, false, false)]
    [InlineData(OrderStatus.Cancelled, false, false)]
    public void ActiveRequestIsDistinctFromPermissionToPerformASplit(OrderStatus status, bool eligible, bool executable)
    {
        var order = Mixed();
        order.Status = status;
        var request = new OrderEvent { N = 1, OrderN = order.N, Action = OrderSplitRequests.Requested };
        Assert.Equal(eligible, OrderSplitRequests.CanRequest(order));
        Assert.Equal(eligible, OrderSplitRequests.Pending(order, [request]));
        Assert.Equal(executable, OrderSplitService.CanSplit(order));
        order.WaybillNumber = "123";
        Assert.False(OrderSplitRequests.CanRequest(order));
        Assert.False(OrderSplitRequests.Pending(order, [request]));
        order.WaybillNumber = null;
        order.SubmissionId = null;
        Assert.False(OrderSplitRequests.CanRequest(order));
    }

    [Fact]
    public void PendingRequestMatchesCheckoutLinesBeforeKeysExistAndEditedLinesWithKeys()
    {
        var order = Mixed();
        order.Status = OrderStatus.Pending;
        var timing = PendingTiming();
        Assert.True(OrderSplitRequests.MatchesPending(order, timing));
        timing.Lines[0] = timing.Lines[0] with { ItemN = 34 };
        timing.Lines[1] = timing.Lines[1] with { ItemN = 33 };
        Assert.True(OrderSplitRequests.MatchesPending(order, timing));
        Assert.False(OrderSplitRequests.MatchesPending(order, Timing()));
        timing.Lines[1] = timing.Lines[1] with { ItemN = 34 };
        Assert.False(OrderSplitRequests.MatchesPending(order, timing));
        Assert.False(OrderSplitRequests.MatchesPending(order, PendingTiming() with { OfferTerms = "По оферта" }));
        order.InquiryOfferN = 15;
        Assert.False(OrderSplitRequests.MatchesPending(order, PendingTiming()));
    }

    [Fact]
    public void AReservationForADifferentVariantOrQuantityDoesNotSatisfyThePendingRequest()
    {
        var order = Mixed();
        order.Status = OrderStatus.Pending;
        var timing = PendingTiming();
        var seat = order.OrderItems.First();
        seat.VariantN = 20;
        Assert.False(OrderSplitRequests.MatchesPending(order, timing));
        timing.Lines[1] = timing.Lines[1] with { VariantN = 20 };
        Assert.True(OrderSplitRequests.MatchesPending(order, timing));
        seat.ReservedQuantity--;
        Assert.False(OrderSplitRequests.MatchesPending(order, timing));
        seat.ReservedQuantity++;
        seat.Quantity++;
        Assert.False(OrderSplitRequests.MatchesPending(order, timing));
    }

    [Theory]
    [InlineData(true, 3, true)]
    [InlineData(true, 2, false)]
    [InlineData(true, 0, false)]
    [InlineData(false, 0, true)]
    [InlineData(false, 1, true)]
    [InlineData(false, 2, false)]
    public void ReadyChairsMustBeMovableInTheCurrentStockMode(bool active, int held, bool allowed)
    {
        var holds = new Dictionary<int, long> { [33] = held, [34] = 1 };
        Assert.Equal(allowed, OrderSplitRequests.CanMoveReadyUnits(Mixed(), Timing(), holds, active));
    }

    [Fact]
    public void NoPhysicalSplitForAnUnconfirmedSentOfferedOrFullyReadyOrder()
    {
        var order = Mixed();
        var timing = Timing();
        bool Allowed() => OrderSplitRequests.CanMoveReadyUnits(order, timing, new Dictionary<int, long>(), false);
        Assert.True(Allowed());
        foreach (var status in Enum.GetValues<OrderStatus>().Where(s => s != OrderStatus.Confirmed))
        {
            order.Status = status;
            Assert.False(Allowed());
        }
        order.Status = OrderStatus.Confirmed;
        order.WaybillNumber = "123";
        Assert.False(Allowed());
        order.WaybillNumber = null;
        timing = timing with { OfferTerms = "Срок по оферта" };
        Assert.False(Allowed());
        timing = Timing();
        foreach (var item in order.OrderItems.Where(i => !i.IsService)) item.ReservedQuantity = item.Quantity;
        Assert.False(Allowed());
    }

    [Fact]
    public void AvailabilityOfAnotherLineCannotReplaceAnAdvertisedUnit()
    {
        var order = Mixed();
        order.OrderItems.First().ReservedQuantity--;
        order.OrderItems.ElementAt(1).ReservedQuantity++;
        Assert.False(OrderSplitRequests.CanMoveReadyUnits(order, Timing(), new Dictionary<int, long>(), false));
    }

    [Theory]
    [InlineData(SplitRequestState.Available, "request", true)]
    [InlineData(SplitRequestState.Available, "withdraw", false)]
    [InlineData(SplitRequestState.Pending, "request", false)]
    [InlineData(SplitRequestState.Pending, "withdraw", true)]
    [InlineData(SplitRequestState.Unavailable, "request", false)]
    [InlineData(SplitRequestState.Unavailable, "withdraw", false)]
    [InlineData(SplitRequestState.Pending, "split", false)]
    public void OnlyOneDirectionIsAvailableAtATime(SplitRequestState state, string command, bool allowed) =>
        Assert.Equal(allowed, OrderSplitRequests.CanApply(state, command));

    [Fact]
    public void QueueAndDetailAgreeAcrossWithdrawalsRetriesAndSplits()
    {
        var order = Mixed();
        List<OrderEvent> changes = [];
        void Check(string action, bool waiting, int n = 7)
        {
            changes.Add(new OrderEvent { OrderN = n, N = changes.Count + 1, Action = action });
            Assert.Equal(waiting, OrderSplitRequests.Pending(order, changes.AsEnumerable().Reverse()));
            Assert.Equal(waiting, OrderSplitRequests.PendingOrders(changes.AsQueryable()).Contains(order.N));
        }
        order.Status = OrderStatus.Pending;
        Check("Submitted", false);
        Check("SplitRequested", true);
        Check("SplitWithdrawn", false);
        Check("SplitRequested", true);
        order.Status = OrderStatus.Confirmed;
        Check("StatusChanged", true);
        Check("SplitNotNeeded", false);
        Check("OrderEdited", false);
        Check("SplitRequested", true);
        Check("Split", true, 8);
        Check("PaymentRecorded", true);
        Check("SplitWithdrawn", false);
        Check("SplitRequested", true);
        Check("Split", false);
        Check("SplitRequested", true);
        order.Status = OrderStatus.Shipped;
        Assert.False(OrderSplitRequests.Pending(order, changes));
    }

    [Fact]
    public void AGuestMustHaveThePrivateLinkForThisUnclaimedOrder()
    {
        var grant = AccountEmailRules.Issue();
        var order = new Order { GuestTokenHash = grant.Hash, SubmissionId = grant.Id };
        Assert.False(OrderSplitRequests.ValidGuest(order, null));
        Assert.True(OrderSplitRequests.ValidGuest(order, grant.LinkValue));
        var other = AccountEmailRules.Issue();
        Assert.False(OrderSplitRequests.ValidGuest(order, other.LinkValue));
        order.SubmissionId = other.Id;
        Assert.False(OrderSplitRequests.ValidGuest(order, other.LinkValue));
        Assert.False(OrderSplitRequests.ValidGuest(order, grant.LinkValue));
        order.SubmissionId = grant.Id;
        order.UserN = 1;
        Assert.False(OrderSplitRequests.ValidGuest(order, grant.LinkValue));
    }

    [Fact]
    public void GuestCookieScopedEndpointRequiresPostAndAntiforgery()
    {
        var method = typeof(OrderSplitRequestController).GetMethod(nameof(OrderSplitRequestController.Change))!;
        var post = Assert.Single(method.GetCustomAttributes(typeof(HttpPostAttribute), false).Cast<HttpPostAttribute>());
        Assert.Equal("Checkout/SplitRequest", post.Template);
        Assert.True(method.IsDefined(typeof(ValidateAntiForgeryTokenAttribute), false));
    }
}
