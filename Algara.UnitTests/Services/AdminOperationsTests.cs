using Algara.Data.Models;
using Algara.Web.Services.Checkout;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Services;

public class AdminOperationsTests
{
    [Fact]
    public void NoQueuePermissionIsDistinctFromAnEmptyQueue()
    {
        var date = new DateOnly(2026, 12, 15);
        var hidden = new AdminTaskCounts(date, null, null, null, null);
        Assert.False(hidden.HasWorkSections);
        Assert.Equal(0, hidden.Open);
        var empty = hidden with { Inquiries = 0 };
        Assert.True(empty.HasWorkSections);
        Assert.Equal(0, empty.Open);
        Assert.Equal(9, (empty with { Pending = 2, Confirmed = 3, Inquiries = 4 }).Open);
    }

    [Fact]
    public void DashboardUsesSelectedWeekAndKeepsTodaysCountAcrossYearBoundary()
    {
        var today = new DateOnly(2026, 12, 24);
        var counts = new AdminTaskCounts(today, 1, 2, null, 4);
        var dashboard = new AdminDashboardViewModel(counts, new DateOnly(2027, 1, 3));
        Assert.Equal(new DateOnly(2026, 12, 28), dashboard.WeekStart);
        Assert.Equal(today, dashboard.Counts.Today);
        Assert.Equal(4, dashboard.Counts.Visits);
        Assert.Equal(7, dashboard.Counts.Open);
    }

    [Theory]
    [InlineData("day", "2024-02-29", "2024-03-01")]
    [InlineData("week", "2024-02-26", "2024-03-04")]
    [InlineData("month", "2024-01-29", "2024-03-04")]
    public void CalendarUsesWholeWeeksAndExclusiveEnd(string mode, string start, string end)
    {
        var range = ScheduleDashboard.Range(new DateOnly(2024, 2, 29), mode);
        Assert.Equal(DateOnly.Parse(start), range.First);
        Assert.Equal(DateOnly.Parse(end), range.End);
    }

    [Fact]
    public void MonthNavigationHandlesShortMonthsAndYearChange()
    {
        var day = new DateOnly(2024, 1, 31);
        var board = new ScheduleDashboard(day, day, [], [], 1, false, null) { Selected = day, Mode = "month" };
        Assert.Equal(new DateOnly(2023, 12, 31), board.Move(-1));
        Assert.Equal(new DateOnly(2024, 2, 29), board.Move(1));
        Assert.Equal(new DateOnly(2024, 3, 31), board.Move(2));
    }

    [Fact]
    public void DispatchWaitsForIndividualWorkButOrdinaryBackordersDontBlockIt()
    {
        var custom = new OrderItem { Quantity = 2, IndividualManufacture = true };
        var order = new Order { Status = OrderStatus.Pending, OrderItems = [custom, new OrderItem { Quantity = 1, RequiresManufacturing = true }] };
        Assert.True(OrderLifecycleService.WaitingForManufacture(order));
        Assert.False(OrderLifecycleService.CanMarkReady(order, custom, 1));
        order.Status = OrderStatus.Confirmed;
        order.WaybillNumber = "123";
        Assert.True(OrderLifecycleService.WaitingForManufacture(order));
        Assert.True(OrderLifecycleService.CanMarkReady(order, custom, 1));
        custom.ReadyQuantity = custom.Quantity;
        Assert.False(OrderLifecycleService.WaitingForManufacture(order));
        Assert.False(OrderLifecycleService.CanMarkReady(order, custom, 1));
    }

    [Fact]
    public void ExistingWaybillAllowsOnlyForwardProgressOnIncompleteCustomItem()
    {
        var item = new OrderItem { Quantity = 2, IndividualManufacture = true, ReadyQuantity = 1 };
        var order = new Order { Status = OrderStatus.Confirmed, SubmissionId = Guid.NewGuid(), WaybillNumber = "123", OrderItems = [item] };
        Assert.False(OrderLifecycleService.CanMarkReady(order, item, 0));
        Assert.False(OrderLifecycleService.CanMarkReady(order, item, 1));
        Assert.True(OrderLifecycleService.CanMarkReady(order, item, 2));
        Assert.False(OrderLifecycleService.CanMarkReady(order, item, 3));
        order.Status = OrderStatus.Shipped;
        Assert.False(OrderLifecycleService.CanMarkReady(order, item, 2));
    }

