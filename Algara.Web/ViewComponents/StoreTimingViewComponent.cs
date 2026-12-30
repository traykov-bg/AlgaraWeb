using Algara.Web.Localization;
using Algara.Web.Services.Cart;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Shipping;
using Algara.Web.Services.Shipping.Carriers;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace Algara.Web.ViewComponents;

public sealed class StoreTimingViewComponent(LeadTimes leadTimes, DeliveryQuoteService delivery,
    IStringLocalizer<CatalogResources> text) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync(CartSnapshot cart, IReadOnlyList<int>? couriers = null,
        bool requestSplit = false, bool allowOwnTransport = false)
    {
        if (!cart.CanQuote || cart.Lines.Any(l => l.IndividualManufacture)) return Content("");
        var ct = HttpContext.RequestAborted;
        var inCart = couriers == null;
        var options = new List<StoreTiming>();
        async Task AddAsync(DeliveryMethod method)
        {
            options.Add(StoreTiming.From(await leadTimes.EstimateAsync(cart, method, ct), text));
        }

        // Match the enabled services and parcel limits used by the checkout method picker.
        var available = couriers == null ? await delivery.OptionsAsync(cart, ct) : new DeliveryOptions(allowOwnTransport, [.. couriers]);
        if (available.AllowOwnTransport) await AddAsync(DeliveryMethod.OwnTransport);
        if (available.EnabledCouriers.Contains((int)CourierProvider.Speedy)) await AddAsync(DeliveryMethod.SpeedyOffice);
        else if (available.EnabledCouriers.Contains((int)CourierProvider.Econt)) await AddAsync(DeliveryMethod.EcontOffice);
        await AddAsync(DeliveryMethod.Pickup);
        return View((inCart, options, requestSplit));
    }
}
