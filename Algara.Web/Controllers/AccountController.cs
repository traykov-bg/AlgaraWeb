using Algara.Data.Models;
using Algara.Data.Data;
using Algara.Identity.Data;
using Algara.Identity.Models;
using Algara.Identity.Services;
using Algara.Identity.Authorization;
using Algara.Web.ViewModels;
using Algara.Web.Localization;
using Algara.Web.Services.Email;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.ExternalLogin;
using Algara.Web.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.RateLimiting;
using System.Security.Claims;

namespace Algara.Web.Controllers
{
    public class AccountController : Controller
    {
        private readonly IUserService _userService;
        private readonly IdentityDbContext _identityDb;
        private readonly ShopDbContext _shopDb;
        private readonly IAccountEmailService _accountEmail;
        private readonly ICustomerManagementService _customerManagement;
        private readonly IExternalLoginProtocol _externalLogin;

        public AccountController(
            IUserService userService,
            IdentityDbContext identityDb,
            ShopDbContext shopDb,
            IAccountEmailService accountEmail,
            ICustomerManagementService customerManagement,
            IExternalLoginProtocol externalLogin)
        {
            _userService = userService;
            _identityDb = identityDb;
            _shopDb = shopDb;
            _accountEmail = accountEmail;
            _customerManagement = customerManagement;
            _externalLogin = externalLogin;
        }

        [HttpGet]
        public IActionResult Register()
        {
            if (User.Identity?.IsAuthenticated == true)
            {
                return RedirectToAction("Index", "Home");
            }

            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("AccountEmail")]
        public async Task<IActionResult> Register(RegisterViewModel model)
        {
            var tariffId = await PolicyVersions.CurrentTariffIdAsync(_identityDb, HttpContext.RequestAborted);
            model.CheckRevision(ModelState, tariffId);
            if (!ModelState.IsValid)
            {
                ClearRegistrationPasswords(model);
                return View(model);
            }

            var data = new RegistrationData
            {
                Email = model.Email,
                Password = model.Password,
                FirstName = model.FirstName.Trim(),
                LastName = model.LastName.Trim(),
                PhoneNumber = model.PhoneNumber,
                MarketingConsent = model.MarketingConsent,
                TermsAccepted = model.TermsAccepted,
                ReturnTariffId = tariffId,
                IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
                UserAgent = Request.Headers.UserAgent.ToString()
            };

            var result = await _accountEmail.RegisterAsync(data, HttpContext.RequestAborted);
            ClearRegistrationPasswords(model);
            if (!result.Success)
            {
                if (result.UpdatedTariffId is int updated) model.CheckRevision(ModelState, updated);
                else ModelState.AddModelError(string.Empty, result.Error ?? AccessResources.Get("RegistrationFailed"));
                return View(model);
            }

            return RedirectToAction(nameof(AccountEmailController.RegistrationPending), "AccountEmail");
        }