    [Fact]
    public void LegacyShippedOrderCanCompleteMissingReadinessWithoutReducingQuantities()
    {
        var custom = new OrderItem { Quantity = 2, IndividualManufacture = true, ReadyQuantity = 1 };
        var old = new Order { Status = OrderStatus.Shipped, OrderItems = [custom] };
        Assert.False(OrderLifecycleService.CanMarkReady(old, custom, 0));
        Assert.False(OrderLifecycleService.CanMarkReady(old, custom, 1));
        Assert.True(OrderLifecycleService.CanMarkReady(old, custom, 2));
        old.Status = OrderStatus.Delivered;
        Assert.False(OrderLifecycleService.CanMarkReady(old, custom, 2));
    }

    [Fact]
    public void DefaultBalanceFilterAndExplicitAllHaveDifferentMeanings()
    {
        Assert.Equal("Outstanding", PaymentReport.InitialState(null, false));
        Assert.Equal("All", PaymentReport.InitialState(null, true));
        Assert.Equal("Paid", PaymentReport.InitialState("Paid", true));
    }

    [Theory]
    [InlineData(0, -1, "Overdue")]
    [InlineData(50, -1, "Overdue")]
    [InlineData(50, 0, "Partial")]
    [InlineData(100, -1, "Paid")]
    [InlineData(0, 0, "Unpaid")]
    [InlineData(101, -1, "Overpaid")]
    public void BalanceStateReflectsPaymentsAndDueDate(int paid, int dueDays, string expected)
    {
        var today = new DateOnly(2026, 12, 15);
        var row = new PaymentReportRow { Total = 100, Tracked = true, Paid = paid, Due = today.AddDays(dueDays) };
        Assert.Equal(expected, row.PaymentState(today));
        row.Status = OrderStatus.Cancelled;
        Assert.Equal(paid > 0 ? "RefundDue" : "Cancelled", row.PaymentState(today));
        row.Tracked = false;
        Assert.Equal("Legacy", row.PaymentState(today));
    }

    [Fact]
    public void MovementDefaultUsesCalendarMonthWithoutOverwritingClearedOrExplicitPeriod()
    {
        var filter = new PaymentMovementFilter();
        var today = new DateOnly(2024, 3, 31);
        filter.ApplyInitialPeriod(today, false);
        Assert.Equal(new DateOnly(2024, 2, 29), filter.From);
        Assert.Null(filter.To);
        filter.From = null;
        filter.ApplyInitialPeriod(today, true);
        Assert.Null(filter.From);
        filter.To = today;
        filter.ApplyInitialPeriod(today, false);
        Assert.Null(filter.From);
        Assert.Equal(today, filter.To);
    }

    [Fact]
    public void ReportTabsRememberEachPageWithoutNestingOrPropagatingUnexpectedRoutes()
    {
        var orders = new ReportPager("Index", 4, 5, 95, 20, new() { ["search"] = "Иван & Иво", ["state"] = "All" });
        var balances = new PaymentTabs(false, "?controller=Other&action=Delete&Location=Shop&other=bad&pageSize=50", orders);
        Assert.Equal("Shop", balances.Other["Location"]);
        Assert.False(balances.Other.ContainsKey("controller"));
        Assert.False(balances.Other.ContainsKey("action"));
        var movements = new ReportPager("Movements", 2, 3, 115, 50, new() { ["allDates"] = "true" });
        var switched = new PaymentTabs(true, balances.Other["other"], movements);
        Assert.Equal("Иван & Иво", switched.Other["Search"]);
        Assert.Equal("4", switched.Other["page"]);
        Assert.Equal("20", switched.Other["pageSize"]);
        Assert.DoesNotContain("other", switched.Other["other"]);
        Assert.Contains("allDates=true", switched.Other["other"]);
    }

    [Theory]
    [InlineData(20, 20)]
    [InlineData(50, 50)]
    [InlineData(-5, 10)]
    [InlineData(5000, 10)]
    public void ReportRangeAndNavigationAreBounded(int requested, int expected)
    {
        var size = ReportPager.Normalize(requested);
        Assert.Equal(expected, size);
        var count = size * 100 + 1;
        var pages = ReportPager.PageCount(count, size);
        var pager = new ReportPager("Index", pages, pages, count, size, []);
        Assert.Equal(count, pager.First);
        Assert.Equal(count, pager.Last);
        Assert.Equal(new[] { 1, 99, 100, 101 }, pager.Numbers());
    }
}
