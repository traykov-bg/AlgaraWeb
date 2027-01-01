using System.Security.Claims;
using Algara.Data.Data;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.Localization;
using Algara.Web.Services.Cart;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Email;
using Algara.Web.Services.Shipping;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace Algara.Web.Controllers;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class CheckoutController(CartService cart, CheckoutService checkout, CheckoutTokens tokens,
    DeliveryQuoteService delivery, ShopDbContext db, IdentityDbContext identity,
    IStringLocalizer<CheckoutResources> text, IStringLocalizer<ShippingResources> shipping,
    IStringLocalizer<CatalogResources> catalog) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var tariffId = await PolicyVersions.CurrentTariffIdAsync(identity, HttpContext.RequestAborted);
        var form = new CheckoutForm { Cart = await cart.GetAsync(), SubmissionToken = tokens.Issue(CheckoutService.SubmissionOwner(User), tariffId) };
        if (User.Identity?.IsAuthenticated == true)
        {
            var id = User.FindFirstValue(ClaimTypes.NameIdentifier);
            var user = await identity.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id);
            if (user != null)
            {
                form.FirstName = user.FirstName ?? ""; form.LastName = user.LastName ?? ""; form.Email = user.Email; form.Phone = user.PhoneNumber ?? "";
                await LoadSitesAsync(form, user.N);
            }
        }
        await LoadDeliveryOptionsAsync(form);
        return View(form);
    }

    [HttpPost, ValidateAntiForgeryToken, EnableRateLimiting("DeliveryQuotes")]
    public async Task<IActionResult> Quote(DeliveryQuoteForm form, string? submissionToken,
        [FromServices] IStringLocalizer<CartResources> cartText)
    {
        var ticket = tokens.Read(submissionToken, CheckoutService.SubmissionOwner(User));
        if (ticket == null) return BadRequest(new { error = text["Expired"].Value });
        if (!ModelState.IsValid) return BadRequest(new { error = text["InvalidDetails"].Value });
        var snapshot = await cart.GetAsync();
        var input = new CheckoutForm { Method = form.Method, City = form.City, SettlementCode = form.SettlementCode, PostalCode = form.PostalCode,
            Address = form.Address, OfficeCode = form.OfficeCode, SiteN = form.SiteN, Payment = form.Payment,
            TransportFallbackToken = form.Method == DeliveryMethod.OwnTransport ? form.TransportFallbackToken : null };
        var result = await checkout.PreviewAsync(snapshot, input, User, false, HttpContext.RequestAborted);
        var cartCashRestricted = CashPaymentLimit.Reached(snapshot.GoodsSubtotal);
        var cartStorePosAvailable = cartCashRestricted && result.Policy?.PickupPosEnabled == true;
        if (result.Quote == null || result.Policy is not { } policy || result.Fingerprint is not { } fingerprint ||
            result.Estimate is not { } estimate)
        {
            var key = result.ErrorKey ?? "InvalidCart";
            if (key == "Changed" && form.Payment == CheckoutPayment.StorePos && result.Policy != null)
                return Json(new { error = text[key].Value, cartCashRestricted, cartStorePosAvailable,
                    bankAvailable = result.Policy.BankAvailable });
            if (key is "CashOnDeliveryLimit" or "CashOnDeliveryLimitNoBank" or "CashPaymentLimit" or "CashPaymentLimitNoBank")
                return Json(new { error = shipping[key].Value, cashOnDeliveryLimit = true, cartCashRestricted, cartStorePosAvailable,
                    bankAvailable = result.Policy?.BankAvailable == true });
            return Json(new { error = text[key].ResourceNotFound ? shipping[key].Value : text[key].Value,
                transportFallbackToken = DeliveryQuoteService.Provider(form.Method).HasValue ? input.TransportFallbackToken : null });
        }
        var quote = result.Quote;
        var minimum = policy.Deposit(quote.Total);
        var timing = StoreTiming.From(estimate, catalog);
        return Json(new
        {
            isTest = quote.IsTest,
            cartCashRestricted, cartStorePosAvailable,
            token = policy.Available ? tokens.Quote(ticket, fingerprint) : null,
            payment = new
            {
                choice = input.Payment, percent = policy.Rate.ToString("0.##"),
                deposit = minimum > 0m ? minimum.ToString("N2") : null,
                rest = quote.Total > minimum ? (quote.Total - minimum).ToString("N2") : null,
                exempt = policy.Exempt, bankAvailable = policy.BankAvailable, receiptAvailable = policy.ReceiptAvailable,
                cashRestricted = policy.CashRestricted, storePosAvailable = policy.StorePosAvailable
            },
            goods = quote.GoodsAmount.ToString("N2"),
            delivery = quote.DeliveryAmount.ToString("N2"),
            total = quote.Total.ToString("N2"),
            beforeDiscount = snapshot.GoodsBeforeDiscount.ToString("N2"),
            discount = snapshot.Discount > 0 ? snapshot.Discount.ToString("N2") : null,
            itemCount = snapshot.ItemCount,
            timing,
            freeDelivery = quote.DeliveryAmount == 0,
            paymentNotice = text[minimum > 0m ? "DepositNotice" : "ReceiptNotice"].Value,
            lines = snapshot.Lines.Select(l => new
            {
                name = l.Name, variant = l.VariantName, quantity = l.Entry.Quantity,
                image = StorefrontLink.Resolve(l.ImageUrl, Request.PathBase),
                price = l.UnitPrice!.Value.ToString("N2"), total = l.LineTotal!.Value.ToString("N2"),
                availability = catalog["Availability" + l.Availability].Value,
                manufacture = l.ManufactureNotice(cartText),
                production = l.ManufactureQuantity > 0
                    ? StoreTiming.ProductionTime(catalog, estimate.Lines.First(e => e.ProductN == l.Entry.ProductN && e.VariantN == l.Entry.VariantN).ManufacturingDays)
                    : null
            }),
            address = quote.Office == null ? "" : quote.Office.Name + " — " + quote.Office.Address
        });
    }

    [HttpPost, ValidateAntiForgeryToken, EnableRateLimiting("DeliveryQuotes")]
    public async Task<IActionResult> Submit(CheckoutForm form)
    {
        if (form.Method != DeliveryMethod.OwnTransport) form.TransportFallbackToken = null;
        CheckoutResult result = ModelState.IsValid ? await checkout.SubmitAsync(form, User, HttpContext.RequestAborted) : new(ErrorKey: "InvalidDetails");
        form.Password = form.ConfirmPassword = null;
        ModelState.Remove(nameof(form.Password)); ModelState.Remove(nameof(form.ConfirmPassword));
        if (result.Order != null)
        {
            SetAccess(result.GuestSecret!);
            if (form.CreateAccount && result.Order.UserN.HasValue)
                TempData["RegistrationOrder"] = result.Order.N;
            var current = await cart.GetAsync();
            if (current.Lines.Count == result.Order.OrderItems.Count(i=>!i.IsService) && current.Lines.All(l => result.Order.OrderItems.Any(i =>
                !i.IsService && i.ProductN == l.Entry.ProductN && i.VariantN == l.Entry.VariantN && i.Quantity == l.Entry.Quantity))) cart.Clear();
            return RedirectToAction(nameof(Details), new { n = result.Order.N });
        }
        form.Cart = await cart.GetAsync();
        var user = await StaffAccessService.FindAuthenticatedUserAsync(identity, User, HttpContext.RequestAborted);
        if (user != null)
            await LoadSitesAsync(form, user.N);
        if (!form.Sites.Any(site => site.N == form.SiteN))
        {
            form.SiteN = null;
            ModelState.Remove(nameof(form.SiteN));
        }
        if (DeliveryQuoteService.IsOffice(form.Method) && form.Cart.CanQuote)
        {
            var offices = await delivery.OfficesAsync(form.Cart, form.Method, form.City, HttpContext.RequestAborted, form.SettlementCode);
            if (offices.Success) form.Offices = offices.Offices;
        }
        await LoadDeliveryOptionsAsync(form);
        form.ErrorKey = result.ErrorKey ?? "Retry";
        if (result.ErrorKey == "TermsChanged")
        {
            var tariffId = await PolicyVersions.CurrentTariffIdAsync(identity, HttpContext.RequestAborted);
            form.SubmissionToken = tokens.Issue(CheckoutService.SubmissionOwner(User), tariffId);
            ModelState.Remove(nameof(form.SubmissionToken));
        }
        form.QuoteToken = null; ModelState.Remove(nameof(form.QuoteToken));
        form.TermsAccepted = false; ModelState.Remove(nameof(form.TermsAccepted));
        return View("Index", form);
    }

    [HttpGet, ActionName(nameof(Submit))]
    public IActionResult SubmitPage() => RedirectToAction(nameof(Index));

    [HttpGet]
    public IActionResult Access()
    {
        Response.Headers["Referrer-Policy"] = "no-referrer";
        return View(false);
    }

    [HttpPost, ValidateAntiForgeryToken, EnableRateLimiting("AccountEmail")]
    public async Task<IActionResult> Access(string? token)
    {
        Response.Headers["Referrer-Policy"] = "no-referrer";
        if (!AccountEmailRules.TryParse(token, out var id, out var secret)) return InvalidOrderLink();
        var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.SubmissionId == id);
        if (order?.GuestTokenHash == null || !AccountEmailRules.MatchesHash(secret, order.GuestTokenHash)) return InvalidOrderLink();
        SetAccess(token!);
        return RedirectToAction(nameof(Details), new { n = order.N });
    }

    private IActionResult InvalidOrderLink()
    {
        Response.StatusCode = StatusCodes.Status404NotFound;
        ModelState.Clear();
        return View(nameof(Access), true);
    }

    [HttpGet]
    public async Task<IActionResult> Details(int n)
    {
        Response.Headers["Referrer-Policy"] = "no-referrer";
        var order = await db.Orders.AsNoTracking().Include(o => o.OrderItems).SingleOrDefaultAsync(o => o.N == n);
        if (order == null) return NotFound();
        var owner = CheckoutService.Owner(User);
        var isOwner = owner != "guest" && order.UserN != null && await identity.Users.AnyAsync(u => u.N == order.UserN && u.Id == owner);
        var allowed = isOwner;
        if (!allowed && order.SubmissionId != null && AccountEmailRules.TryParse(Request.Cookies["AlgaraOrder_" + order.SubmissionId.Value.ToString("N")], out var id, out var secret))
            allowed = id == order.SubmissionId && order.GuestTokenHash != null && AccountEmailRules.MatchesHash(secret, order.GuestTokenHash);
        if (!allowed && order.PartnerN.HasValue)
        {
            var ct = HttpContext.RequestAborted;
            var user = await StaffAccessService.FindAuthenticatedUserAsync(identity, User, ct);
            if (user != null && !await CustomerOrderAccess.IsStaffAsync(identity, user.N, ct) &&
                await CustomerOrderAccess.OrdersForDetails(db, user.N, canUseSiteMemberships: true).AnyAsync(o => o.N == n, ct))
                return RedirectToAction(nameof(AccountController.OrderDetails), "Account", new { n });
        }
        if (!allowed) return NotFound();

        var model = await ReceivedOrderViewModel.CreateAsync(db, order, Request.PathBase, HttpContext.RequestAborted);
        if (isOwner)
            model.Account = Equals(TempData["LinkedOrder"], n) ? ReceiptAccountState.Linked : ReceiptAccountState.Owner;
        else if (owner == "guest")
            model.Account = !order.UserN.HasValue ? ReceiptAccountState.Guest :
                Equals(TempData["RegistrationOrder"], n) ? ReceiptAccountState.ConfirmEmail : ReceiptAccountState.SignIn;
        else if (await GuestOrderLinkService.EligibleOwnerAsync(db, identity, order, User, HttpContext.RequestAborted) != null)
            model.Account = ReceiptAccountState.CanLink;
        return View(model);
    }

    [HttpPost, ValidateAntiForgeryToken, Microsoft.AspNetCore.Authorization.Authorize]
    public async Task<IActionResult> Link(int n, [FromServices] GuestOrderLinkService linking)
    {
        var submission = await db.Orders.Where(o => o.N == n).Select(o => o.SubmissionId).SingleOrDefaultAsync();
        if (submission == null || !await linking.LinkAsync(n, Request.Cookies["AlgaraOrder_" + submission.Value.ToString("N")], User, HttpContext.RequestAborted)) return NotFound();
        TempData["LinkedOrder"] = n;
        return RedirectToAction(nameof(Details), null, new { n }, "rxAccount");
    }

    private async Task LoadDeliveryOptionsAsync(CheckoutForm form)
    {
        var options = await delivery.OptionsAsync(form.Cart, HttpContext.RequestAborted, form.SettlementCode, form.TransportFallbackToken);
        form.CanOfferFallback = options.CanOfferFallback;
        if (!options.CanOfferFallback || !options.AllowOwnTransport) form.TransportFallbackToken = null;
        form.EnabledCouriers = options.EnabledCouriers;
        form.AllowOwnTransport = options.AllowOwnTransport;
        form.EcontSandbox = options.EcontSandbox;
        // The discounted goods alone can rule out cash before any destination or tariff is known.
        if (form.Cart.CanQuote && CashPaymentLimit.Reached(form.Cart.GoodsSubtotal))
            form.InitialPaymentPolicy = (await CheckoutPayment.PolicyAsync(db, form.Cart, form.Method, null, HttpContext.RequestAborted))
                .ForTotal(form.Cart.GoodsSubtotal);
    }

    private async Task LoadSitesAsync(CheckoutForm form, int userN)
    {
        var ct = HttpContext.RequestAborted;
        if (!await CustomerOrderAccess.IsStaffAsync(identity, userN, ct))
            form.Sites = await CustomerOrderAccess.SitesAsync(db, userN, ct);
    }

    private void SetAccess(string secret)
    {
        AccountEmailRules.TryParse(secret, out var id, out _);
        Response.Cookies.Append("AlgaraOrder_" + id.ToString("N"), secret, new CookieOptions { HttpOnly = true, Secure = Request.IsHttps,
            SameSite = SameSiteMode.Lax, Path = "/Checkout", MaxAge = TimeSpan.FromDays(30), IsEssential = true });
    }
}