        [HttpGet]
        public IActionResult Login(string? returnUrl = null)
        {
            if (User.Identity?.IsAuthenticated == true)
            {
                return RedirectToLocal(returnUrl);
            }

            ViewBag.ReturnUrl = returnUrl;
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Login(LoginViewModel model, string? returnUrl = null)
        {
            bool isAjax = Request.Headers["X-Requested-With"] == "XMLHttpRequest";

            if (!ModelState.IsValid)
                return LoginFailure(model, returnUrl, isAjax);

            var user = await _userService.GetUserByUsernameAsync(model.Email);
            if (user == null)
            {
                ModelState.AddModelError(string.Empty, AccessResources.Get("InvalidLogin"));
                return LoginFailure(model, returnUrl, isAjax);
            }

            if (user.LockoutUntil.HasValue && user.LockoutUntil.Value > DateTime.Now)
            {
                ModelState.AddModelError("", string.Format(AccessResources.Get("Locked"), user.LockoutUntil.Value.ToLocalTime()));
                return LoginFailure(model, returnUrl, isAjax);
            }

            if (user.IsActive && user.RequireEmailConfirmation && !user.EmailConfirmed &&
                await _userService.VerifyPasswordAsync(model.Email, model.Password))
            {
                ModelState.AddModelError(string.Empty, AccessResources.Get("Unconfirmed"));
                return LoginFailure(model, returnUrl, isAjax);
            }

            if (!await _userService.ValidateUserAsync(model.Email, model.Password))
            {
                ModelState.AddModelError(string.Empty, AccessResources.Get("InvalidLogin"));
                return LoginFailure(model, returnUrl, isAjax);
            }

            try
            {
                await _userService.SignInAsync(HttpContext, user, model.RememberMe, model.TimeZoneOffset);
            }
            catch (InvalidOperationException)
            {
                ModelState.AddModelError(string.Empty, AccessResources.Get("AccessChanged"));
                return LoginFailure(model, returnUrl, isAjax);
            }

            if (isAjax)
            {
                var target = !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)
                    ? returnUrl
                    : Url.Action("Index", "Home");
                return Json(new { success = true, redirectUrl = target });
            }

            return RedirectToLocal(returnUrl);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Logout()
        {
            await _userService.SignOutAsync(HttpContext);
            return RedirectToAction("Index", "Home");
        }

        [Authorize]
        [HttpGet]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> Profile(string? tab = null, string? orderScope = null, int orderPage = 1,
            string? orderSearch = null, string? orderFilter = null)
        {
            Response.Headers["Referrer-Policy"] = "no-referrer";
            var user = await GetCurrentUserAsync();
            if (user == null)
            {
                await _userService.SignOutAsync(HttpContext);
                return RedirectToAction(nameof(Login));
            }

            var query = new ProfileOrderQuery(orderSearch, orderFilter, orderPage);
            if (Request.Headers["X-Profile-Orders"] == "1" && NormalizeProfileTab(tab) == "current")
            {
                var model = new ProfileViewModel();
                await PopulateOrdersAsync(model, user.N, orderScope, query);
                return PartialView("_ProfileOrders", model);
            }
            return View(await BuildProfileViewModelAsync(user, activeTab: tab, orderScope: orderScope, orderQuery: query));
        }

        [Authorize]
        [HttpGet]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> OrderDetails(int n, string? orderScope = null, int orderPage = 1,
            string? orderSearch = null, string? orderFilter = null)
        {
            Response.Headers["Referrer-Policy"] = "no-referrer";
            var user = await GetCurrentUserAsync();
            if (user == null)
                return RedirectToAction(nameof(Login));

            var ct = HttpContext.RequestAborted;
            var canUseSiteMemberships = await CanUseSiteMembershipsAsync(user.N);
            var order = await CustomerOrderAccess.OrdersForDetails(_shopDb, user.N, canUseSiteMemberships)
                .Include(o => o.OrderItems).ThenInclude(item => item.Product)
                .SingleOrDefaultAsync(o => o.N == n, ct);
            if (order == null)
                return NotFound();

            var shared = order.UserN != user.N;
            var query = new ProfileOrderQuery(orderSearch, orderFilter, orderPage);
            var siteName = order.PartnerN == null ? null : await _shopDb.Partners
                .Where(p => p.N == order.PartnerN && p.CompanyPartnerN != null)
                .Select(p => p.SiteName).FirstOrDefaultAsync(ct);
            var images = await ProfileOrderQuery.ImagesAsync(_shopDb, order.OrderItems.Where(i => !i.IsService)
                .Select(i => (i.ProductN, i.VariantN)), Request.PathBase, ct);
            var inquiryN = shared || order.InquiryN == null ? null : await _shopDb.Set<FurnitureInquiry>()
                .Where(q => q.N == order.InquiryN && q.CustomerId == user.Id)
                .Select(q => (int?)q.N).SingleOrDefaultAsync(ct);
            var offer = shared || order.InquiryOfferN == null || order.InquiryN == null ? null
                : await _shopDb.Set<InquiryOffer>().Where(o => o.N == order.InquiryOfferN && o.InquiryN == order.InquiryN)
                    .Select(o => new { o.Terms, o.Description }).SingleOrDefaultAsync(ct);
            var payment = shared ? null : await CustomerPaymentSummary.LoadAsync(_shopDb, order, ct);
            return View(new ProfileOrderDetailViewModel
            {
                DisplayName = ProfileDisplayName(user),
                LoginEmail = user.Email,
                Order = shared ? ProfileOrderQuery.SharedDetails(order) : order,
                Payment = payment,
                Expiry = shared ? null : await CustomerExpiryNotice.LoadAsync(_shopDb, order, payment, ct),
                Documents = await new CustomerDocumentAccess(_shopDb, user.N, canUseSiteMemberships)
                    .LinksAsync([order.N], ct),
                IsShared = shared,
                SiteName = siteName,
                Images = images,
                InquiryN = inquiryN,
                OfferTerms = offer?.Terms,
                OfferDescription = offer?.Description,
                OrderScope = orderScope == "sites" ? "sites" :
                    int.TryParse(orderScope, out var siteN) && siteN > 0 ? siteN.ToString(System.Globalization.CultureInfo.InvariantCulture) : "mine",
                OrderSearch = query.Search,
                OrderFilter = query.Filter,
                OrderPage = query.RequestedPage,
                StatusLabel = StatusLabel(order.Status),
                StatusCssClass = StatusCssClass(order.Status)
            });
        }

        [Authorize]
        [HttpGet("account/documents/receipts/{n:int}")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> Receipt(int n, bool print = false)
        {
            var ct = HttpContext.RequestAborted;
            if (n <= 0 || await DocumentAccessAsync(ct) is not { } access ||
                await access.ReceiptAsync(n, ct) is not { } receipt) return NotFound();
            return View("Document", new ProfileDocumentPage(n, print, Receipt: receipt));
        }

        [Authorize]
        [HttpGet("account/documents/invoices/{n:int}")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> Invoice(int n, bool print = false)
        {
            var ct = HttpContext.RequestAborted;
            if (n <= 0 || await DocumentAccessAsync(ct) is not { } access ||
                await access.InvoiceAsync(n, ct) is not { } invoice) return NotFound();
            return View("Document", new ProfileDocumentPage(n, print, Invoice: invoice));
        }

        private async Task<CustomerDocumentAccess?> DocumentAccessAsync(CancellationToken ct)
        {
            Response.Headers["Referrer-Policy"] = "no-referrer";
            var user = await StaffAccessService.FindAuthenticatedUserAsync(_identityDb, User, ct);
            return user == null ? null : new CustomerDocumentAccess(_shopDb, user.N,
                !await CustomerOrderAccess.IsStaffAsync(_identityDb, user.N, ct));
        }

        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateProfile([Bind(Prefix = "Details")] ProfileDetailsViewModel details)
        {
            var user = await GetCurrentUserAsync();
            if (user == null)
                return RedirectToAction(nameof(Login));

            // Login email changes have a separate, verified flow.
            ModelState.Remove("Details.Email");
            details.Email = user.Email;
            if (!ModelState.IsValid)
                return View("Profile", await BuildProfileViewModelAsync(user, details: details, activeTab: "details"));

            var result = await _customerManagement.EditOwnProfileAsync(User, new CustomerProfileUpdate
            {
                ExpectedAccountVersion = details.ExpectedVersion,
                FirstName = details.FirstName,
                LastName = details.LastName,
                PhoneNumber = details.PhoneNumber
            }, HttpContext.RequestAborted);
            if (!result.Success)
            {
                ModelState.AddModelError(string.Empty, ProfileSettingsResources.Get(
                    result.Error ?? "Профилът не е обновен. Презаредете страницата и опитайте отново."));
                return View("Profile", await BuildProfileViewModelAsync(user, details: details, activeTab: "details"));
            }
            TempData["ProfileStatus"] = "Профилът е обновен.";
            return RedirectToAction(nameof(Profile), new { tab = "details" });
        }

        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveAddress([Bind(Prefix = "Address")] AddressFormViewModel address)
        {
            var user = await GetCurrentUserAsync();
            if (user == null)
                return RedirectToAction(nameof(Login));

            if (!ModelState.IsValid)
                return View("Profile", await BuildProfileViewModelAsync(user, address: address, activeTab: "addresses", showAddressModal: true));

            var result = await _customerManagement.SaveOwnAddressAsync(User, new CustomerAddressUpdate
            {
                N = address.N,
                ExpectedAccountVersion = address.ExpectedAccountVersion,
                ExpectedAddressesVersion = address.ExpectedVersion,
                FirstName = address.FirstName,
                LastName = address.LastName,
                PhoneNumber = address.PhoneNumber,
                Email = address.Email,
                AddressLine1 = address.AddressLine1,
                AddressLine2 = address.AddressLine2,
                City = address.City,
                PostalCode = address.PostalCode,
                Country = address.Country,
                IsDefault = address.IsDefault
            }, HttpContext.RequestAborted);
            if (!result.Success)
            {
                ModelState.AddModelError(string.Empty, ProfileSettingsResources.Get(
                    result.Error ?? "Адресът не е записан. Презаредете страницата и опитайте отново."));
                return View("Profile", await BuildProfileViewModelAsync(user, address: address, activeTab: "addresses", showAddressModal: true));
            }
            TempData["ProfileStatus"] = address.N.HasValue ? "Адресът е обновен." : "Адресът е добавен.";
            return RedirectToAction(nameof(Profile), new { tab = "addresses" });
        }

        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SetDefaultAddress(int n, string? expectedVersion, string? expectedAccountVersion)
        {
            if (await GetCurrentUserAsync() == null)
                return RedirectToAction(nameof(Login));

            var result = await _customerManagement.SetDefaultOwnAddressAsync(User, new CustomerAddressAction
            {
                AddressN = n,
                ExpectedAccountVersion = expectedAccountVersion,
                ExpectedAddressesVersion = expectedVersion
            }, HttpContext.RequestAborted);
            if (result.Success)
                TempData["ProfileStatus"] = "Основният адрес е променен.";
            else
                TempData["ProfileError"] = result.Error is null ? "Основният адрес не е променен. Презаредете страницата и опитайте отново."
                    : ProfileSettingsResources.Get(result.Error);
            return RedirectToAction(nameof(Profile), new { tab = "addresses" });
        }

        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteAddress(int n, string? expectedVersion, string? expectedAccountVersion)
        {
            var user = await GetCurrentUserAsync();
            if (user == null)
                return RedirectToAction(nameof(Login));

            var result = await _customerManagement.DeleteOwnAddressAsync(User, new CustomerAddressAction
            {
                AddressN = n,
                ExpectedAccountVersion = expectedAccountVersion,
                ExpectedAddressesVersion = expectedVersion
            }, HttpContext.RequestAborted);
            if (!result.Success)
            {
                TempData["ProfileError"] = result.Error is null ? "Адресът не е изтрит. Презаредете страницата и опитайте отново."
                    : ProfileSettingsResources.Get(result.Error);
                return RedirectToAction(nameof(Profile), new { tab = "addresses" });
            }

            TempData["ProfileStatus"] = "Адресът е изтрит.";
            return RedirectToAction(nameof(Profile), new { tab = "addresses" });
        }

        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ChangePassword([Bind(Prefix = "Password")] ChangePasswordViewModel password)
        {
            if (ExternalLoginSession.IsExternal(User)) return Forbid();
            var user = await GetCurrentUserAsync();
            if (user == null)
                return RedirectToAction(nameof(Login));

            if (!ModelState.IsValid)
                return View("Profile", await BuildProfileViewModelAsync(user, password: password, activeTab: "password"));

            if (!await _userService.VerifyPasswordAsync(user.UserName, password.CurrentPassword))
            {
                ModelState.AddModelError("Password.CurrentPassword", ProfileSettingsResources.Get("Текущата парола е грешна."));
                return View("Profile", await BuildProfileViewModelAsync(user, password: password, activeTab: "password"));
            }

            if (!await _userService.ChangePasswordAsync(user.UserName, password.NewPassword, User))
            {
                ModelState.AddModelError("Password.CurrentPassword", ProfileSettingsResources.Get("Акаунтът е променен. Презаредете страницата и влезте отново."));
                return View("Profile", await BuildProfileViewModelAsync(user, activeTab: "password"));
            }
            user = await GetCurrentUserAsync();
            if (user != null)
            {
                try { await _userService.SignInAsync(HttpContext, user, rememberMe: false); }
                catch (InvalidOperationException) { return RedirectToAction(nameof(Login)); }
            }

            TempData["ProfileStatus"] = "Паролата е сменена успешно.";
            return RedirectToAction(nameof(Profile), new { tab = "password" });
        }

        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> WithdrawMarketingConsent()
        {
            var user = await GetCurrentUserAsync();
            if (user == null)
                return RedirectToAction(nameof(Login));

            await MarketingConsentHistory.WithdrawAsync(_identityDb, user,
                HttpContext.Connection.RemoteIpAddress?.ToString(), Request.Headers.UserAgent.ToString(), HttpContext.RequestAborted);

            await _identityDb.SaveChangesAsync();
            TempData["ProfileStatus"] = "Маркетинг съгласието е оттеглено.";
            return RedirectToAction(nameof(Profile), new { tab = "privacy" });
        }

        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteAccount([Bind(Prefix = "DeleteAccount")] DeleteAccountViewModel deleteAccount)
        {
            if (ExternalLoginSession.IsExternal(User)) return Forbid();
            var user = await GetCurrentUserAsync();
            if (user == null)
                return RedirectToAction(nameof(Login));

            if (!ModelState.IsValid || !deleteAccount.ConfirmDeletion)
            {
                if (!deleteAccount.ConfirmDeletion)
                    ModelState.AddModelError("DeleteAccount.ConfirmDeletion", ProfileSettingsResources.Get("Потвърдете, че желаете изтриване на акаунта."));
                return View("Profile", await BuildProfileViewModelAsync(user, deleteAccount: deleteAccount, activeTab: "privacy"));
            }

            if (!await _userService.VerifyPasswordAsync(user.UserName, deleteAccount.Password))
            {
                ModelState.AddModelError("DeleteAccount.Password", ProfileSettingsResources.Get("Паролата е грешна."));
                return View("Profile", await BuildProfileViewModelAsync(user, deleteAccount: deleteAccount, activeTab: "privacy"));
            }

            var access = HttpContext.RequestServices.GetRequiredService<AccessManagementService>();
            var result = await access.DeleteOwnAccountAsync(User, user.SecurityStamp,
                HttpContext.Connection.RemoteIpAddress?.ToString(), Request.Headers.UserAgent.ToString(), HttpContext.RequestAborted);
            if (!result.Succeeded)
            {
                ModelState.AddModelError("DeleteAccount.ConfirmDeletion", ProfileSettingsResources.Get(result.Error ?? "Акаунтът не е изтрит."));
                return View("Profile", await BuildProfileViewModelAsync(user, deleteAccount: deleteAccount, activeTab: "privacy"));
            }
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return RedirectToAction("Index", "Home");
        }

        [Authorize]
        public IActionResult ClaimsInfo()
        {
            var claims = User.Claims.Select(c => new { c.Type, c.Value }).ToList();
            return Json(claims);
        }

        [HttpGet]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult AccessDenied()
        {
            Response.StatusCode = StatusCodes.Status403Forbidden;
            return View("Error", new ErrorViewModel(Response.StatusCode));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize]
        public async Task<IActionResult> ForceLogoutAll()
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
            await _userService.ForceSignOutAllSessionsAsync(userId);
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return RedirectToAction("Login", "Account");
        }

        private IActionResult RedirectToLocal(string? returnUrl)
        {
            if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
                return Redirect(returnUrl);

            return RedirectToAction("Index", "Home");
        }

        private IActionResult LoginFailure(LoginViewModel model, string? returnUrl, bool isAjax)
        {
            model.Password = string.Empty;
            if (ModelState.TryGetValue(nameof(model.Password), out var entry)) entry.RawValue = entry.AttemptedValue = null;

            if (isAjax)
            {
                var errors = ModelState
                    .Where(kvp => kvp.Value?.Errors.Count > 0)
                    .ToDictionary(
                        kvp => kvp.Key,
                        kvp => kvp.Value!.Errors.Select(e => e.ErrorMessage).ToArray());
                return Json(new { success = false, errors });
            }

            ViewBag.ReturnUrl = returnUrl;
            return View(model);
        }

        private void ClearRegistrationPasswords(RegisterViewModel model)
        {
            model.Password = model.ConfirmPassword = string.Empty;
            foreach (var key in new[] { nameof(model.Password), nameof(model.ConfirmPassword) })
                if (ModelState.TryGetValue(key, out var entry)) entry.RawValue = entry.AttemptedValue = null;
        }

        private async Task<ApplicationUser?> GetCurrentUserAsync()
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(userId))
                return null;

            return await _identityDb.Users.FirstOrDefaultAsync(u => u.Id == userId && u.IsActive);
        }

