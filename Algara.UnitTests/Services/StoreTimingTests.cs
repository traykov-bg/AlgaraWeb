using System.Globalization;
using System.Text.Json;
using Algara.Web.Localization;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Shipping;
using Algara.Web.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Xunit;

namespace Algara.UnitTests.Services;

public sealed class StoreTimingTests
{
    [Theory]
    [InlineData("bg", "до 35 работни дни", "до 1 работен ден", "в същия ден", "С куриер", "Транспорт от Алгара")]
    [InlineData("en", "within 35 working days", "within 1 working day", "the same day", "Courier", "Algara delivery")]
    public void ShowTheLongestProductionAndSeparateTransportForEachParcel(string culture, string total,
        string single, string sameDay, string courier, string transport)
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            using var provider = new ServiceCollection().AddLogging()
                .AddLocalization(o => o.ResourcesPath = "Resources").BuildServiceProvider();
            var text = provider.GetRequiredService<IStringLocalizer<CatalogResources>>();
            var calendar = new LeadCalendar(30, 5, 1, 0, false, [new DateOnly(2027, 3, 3)]);
            var estimate = new LeadEstimate(calendar, DeliveryMethod.OwnTransport,
                [new(0, 7, null, 4, 3, 15, true), new(0, 8, 24, 1, 0, 30, false)], null, null, null, null);
            var result = StoreTiming.From(estimate, text);
            Assert.Equal(total, result.Total);
            Assert.Contains("30", result.Production);
            Assert.Contains("5", result.Transport);
            Assert.Contains("3", result.First);
            Assert.Contains(courier, result.First);
            Assert.Equal(single, result.FirstDuration);
            Assert.Contains("2", result.Second);
            Assert.Contains(transport, result.Second);
            Assert.Equal(total, result.SecondDuration);
            var splitText = provider.GetRequiredService<IStringLocalizer<SplitRequestResources>>();
            var request = splitText["Request"].Value;
            var checkout = provider.GetRequiredService<IStringLocalizer<CheckoutResources>>();
            Assert.False(new CheckoutForm().RequestSplit);
            Assert.True(result.CanRequestSplit);
            Assert.False(checkout["SplitRequestHelp"].ResourceNotFound);
            Assert.False(checkout["ReviewSplitRequest"].ResourceNotFound);
            Assert.Contains(checkout["SplitRequestLabel"].Value, text["TimingPreviewOnly"].Value);
            Assert.Contains(checkout["SplitRequestLabel"].Value, text["DeliveryMixedOrder"].Value);
            var pendingHint = text["TimingPendingSplit", result.SplitLabel].Value;
            Assert.Contains(result.SplitLabel, pendingHint);
            Assert.Contains(request, pendingHint);
            var json = JsonSerializer.Serialize(result, JsonSerializerOptions.Web);
            Assert.DoesNotContain("2027", json);
            Assert.DoesNotContain("calendar", json);
            Assert.DoesNotContain("variantN", json);

            var pickup = StoreTiming.From(estimate with
            {
                Method = DeliveryMethod.Pickup,
                Lines = [new(0, 7, null, 3, 3, 15, true)]
            }, text);
            Assert.Equal(sameDay, pickup.Total);
            Assert.False(pickup.CanRequestSplit);
            Assert.Empty(pickup.SplitLabel);
            Assert.Empty(pickup.Production);
            Assert.Empty(pickup.First);
            Assert.Empty(pickup.Second);
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }
}
