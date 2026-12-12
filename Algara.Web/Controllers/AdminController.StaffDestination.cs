using Algara.Web.Authorization;
using Algara.Web.Services.Cart;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Shipping;
using Algara.Web.Services.Shipping.Carriers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Algara.Web.Controllers;

public partial class AdminController
{
    // Staff may have changed products or quantities without changing their storefront cart.
    private async Task<CartSnapshot?> StaffCourierCartAsync(List<CartEntry> lines, DeliveryMethod method, StaffOrderService orders)
    {
        if (!ModelState.IsValid || !DeliveryQuoteService.IsOffice(method) ||
            lines.Count is 0 or > CartService.MaxLines) return null;

        var cart = await orders.ReadCartAsync(lines);
        if (!DeliveryQuoteService.TryBuildParcels(cart, out var parcels)) return null;
        if (DeliveryQuoteService.Provider(method) == CourierProvider.Econt && parcels.Count != 1) return null;
        return cart;
    }

    [HttpPost("/Checkout/Staff/Cities"), ValidateAntiForgeryToken, EnableRateLimiting("StaffCourierDirectory")]
    [RequirePermission("Orders.View", "Orders.Create", "Partners.View")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> StaffCities([FromForm] List<CartEntry> lines, DeliveryMethod method,
        [FromServices] StaffOrderService orders, [FromServices] DeliveryQuoteService delivery)
    {
        var cart = await StaffCourierCartAsync(lines, method, orders);
        if (cart == null) return BadRequest();
        var result = await delivery.CitiesAsync(cart, method, HttpContext.RequestAborted);
        if (!result.Success) return StatusCode(503);
        return Json(result.Offices.Select(o => o.City).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x));
    }

    [HttpPost("/Checkout/Staff/Offices"), ValidateAntiForgeryToken, EnableRateLimiting("StaffCourierDirectory")]
    [RequirePermission("Orders.View", "Orders.Create", "Partners.View")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> StaffOffices([FromForm] List<CartEntry> lines, DeliveryMethod method, string? city,
        [FromServices] StaffOrderService orders, [FromServices] DeliveryQuoteService delivery)
    {
        var cart = await StaffCourierCartAsync(lines, method, orders);
        if (cart == null) return BadRequest();
        var result = await delivery.OfficesAsync(cart, method, city, HttpContext.RequestAborted);
        if (result.Success) return Json(new { offices = result.Offices });
        return Json(new
        {
            errorKey = result.ErrorCode switch
            {
                CourierErrorCode.NotConfigured => "OfficeLookupUnavailable",
                CourierErrorCode.InvalidDestination => "InvalidOfficeCity",
                CourierErrorCode.Rejected => "OfficeLookupRejected",
                CourierErrorCode.InvalidResponse => "OfficeLookupInvalidResponse",
                _ => "OfficeLookupFailed"
            }
        });
    }
}
