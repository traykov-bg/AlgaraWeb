using System.Reflection;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Controllers;
using Algara.Web.Helpers;
using Algara.Web.Services.Shipping;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;

namespace Algara.UnitTests.Services;

public sealed class DeliveryTimingSettingsTests
{
    [Fact]
    public void HistoryShowsOnlyTheSavedTimingFields()
    {
        Assert.Equal("Променени срокове за изработка и доставка", AccessHistoryDisplay.ActionLabel("DeliveryTimingSaved"));
        var text = AccessHistoryDisplay.Snapshot("""
            {"ManufacturingDays":20,"TransportDays":5,"CourierDays":2,"PickupDays":1,
             "Saturday":true,"ClosedDates":"2027-03-03","Other":"ignored"}
            """);
        Assert.Contains("изработка 20", text);
        Assert.Contains("събота", text);
        Assert.Contains("2027-03-03", text);
        Assert.DoesNotContain("ignored", text);
    }

    private static DeliveryTimingForm Form() => new()
    {
        ExpectedVersion = "none", ManufacturingDays = 30,
        TransportDays = 5, CourierDays = 5, PickupDays = 1
    };

    [Fact]
    public void RequiresSettingsManagerAndProtectedSave()
    {
        var type = typeof(AdminDeliveryTimingController);
        Assert.Contains(PermissionCatalog.Settings.Manage,
            type.GetCustomAttributes<RequirePermissionAttribute>().SelectMany(a => a.Permissions));
        var post = type.GetMethod("Index", [typeof(DeliveryTimingForm)])!;
        Assert.NotNull(post.GetCustomAttribute<HttpPostAttribute>());
        Assert.NotNull(post.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData(" 2027-03-03, 2027-01-01\r\n2028-02-29", "2027-01-01,2027-03-03,2028-02-29")]
    public void DatesAreStoredInCanonicalOrder(string? dates, string expected)
    {
        var form = Form();
        form.ClosedDates = dates;
        form.PickupDays = 0;
        Assert.Null(DeliveryTimingSettingsService.Validate(form, out var saved));
        Assert.Equal(expected, saved);
    }

    [Theory]
    [InlineData("2027-02-29")]
    [InlineData("2027-03-03,2027-03-03")]
    [InlineData("01.02.2027")]
    [InlineData("2027-01-01,invalid")]
    public void InvalidOrRepeatedDatesAreRejected(string dates)
    {
        var form = Form();
        form.ClosedDates = dates;
        Assert.NotNull(DeliveryTimingSettingsService.Validate(form, out var saved));
        Assert.Empty(saved);
    }

    [Fact]
    public void Supports120DistinctDatesButNotMore()
    {
        var form = Form();
        var first = new DateOnly(2027, 1, 1);
        form.ClosedDates = string.Join(',', Enumerable.Range(0, 120)
            .Select(i => first.AddDays(i).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Null(DeliveryTimingSettingsService.Validate(form, out var saved));
        Assert.Equal(1319, saved.Length);
        form.ClosedDates += ",2028-01-01";
        Assert.NotNull(DeliveryTimingSettingsService.Validate(form, out _));
    }

    [Theory]
    [InlineData(0, 1, 1, 1)]
    [InlineData(181, 1, 1, 1)]
    [InlineData(1, 0, 1, 1)]
    [InlineData(1, 1, 0, 1)]
    [InlineData(1, 61, 1, 1)]
    [InlineData(1, 1, 61, 1)]
    [InlineData(1, 1, 1, -1)]
    [InlineData(1, 1, 1, 61)]
    public void InvalidDurationsCannotBeSaved(int manufacturing, int transport, int courier, int pickup)
    {
        var form = Form();
        form.ManufacturingDays = manufacturing;
        form.TransportDays = transport;
        form.CourierDays = courier;
        form.PickupDays = pickup;
        Assert.NotNull(DeliveryTimingSettingsService.Validate(form, out _));
    }
}