        private async Task PopulateOrdersAsync(ProfileViewModel model, int userN, string? orderScope, ProfileOrderQuery query)
        {
            var ct = HttpContext.RequestAborted;
            var canUseSiteMemberships = await CanUseSiteMembershipsAsync(userN);
            var sites = canUseSiteMemberships ? await CustomerOrderAccess.SitesAsync(_shopDb, userN, ct) : [];
            if (sites.Count == 1 && !await CustomerOrderAccess.HasSharedSiteOrdersAsync(_shopDb, userN, ct))
                sites.Clear();
            model.OrderSites = sites;
            model.CanManageSiteOrders = canUseSiteMemberships && await CustomerOrderAccess.SiteMemberships(_shopDb)
                .AnyAsync(link => link.UserN == userN && link.CanManageSiteOrderAccess, ct);
            var selectedSite = int.TryParse(orderScope, out var selectedN) ? sites.Find(site => site.N == selectedN) : null;
            if (orderScope == "sites" && sites.Count == 1)
                selectedSite = sites[0];
            var allSites = orderScope == "sites" && sites.Count > 1;
            var mine = !allSites && selectedSite == null;
            model.OrderScope = selectedSite?.N.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? (allSites ? "sites" : "mine");
            model.OrderSearch = query.Search;
            model.OrderFilter = query.Filter;

            var visible = CustomerOrderAccess.OrderList(_shopDb, userN, mine, selectedSite?.N);
            var matching = query.SearchVisible(visible);
            var counts = await matching.GroupBy(o => o.Status).Select(g => new { Status = g.Key, Count = g.Count() })
                .ToDictionaryAsync(c => c.Status, c => c.Count, ct);
            var pages = query.Pages(counts);
            model.AllOrderCount = pages.All;
            model.ActiveOrderCount = pages.Active;
            model.DoneOrderCount = pages.Done;
            model.OrderPage = pages.Page;
            model.OrderPageCount = pages.PageCount;
            model.HasMoreOrders = pages.Page < pages.PageCount;
            model.CurrentOrders = await query.Rows(matching, _shopDb.Partners, userN, pages.Page).ToListAsync(ct);
            model.Documents = await new CustomerDocumentAccess(_shopDb, userN, canUseSiteMemberships)
                .LinksAsync(model.CurrentOrders.Select(o => o.N).ToArray(), ct);
            var images = await ProfileOrderQuery.ImagesAsync(_shopDb, model.CurrentOrders.SelectMany(o => o.Lines)
                .Select(i => (i.ProductN, i.VariantN)), Request.PathBase, ct);
            foreach (var order in model.CurrentOrders)
            {
                order.StatusLabel = StatusLabel(order.Status);
                order.StatusCssClass = StatusCssClass(order.Status);
                foreach (var item in order.Lines)
                    item.ImageUrl = images.GetValueOrDefault((item.ProductN, item.VariantN), string.Empty);
            }
        }

