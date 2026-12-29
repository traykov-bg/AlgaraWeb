using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.Services;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Shipping;
using Xunit;

namespace Algara.UnitTests.Services;

public sealed class LeadTimesTests
{
    private static readonly DateOnly Monday = new(2027, 1, 11);
    private static readonly LeadCalendar Calendar = LeadCalendar.From(new());
    private static readonly List<LeadLine> Mixed = [new(14, 1, 12, 4, 3, 15, true), new(16, 2, null, 1, 0, 30, false)];

    [Fact]
    public void ParallelManufactureThenOneTransportLeg()
    {
        var estimate = LeadTimes.Calculate(Calendar, DeliveryMethod.OwnTransport, Mixed, Monday);
        Assert.Equal(35, estimate.TotalDays);
        Assert.Equal(3, estimate.ReadyQuantity);
        Assert.Equal(new DateOnly(2027, 2, 1), estimate.Lines[0].ReadyBy);
        Assert.Equal(new DateOnly(2027, 2, 22), estimate.ReadyBy);
        Assert.Equal(new DateOnly(2027, 3, 1), estimate.ExpectedBy);
        Assert.Equal(new DateOnly(2027, 1, 18), Calendar.Add(Monday, estimate.EarlyDays));
        Assert.True(estimate.CanSplit);
        Assert.DoesNotContain(Mixed, i => i.ReadyBy.HasValue);
    }

    [Fact]
    public void NoDateUntilConfirmedAndNoNumericPromiseForOffer()
    {
        var pending = LeadTimes.Calculate(Calendar, DeliveryMethod.Pickup, Mixed, null);
        Assert.Null(pending.ExpectedBy);
        Assert.Equal(31, pending.TotalDays);
        var offer = LeadTimes.Calculate(Calendar, DeliveryMethod.Pickup, Mixed, Monday, "В началото на април");
        Assert.Null(offer.ExpectedBy);
        Assert.Null(offer.ReadyBy);
        Assert.False(offer.CanSplit);
        Assert.Contains("В началото на април", offer.EmailText(new Order()));
        Assert.DoesNotContain("31", offer.EmailText(new Order()));
    }

    [Fact]
    public void FrozenDatesAndModelExceptionSurviveCompanyChanges()
    {
        var settings = new DeliveryTimingSettings { ClosedDates = "2027-02-01,2027-01-15,2027-02-01" };
        var frozen = LeadTimes.Calculate(LeadCalendar.From(settings), DeliveryMethod.Pickup, Mixed, Monday);
        var order = new Order { TimingSnapshot = JsonSerializer.Serialize(frozen) };
        settings.ClosedDates = "";
        settings.PickupDays = 30;
        var stored = Assert.IsType<LeadEstimate>(LeadTimes.Read(order));
        Assert.Equal(new DateOnly(2027, 2, 3), stored.Lines[0].ReadyBy);
        Assert.Equal(new DateOnly(2027, 2, 25), stored.ExpectedBy);
        Assert.Equal(2, stored.Calendar.ClosedDates.Length);
        Assert.Equal(1, stored.DeliveryDays);
    }

    [Theory]
    [InlineData(false, 0, 15)]
    [InlineData(false, 1, 18)]
    [InlineData(true, 1, 16)]
    [InlineData(true, 2, 18)]
    public void CountFromNextWorkingDay(bool saturday, int workingDays, int day)
    {
        var calendar = Calendar with { Saturday = saturday };
        Assert.Equal(new DateOnly(2027, 1, day), calendar.Add(new(2027, 1, 15), workingDays));
    }

    [Fact]
    public void SofiaDayAndHolidayAcrossYearBoundary()
    {
        var day = OrderTime.Day(new DateTime(2026, 12, 30, 22, 8, 0, DateTimeKind.Utc));
        Assert.Equal(new DateOnly(2026, 12, 31), day);
        var calendar = Calendar with { ClosedDates = [new(2027, 1, 1)] };
        Assert.Equal(new DateOnly(2027, 1, 4), calendar.Add(day, 1));
    }

    [Fact]
    public void StockFoundAtConfirmationRemovesProductionAndSplitOption()
    {
        var stock = Mixed.Select(i => i with { ReadyQuantity = i.Quantity }).ToList();
        var result = LeadTimes.Calculate(Calendar with { PickupDays = 0 }, DeliveryMethod.Pickup, stock, Monday);
        Assert.False(result.CanSplit);
        Assert.Null(result.ReadyBy);
        Assert.Equal(Monday, result.ExpectedBy);
        Assert.Equal(0, result.TotalDays);
    }

