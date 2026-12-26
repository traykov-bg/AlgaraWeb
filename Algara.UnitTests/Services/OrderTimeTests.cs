using System.Globalization;
using Algara.Web.Services;

namespace Algara.UnitTests.Services;

public sealed class OrderTimeTests
{
    [Theory]
    [InlineData(2026, 12, 31, 22, "01.01.2027 00:15")]
    [InlineData(2026, 7, 31, 21, "01.08.2026 00:15")]
    [InlineData(2026, 3, 29, 0, "29.03.2026 02:15")]
    [InlineData(2026, 3, 29, 1, "29.03.2026 04:15")]
    public void AdminOrderAndEarliestDeliveryDateUseTheSameLocalDay(
        int year, int month, int day, int hour, string expected)
    {
        var utc = new DateTime(year, month, day, hour, 15, 0, DateTimeKind.Utc);
        var local = OrderTime.InSofia(utc);
        Assert.Equal(expected, local.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture));
        Assert.Equal(OrderTime.Day(utc), DateOnly.FromDateTime(local));
        Assert.Equal(local, OrderTime.InSofia(DateTime.SpecifyKind(utc, DateTimeKind.Unspecified)));
    }

    [Theory]
    [InlineData(3, 29, 23)]
    [InlineData(10, 25, 25)]
    public void WarehouseCutoverStartsAtSofiaMidnightEvenOnShortAndLongDays(int month, int day, int hours)
    {
        var firstDay = new DateOnly(2026, month, day);
        var start = OrderTime.StartUtc(firstDay);
        Assert.Equal(DateTimeKind.Utc, start.Kind);
        Assert.Equal(firstDay.AddDays(-1), OrderTime.Day(start.AddTicks(-1)));
        Assert.Equal(firstDay, OrderTime.Day(start));
        Assert.Equal(TimeSpan.FromHours(hours), OrderTime.StartUtc(firstDay.AddDays(1)) - start);
    }
}