        private async Task<ProfileViewModel> BuildProfileViewModelAsync(
            ApplicationUser user,
            ProfileDetailsViewModel? details = null,
            ChangePasswordViewModel? password = null,
            AddressFormViewModel? address = null,
            DeleteAccountViewModel? deleteAccount = null,
            string? activeTab = null,
            bool showAddressModal = false,
            string? orderScope = null,
            ProfileOrderQuery? orderQuery = null)
        {
            // Validation errors also return the full profile from a POST.
            Response.Headers.CacheControl = "no-store, no-cache";
            Response.Headers["Referrer-Policy"] = "no-referrer";
            var tab = NormalizeProfileTab(activeTab);
            if (tab == "password" && ExternalLoginSession.IsExternal(User)) tab = "details";
            var (firstName, lastName) = ResolveProfileNames(user);
            var accountVersion = CustomerManagementVersions.Account(user);
            var model = new ProfileViewModel
            {
                DisplayName = ProfileDisplayName(user),
                LoginEmail = user.Email,
                AccountVersion = accountVersion,
                Details = details ?? new ProfileDetailsViewModel
                {
                    ExpectedVersion = accountVersion,
                    FirstName = firstName,
                    LastName = lastName,
                    PhoneNumber = user.PhoneNumber,
                    Email = user.Email
                },
                Password = password ?? new ChangePasswordViewModel(),
                DeleteAccount = deleteAccount ?? new DeleteAccountViewModel(),
                MarketingConsent = user.MarketingConsent,
                ActiveTab = tab,
                ShowAddressModal = showAddressModal,
                StatusMessage = TempData["ProfileStatus"] as string,
                ErrorMessage = TempData["ProfileError"] as string
            };
            if (tab == "current")
                await PopulateOrdersAsync(model, user.N, orderScope, orderQuery ?? new ProfileOrderQuery(null, null, 1));
            else if (tab == "addresses")
                await PopulateAddressesAsync(model, user, address);
            else if (tab == "privacy")
                model.PolicyRecords = await _identityDb.UserConsents.AsNoTracking()
                    .Where(c => c.UserN == user.N && (c.ConsentType == ConsentTypes.Marketing ||
                        (c.Granted && (c.ConsentType == ConsentTypes.Terms || c.ConsentType == ConsentTypes.Privacy))))
                    .OrderByDescending(c => c.ConsentedAt).ThenBy(c => c.Id)
                    .Select(c => new PolicyRecord(c.ConsentType, c.Granted, c.PolicyVersion, c.ConsentedAt))
                    .ToListAsync(HttpContext.RequestAborted);
            else if (tab == "details")
            {
                await PopulateProvidersAsync(model, user);
                // Only the session that requested the change can see the new address.
                if (!ExternalLoginSession.IsExternal(User) && User.FindFirstValue("SessionId") is { Length: > 0 } sessionId)
                {
                    var now = DateTime.UtcNow;
                    model.PendingEmail = await _identityDb.AccountEmailTokens.AsNoTracking()
                        .Where(t => t.UserN == user.N && t.Purpose == AccountEmailPurpose.EmailChangeConfirmation &&
                            t.RequestSessionId == sessionId && t.ExpectedEmail == user.Email &&
                            t.ExpectedSecurityStamp == user.SecurityStamp && t.ConsumedAtUtc == null &&
                            t.RevokedAtUtc == null && t.ExpiresAtUtc > now)
                        .OrderByDescending(t => t.CreatedAtUtc)
                        .Select(t => t.Email)
                        .FirstOrDefaultAsync(HttpContext.RequestAborted);
                }
            }
            return model;
        }