    [Fact]
    public void SplitKeepsAgreedProductionDateAndStartsNewShipmentOnSplitDay()
    {
        var original = LeadTimes.Calculate(Calendar, DeliveryMethod.OwnTransport, Mixed, Monday);
        var split = Monday.AddDays(10);
        var remaining = LeadTimes.Calculate(Calendar, DeliveryMethod.OwnTransport,
            [original.Lines[0] with { Quantity = 1, ReadyQuantity = 0 }, original.Lines[1]], Monday, revisedOn: split);
        var first = LeadTimes.Calculate(Calendar, DeliveryMethod.SpeedyOffice,
            [original.Lines[0] with { Quantity = 3 }], Monday, revisedOn: split);
        Assert.Equal(original.ExpectedBy, remaining.ExpectedBy);
        Assert.Null(first.ReadyBy);
        Assert.Equal(new DateOnly(2027, 1, 28), first.ExpectedBy);
        Assert.Equal(Monday, first.ConfirmedOn);
        Assert.False(first.CanSplit);
        Assert.False(remaining.CanSplit);
    }

    [Fact]
    public void SplitPreviewUsesChosenMethodsAndOnlyMovesReadyUnits()
    {
        var calendar = Calendar with { CourierDays = 2 };
        var original = LeadTimes.Calculate(calendar, DeliveryMethod.OwnTransport, Mixed, Monday);
        OrderItem[] items = [new() { N = 14, Quantity = 4, ReservedQuantity = 3 }, new() { N = 16, Quantity = 1 }];
        var moved = new Dictionary<int, int> { [14] = 3 };
        var day = Monday.AddDays(1);
        Assert.Equal(new DateOnly(2027, 1, 14), LeadTimes.SplitDeadline(original, items, moved,
            DeliveryMethod.SpeedyOffice, true, day));
        Assert.Equal(original.ExpectedBy, LeadTimes.SplitDeadline(original, items, moved,
            DeliveryMethod.OwnTransport, false, day));
        Assert.Equal(new DateOnly(2027, 2, 23), LeadTimes.SplitDeadline(original, items, moved,
            DeliveryMethod.Pickup, false, day));
        Assert.Equal(4, items[0].Quantity);
        Assert.Equal(3, items[0].ReservedQuantity);
    }

    [Fact]
    public void OnlyAnExplicitRequestOnAMixedOrderAppearsInMail()
    {
        var order = new Order();
        var pending = LeadTimes.Calculate(Calendar, DeliveryMethod.Pickup, Mixed, null);
        Assert.DoesNotContain("Заявихте", pending.EmailText(order));
        var acknowledgement = pending.EmailText(order, splitRequested: true);
        Assert.Contains("Заявихте по-ранно получаване", acknowledgement);
        Assert.Contains("You requested earlier", acknowledgement);
        Assert.Contains("31", acknowledgement);

        var confirmed = LeadTimes.Calculate(Calendar, DeliveryMethod.Pickup, Mixed, Monday);
        Assert.DoesNotContain("Заявката за разделяне", confirmed.EmailText(order));
        Assert.Contains("Заявката за разделяне", confirmed.EmailText(order, splitRequested: true));
        Assert.Contains("Your split request", confirmed.EmailText(order, splitRequested: true));
        var ready = LeadTimes.Calculate(Calendar, DeliveryMethod.Pickup,
            [Mixed[0] with { ReadyQuantity = 4 }], Monday);
        Assert.Equal(ready.EmailText(order), ready.EmailText(order, splitRequested: true));
    }

    [Fact]
    public void MailShowsOnlyCustomerDatesAndEachManufacturedQuantity()
    {
        var order = new Order { OrderItems = [new() { N = 14, ProductName = "Лина" }, new() { N = 16, ProductName = "Тера" }] };
        var result = LeadTimes.Calculate(Calendar, DeliveryMethod.OwnTransport, Mixed, Monday).EmailText(order);
        Assert.Contains("01.03.2027", result);
        Assert.Contains("Лина × 1", result);
        Assert.Contains("Тера × 1", result);
        Assert.Contains("01.02.2027", result);
        Assert.DoesNotContain("Calendar", result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("bad legacy data")]
    [InlineData("{}")]
    [InlineData("[]")]
    public void MissingTimingsAreNotInvented(string? snapshot) =>
        Assert.Null(LeadTimes.Read(new() { TimingSnapshot = snapshot }));
}
