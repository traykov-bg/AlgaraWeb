using Algara.Identity.Data;
using Algara.Web.Localization;
using Algara.Web.Services.Cart;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Shipping;
using Algara.Web.Services.Shipping.Carriers;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace Algara.Web.ViewComponents;

public sealed class StoreTimingViewComponent(LeadTimes leadTimes, IdentityDbContext identity,
    IStringLocalizer<CatalogResources> text) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync(CartSnapshot cart, IReadOnlyList<int>? couriers = null,
        bool requestSplit = false)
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
        if (DeliveryQuoteService.AllowsOwnTransport(cart))
            await AddAsync(DeliveryMethod.OwnTransport);
        else if (DeliveryQuoteService.TryBuildParcels(cart, out var parcels))
        {
            couriers ??= await identity.CourierConfigurations.AsNoTracking().Where(c => c.Enabled)
                .Select(c => c.Id).ToListAsync(ct);
            if (couriers.Contains((int)CourierProvider.Speedy)) await AddAsync(DeliveryMethod.SpeedyOffice);
            else if (parcels.Count == 1 && couriers.Contains((int)CourierProvider.Econt)) await AddAsync(DeliveryMethod.EcontOffice);
        }
        await AddAsync(DeliveryMethod.Pickup);
        return View((inCart, options, requestSplit));
    }
}