        private async Task PopulateAddressesAsync(ProfileViewModel model, ApplicationUser user, AddressFormViewModel? address)
        {
            var addressEntities = await _identityDb.UsersAddresses.AsNoTracking()
                .Where(a => a.UserN == user.N)
                .OrderByDescending(a => a.IsDefault)
                .ThenByDescending(a => a.UpdatedAt ?? a.CreatedAt)
                .ToListAsync(HttpContext.RequestAborted);
            model.AddressBookVersion = CustomerManagementVersions.AddressBook(addressEntities);
            model.Addresses = addressEntities.Select(a => new ProfileAddressViewModel
                {
                    N = a.N,
                    FirstName = a.FirstName,
                    LastName = a.LastName,
                    PhoneNumber = a.PhoneNumber,
                    Email = a.Email,
                    AddressLine1 = a.AddressLine1,
                    AddressLine2 = a.AddressLine2,
                    City = a.City,
                    PostalCode = a.PostalCode,
                    Country = a.Country,
                    IsDefault = a.IsDefault
                })
                .ToList();

            if (address == null)
            {
                address = BuildDefaultAddressForm(user, model.Details.FirstName, model.Details.LastName);
                address.ExpectedVersion = model.AddressBookVersion;
                address.ExpectedAccountVersion = model.AccountVersion;
            }
            model.Address = address;
        }

