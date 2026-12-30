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
        if (DeliveryQuoteService.Provider(method) is not { } provider || !CourierGateway.SupportsParcelCount(provider, parcels.Count)) return null;
        return cart;
    }

    [HttpPost("/Checkout/Staff/Offices"), ValidateAntiForgeryToken, EnableRateLimiting("StaffCourierDirectory")]
    [RequirePermission("Orders.View", "Orders.Create", "Partners.View")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> StaffOffices([FromForm] List<CartEntry> lines, DeliveryMethod method, string? city, string? settlementCode,
        [FromServices] StaffOrderService orders, [FromServices] DeliveryQuoteService delivery)
    {
        var cart = await StaffCourierCartAsync(lines, method, orders);
        if (cart == null) return BadRequest();
        var result = await delivery.OfficesAsync(cart, method, city, HttpContext.RequestAborted, settlementCode);
        if (result.Success) return Json(new { offices = result.Offices, errorKey = result.Offices.Count == 0 ? "NoOffices" : null });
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
