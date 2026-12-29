using Algara.Web.Localization;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Shipping;
using Microsoft.Extensions.Localization;

namespace Algara.Web.ViewModels;

// Only customer-facing, localized values cross the quote boundary. Keep the saved calendar private.
public sealed record StoreTiming(string Mode, string Method, string Heading, string Total,
    string Production, string Transport, string Description, string SplitLabel, string First,
    string FirstDuration, string Second, string SecondDuration, string SplitNote, bool CanRequestSplit)
{
    public static string Days(IStringLocalizer<CatalogResources> text, int days) =>
        days switch
        {
            0 => text["TimingImmediate"].Value,
            1 => text["TimingSingle"].Value,
            _ => text["TimingMultiple", days].Value
        };

    public static string ProductionTime(IStringLocalizer<CatalogResources> text, int days) =>
        text["TimingProduction", Days(text, days)].Value;

    public static StoreTiming From(LeadEstimate estimate, IStringLocalizer<CatalogResources> text)
    {
        string MethodName(DeliveryMethod value) => text[value switch
        {
            DeliveryMethod.Pickup => "DeliveryPickupTitle",
            DeliveryMethod.OwnTransport => "DeliveryOwnTransportTitle",
            _ => "DeliveryCourier"
        }].Value;

        var method = estimate.Method;
        var pickup = method == DeliveryMethod.Pickup;
        var make = estimate.ManufacturingDays;
        var total = estimate.TotalDays;
        var split = estimate.CanSplit;
        var ready = estimate.ReadyQuantity;
        var remaining = estimate.Lines.Sum(l => l.Quantity) - ready;
        var several = estimate.Lines.Count(l => l.ManufacturingDays > 0) > 1;
        var mode = pickup ? "0" : method == DeliveryMethod.OwnTransport ? "1" : "courier";
        return new(mode, MethodName(method), text[pickup ? "TimingPickup" : "TimingDelivery"].Value,
            Days(text, total),
            make > 0 ? ProductionTime(text, make) : "",
            make > 0 && estimate.DeliveryDays > 0
                ? text[pickup ? "TimingPrep" : "TimingShipping", Days(text, estimate.DeliveryDays)].Value : "",
            several ? text["TimingParallel"].Value : split ? text["TimingWait"].Value : "",
            split ? text[estimate.EarlyDays < total ? "TimingEarlier" : "TimingSeparate"].Value : "",
            split ? text["TimingReady", ready, MethodName(estimate.EarlyMethod)].Value : "",
            split ? Days(text, estimate.EarlyDays) : "",
            split ? text["TimingLater", remaining, MethodName(estimate.LaterMethod)].Value : "",
            split ? Days(text, estimate.LaterDays) : "",
            split ? text[pickup ? "TimingSplitPickup" : "TimingSplitShipping"].Value : "", split);
    }
}