        private async Task PopulateProvidersAsync(ProfileViewModel model, ApplicationUser user)
        {
            var linkedProviderKeys = await _identityDb.UserExternalLogins.AsNoTracking()
                .Where(login => login.UserN == user.N)
                .Select(login => login.Provider)
                .ToListAsync(HttpContext.RequestAborted);
            model.ExternalLinkedProviders = ExternalLoginProtocol.SupportedProviders
                .Where(provider => linkedProviderKeys.Contains(provider.Key)).ToArray();
            if (!ExternalLoginSession.IsExternal(User) && ExternalLoginSession.HasLocalPassword(user))
            {
                var available = _externalLogin.Providers
                    .Where(provider => !linkedProviderKeys.Contains(provider.Key)).ToArray();
                if (available.Length > 0) model.ExternalLink = new ExternalLinkForm { AvailableProviders = available };
            }
        }

        internal static string ProfileDisplayName(ApplicationUser user)
        {
            var (first, last) = ResolveProfileNames(user);
            var name = $"{first} {last}".Trim();
            return name.Length > 0 ? name : string.IsNullOrWhiteSpace(user.DisplayName) ? user.Email : user.DisplayName;
        }

        private static (string FirstName, string LastName) ResolveProfileNames(ApplicationUser user)
        {
            var firstName = user.FirstName?.Trim() ?? "";
            var lastName = user.LastName?.Trim() ?? "";

            if (!string.IsNullOrWhiteSpace(firstName) || !string.IsNullOrWhiteSpace(lastName))
                return (firstName, lastName);

            var fullName = user.FullName?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(fullName) ||
                string.Equals(fullName, user.Email, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fullName, user.UserName, StringComparison.OrdinalIgnoreCase))
            {
                return ("", "");
            }

