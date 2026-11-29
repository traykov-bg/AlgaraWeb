using Algara.Data.Models;
using Algara.Web.Services.Scheduling;

namespace Algara.UnitTests.Services;

public class VisitSchedulingTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);

    private static VisitForm Draft() => new()
    {
        OrderN = 4, SubmissionId = Guid.NewGuid(), Assembly = true, Date = Today
    };

    [Theory]
    [InlineData("{\"Method\":1}", true, true)]
    [InlineData("{\"Method\":1}", false, false)]
    [InlineData("{\"Method\":0}", true, false)]
    [InlineData("{\"Method\":3}", true, false)]
    [InlineData("{\"Method\":\"1\"}", true, false)]
    [InlineData("[]", true, false)]
    [InlineData("invalid", true, false)]
    [InlineData(null, true, false)]
    public void DeliveryUsesActualTransportAndFrozenRole(string? snapshot, bool row, bool expected)
    {
        var order = new Order { DeliverySnapshot = snapshot };
        if (row) order.OrderItems.Add(new() { IsService = true, Quantity = 1, UnitPrice = 0, ServiceRole = ServiceProductRoles.Delivery });
        Assert.Equal(expected, VisitRules.NeedsDelivery(order));
    }

    [Fact]
    public void AssemblyUsesFrozenRoleIncludingZeroPrice()
    {
        var order = new Order();
        order.OrderItems.Add(new() { IsService = true, ServiceRole = ServiceProductRoles.Additional, ProductName = "Монтаж" });
        Assert.False(VisitRules.NeedsAssembly(order));
        order.OrderItems.Add(new() { IsService = true, ServiceRole = ServiceProductRoles.Assembly, UnitPrice = 0 });
        Assert.True(VisitRules.NeedsAssembly(order));
    }

    [Theory]
    [InlineData(OrderStatus.Pending, false, false, false)]
    [InlineData(OrderStatus.Cancelled, true, true, false)]
    [InlineData(OrderStatus.Confirmed, true, false, true)]
    [InlineData(OrderStatus.Shipped, true, false, true)]
    [InlineData(OrderStatus.Delivered, true, false, false)]
    [InlineData(OrderStatus.Delivered, false, false, true)]
    [InlineData(OrderStatus.Delivered, true, true, true)]
    public void DeliveredOrdersAllowAssemblyAndRecordingExistingDelivery(OrderStatus status, bool delivery, bool existing, bool expected) =>
        Assert.Equal(expected, VisitRules.AllowedStatus(new Order { Status = status }, delivery, existing));

    [Fact]
    public void ProvisionalNeedsOnlyScopeAndDay()
    {
        var form = Draft();
        Assert.Null(VisitRules.Validate(form, Today));
        form.Date = null;
        Assert.Equal("Date", VisitRules.Validate(form, Today)?.Field);
        form.Date = DateOnly.MaxValue;
        Assert.Equal("Date", VisitRules.Validate(form, Today)?.Field);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PlanningAndReschedulingRequireTodayOrALaterDay(bool editing, bool confirmed)
    {
        var form = Draft();
        form.VisitN = editing ? 9 : null;
        form.Confirmed = confirmed;
        form.CustomerAgreed = confirmed;
        form.ArrivalFrom = new(8, 0);
        form.ArrivalTo = new(9, 0);
        form.TeamN = 1;
        form.MemberNs = [8];

        form.Date = Today.AddDays(-1);
        var error = VisitRules.Validate(form, Today);
        Assert.Equal("ScheduleDatePast", error?.Error);
        Assert.Equal(nameof(form.Date), error?.Field);
        form.Date = Today;
        Assert.Null(VisitRules.Validate(form, Today));
        form.Date = Today.AddDays(1);
        Assert.Null(VisitRules.Validate(form, Today));
    }

    [Fact]
    public void FinalAgreementRequiresWindowTeamMembershipAndCustomerAgreement()
    {
        var form = Draft();
        form.Confirmed = true;
        Assert.Equal("ArrivalFrom", VisitRules.Validate(form, Today)?.Field);
        form.ArrivalFrom = new(9, 30);
        Assert.Equal("ArrivalTo", VisitRules.Validate(form, Today)?.Field);
        form.ArrivalTo = new(9, 30);
        Assert.Equal("ArrivalTo", VisitRules.Validate(form, Today)?.Field);
        form.ArrivalTo = new(10, 25);
        Assert.Equal("TeamN", VisitRules.Validate(form, Today)?.Field);
        form.TeamN = 1;
        Assert.Equal("MemberNs", VisitRules.Validate(form, Today)?.Field);
        form.MemberNs = [8];
        Assert.Equal("CustomerAgreed", VisitRules.Validate(form, Today)?.Field);
        form.CustomerAgreed = true;
        Assert.Null(VisitRules.Validate(form, Today));
    }

    [Fact]
    public void RejectsFractionalSecondThatWouldRoundIntoAnotherArrivalSlot()
    {
        var form = Draft();
        form.ArrivalFrom = new TimeOnly(10, 0).Add(TimeSpan.FromMilliseconds(10));
        form.ArrivalTo = new TimeOnly(10, 0).Add(TimeSpan.FromMilliseconds(50));
        Assert.Equal("ScheduleWindowInvalid", VisitRules.Validate(form, Today)?.Error);
    }

    [Theory]
    [InlineData(9)]
    [InlineData(3)]
    public void EqualOrEarlierEndHasItsOwnFieldMessage(int endHour)
    {
        var form = Draft();
        form.ArrivalFrom = new(9, 38);
        form.ArrivalTo = new(endHour, 38);
        var error = VisitRules.Validate(form, Today);
        Assert.Equal("ScheduleEndAfterStart", error?.Error);
        Assert.Equal(nameof(form.ArrivalTo), error?.Field);
    }

    [Fact]
    public void ReadinessCountsIndividuallyManufacturedUnitsAndIgnoresServices()
    {
        var custom = new OrderItem { IndividualManufacture = true, Quantity = 2, ReadyQuantity = 1 };
        var stock = new OrderItem { Quantity = 3, DeductedQuantity = 3 };
        var order = new Order { Status = OrderStatus.Confirmed, OrderItems = [custom, stock, new() { IsService = true, Quantity = 1 }] };
        Assert.False(VisitRules.IsReady(order));
        custom.ReadyQuantity++;
        Assert.True(VisitRules.IsReady(order));
        stock.DeductedQuantity--;
        Assert.False(VisitRules.IsReady(order));
    }

    [Theory]
    [InlineData("{\"Method\":1,\"City\":\" София \",\"Address\":\"12\",\"DistanceKm\":10}", "{\"Method\":1,\"City\":\"София\",\"Address\":\" 12 \",\"DistanceKm\":20,\"ResolvedAddress\":\"нов\",\"AddressDetails\":null}", false)]
    [InlineData("{\"Method\":1,\"City\":\"София\"}", "{\"Method\":1,\"City\":\"Перник\"}", true)]
    [InlineData("{\"Method\":1,\"Address\":\"Липа 12\"}", "{\"Method\":1,\"Address\":\"Липа 21\"}", true)]
    [InlineData("{\"Method\":1,\"AddressDetails\":\"ет. 2\"}", "{\"Method\":1,\"AddressDetails\":\"ет. 3\"}", true)]
    [InlineData("{\"Method\":1,\"PostalCode\":\"1000\"}", "{\"Method\":1,\"PostalCode\":\"1100\"}", true)]
    [InlineData("{\"Method\":1}", "{\"Method\":0}", true)]
    [InlineData("malformed", "{\"Method\":1}", true)]
    [InlineData("[]", "{\"Method\":1}", true)]
    public void SplitReconfirmsOnlyChangesToTheAgreedDestination(string previous, string current, bool changed) =>
        Assert.Equal(changed, VisitRules.DeliveryDestinationChanged(previous, current));

    [Fact]
    public void DepositWarningUsesExistingRecheckFlagAndFrozenTerms()
    {
        var order = new Order { Status = OrderStatus.Confirmed, DepositRequired = true, DepositPercent = 25, TotalAmount = 100.01m };
        Assert.Equal(0, VisitRules.DepositShortfall(order, 20));
        order.DepositRecheckRequired = true;
        Assert.Equal(5.01m, VisitRules.DepositShortfall(order, 20));
        order.DepositExempt = true;
        Assert.Equal(0, VisitRules.DepositShortfall(order, 20));
    }
}
