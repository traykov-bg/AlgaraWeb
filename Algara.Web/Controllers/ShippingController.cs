using Algara.Web.Services.Cart;
using Algara.Web.Services.Shipping;
using Algara.Web.Services.Shipping.Carriers;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Algara.Web.Controllers;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ShippingController(CartService cart, DeliveryQuoteService quotes, ISettlementDirectory directory) : Controller
{
    [HttpGet]
    public IActionResult Index() => RedirectToAction(nameof(CheckoutController.Index), "Checkout");

    // A language switch after a POST result follows its current URL with GET.
    // Return to the blank preview without repeating external calls or carrying address data.
    [HttpGet, ActionName(nameof(Calculate))]
    public IActionResult CalculatePage() => RedirectToAction(nameof(Index));

    [HttpGet, ActionName(nameof(Offices))]
    public IActionResult OfficesPage() => RedirectToAction(nameof(Index));

    [HttpGet]
    public async Task<IActionResult> Settlements(string? term, CancellationToken ct = default) =>
        Json((await directory.SearchAsync(term, ct)).Select(s => new
        {
            s.Code, s.Name, s.Type, s.Municipality, s.Region, s.Label, s.PostalCode
        }));

    [HttpPost, ValidateAntiForgeryToken, EnableRateLimiting("DeliveryQuotes")]
    public IActionResult Calculate(DeliveryQuoteForm form) => Index();

    [HttpPost, ValidateAntiForgeryToken, EnableRateLimiting("DeliveryQuotes")]
    public async Task<IActionResult> Offices(DeliveryQuoteForm form, bool json = false)
    {
        form.Quote = null;
        form.Offices = [];
        form.ErrorKey = null;
        form.OfficeCode = null;
        // This request needs a city only; hidden address fields and the previous
        // office selection must not prevent loading a fresh list of offices.
        ModelState.Remove(nameof(form.OfficeCode));
        ModelState.Remove(nameof(form.PostalCode));
        ModelState.Remove(nameof(form.Address));
        form.Cart = await cart.GetAsync();
        if (!form.Cart.CanQuote) form.ErrorKey = "InvalidCart";
        else if (!Enum.IsDefined(form.Method) || !DeliveryQuoteService.IsOffice(form.Method)) form.ErrorKey = "InvalidMethod";
        else if (!DeliveryQuoteService.AllowsCourier(form.Cart)) form.ErrorKey = "CourierNotAllowed";
        else if (!ModelState.IsValid) form.ErrorKey = "InvalidOfficeCity";
        else
        {
            var result = await quotes.OfficesAsync(form.Cart, form.Method, form.City, HttpContext.RequestAborted, form.SettlementCode);
            form.Offices = result.Success ? result.Offices : [];
            form.ErrorKey = result.Success
                ? result.Offices.Count == 0 ? "NoOffices" : null
                : result.ErrorCode switch
                {
                    CourierErrorCode.NotConfigured => "OfficeLookupUnavailable",
                    CourierErrorCode.InvalidDestination => "InvalidOfficeCity",
                    CourierErrorCode.Rejected => "OfficeLookupRejected",
                    CourierErrorCode.InvalidResponse => "OfficeLookupInvalidResponse",
                    _ => "OfficeLookupFailed"
                };
        }
        return Json(new { offices = form.Offices, errorKey = form.ErrorKey });
    }
}