            var parts = fullName.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return parts.Length switch
            {
                0 => ("", ""),
                1 => (parts[0], ""),
                _ => (parts[0], parts[1])
            };
        }

        private async Task<bool> CanUseSiteMembershipsAsync(int userN)
        {
            var ct = HttpContext.RequestAborted;
            return (await StaffAccessService.FindAuthenticatedUserAsync(_identityDb, User, ct))?.N == userN &&
                !await CustomerOrderAccess.IsStaffAsync(_identityDb, userN, ct);
        }

        private static string StatusLabel(OrderStatus status) => status switch
        {
            OrderStatus.Pending => "Чакаща",
            OrderStatus.Confirmed => "Потвърдена",
            OrderStatus.Shipped => "Изпратена",
            OrderStatus.Delivered => "Доставена",
            OrderStatus.Cancelled => "Отказана",
            _ => status.ToString()
        };

        private static string StatusCssClass(OrderStatus status) => status switch
        {
            OrderStatus.Pending => "bg-warning text-dark",
            OrderStatus.Confirmed => "bg-primary",
            OrderStatus.Shipped => "bg-info text-dark",
            OrderStatus.Delivered => "bg-success",
            OrderStatus.Cancelled => "bg-secondary",
            _ => "bg-light text-dark"
        };

        private static AddressFormViewModel BuildDefaultAddressForm(ApplicationUser user, string firstName, string lastName) => new()
        {
            FirstName = firstName,
            LastName = lastName,
            PhoneNumber = user.PhoneNumber,
            Email = user.Email,
            AddressLine1 = string.Empty,
            City = string.Empty,
            Country = "България"
        };

        private static string NormalizeProfileTab(string? tab) => tab switch
        {
            "addresses" => "addresses",
            "details" => "details",
            "password" => "password",
            "privacy" => "privacy",
            _ => "current"
        };
    }
}
