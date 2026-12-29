using Algara.Web.Services.Checkout;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Algara.Web.Controllers;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class OrderSplitRequestController(OrderSplitRequests requests) : Controller
{
    // Guest access cookies are scoped to /Checkout. No secret is passed in the form or URL.
    [HttpPost("Checkout/SplitRequest"), ValidateAntiForgeryToken, EnableRateLimiting("Inquiries")]
    public async Task<IActionResult> Change([FromForm] int n, [FromForm] string? version, [FromForm] string? command,
        [FromForm] bool fromProfile, CancellationToken ct)
    {
        Response.Headers["Referrer-Policy"] = "no-referrer";
        if (!ModelState.IsValid) return NotFound();
        var result = await requests.ChangeAsync(n, version, command, User, Request.Cookies, ct);
        if (result == SplitRequestResult.Denied) return NotFound();
        if (result == SplitRequestResult.Stale) TempData["SplitRequestStale"] = n;
        else if (command == "withdraw") TempData["SplitRequestWithdrawn"] = n;
        return fromProfile && User.Identity?.IsAuthenticated == true
            ? RedirectToAction(nameof(AccountController.OrderDetails), "Account", new { n }, "split-request")
            : RedirectToAction(nameof(CheckoutController.Details), "Checkout", new { n }, "split-request");
    }
}
