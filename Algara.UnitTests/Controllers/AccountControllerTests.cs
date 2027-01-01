using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Data;
using Algara.Identity.Data;
using Algara.Identity.Models;
using Algara.Identity.Services;
using Algara.UnitTests.Identity;
using Algara.Web.Controllers;
using Algara.Web.Services.Email;
using Algara.Web.Services.ExternalLogin;
using Algara.Web.Services;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace Algara.UnitTests.Controllers;

// Direct action tests: MVC model validation, authorization and antiforgery filters
// run in the HTTP pipeline and are outside the scope of this suite.
public sealed class AccountControllerTests : IDisposable
{
    private readonly Mock<IUserService> _users = new(MockBehavior.Strict);
    private readonly ShopDbContext _shopDb = new(new DbContextOptions<ShopDbContext>());
    private readonly Mock<IAccountEmailService> _email = new(MockBehavior.Strict);
    private readonly Mock<ICustomerManagementService> _customerManagement = new(MockBehavior.Strict);
    private readonly IdentityServiceTestContext _identityDb = new();
    private readonly DefaultHttpContext _http = new();
    private readonly AccountController _controller;

    private readonly CultureInfo _previousCulture = CultureInfo.CurrentUICulture;

    public AccountControllerTests()
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("bg-BG");
        _controller = new AccountController(_users.Object, _identityDb, _shopDb, _email.Object,
            _customerManagement.Object, Mock.Of<IExternalLoginProtocol>())
        {
            ControllerContext = new ControllerContext { HttpContext = _http, RouteData = new RouteData() }
        };
        _controller.Url = new HomeUrlHelper(_controller.ControllerContext);
    }

    [Fact]
    public async Task Register_InvalidModel_ReturnsSubmittedModelWithoutCreatingAccount()
    {
        var model = NewRegistration();
        _controller.ModelState.AddModelError(nameof(model.TermsAccepted), "Terms are required.");

        var result = await _controller.Register(model);

        Assert.Same(model, Assert.IsType<ViewResult>(result).Model);
        _users.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Register_StalePolicies_ReturnsUncheckedFormAndDoesNotCreateAnAccount()
    {
        var model = NewRegistration();
        model.PolicyRevision = null;
        model.MarketingConsent = true;
        var view = Assert.IsType<ViewResult>(await _controller.Register(model));
        Assert.Same(model, view.Model);
        Assert.False(model.TermsAccepted || model.MarketingConsent);
        Assert.Empty(model.Password);
        Assert.Single(_controller.ModelState["TermsAccepted"]!.Errors);
        _email.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Register_PreviousTariff_RequiresAReviewBeforeRegistering()
    {
        _identityDb.Tariffs.Add(new() { Id = 15 });
        var model = NewRegistration();
        model.PolicyRevision = PolicyVersions.RegistrationFor(14);
        model.MarketingConsent = true;
        var view = Assert.IsType<ViewResult>(await _controller.Register(model));
        Assert.Same(model, view.Model);
        Assert.Equal(PolicyVersions.RegistrationFor(15), model.PolicyRevision);
        Assert.False(model.TermsAccepted || model.MarketingConsent);
        Assert.Single(_controller.ModelState["TermsAccepted"]!.Errors);
        _email.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Register_TariffChangedInsideTransaction_ResetsAllChoices()
    {
        var model = NewRegistration();
        model.MarketingConsent = true;
        _email.Setup(s => s.RegisterAsync(It.IsAny<RegistrationData>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccountEmailResult(false) { UpdatedTariffId = 32 });
        Assert.IsType<ViewResult>(await _controller.Register(model));
        Assert.False(model.TermsAccepted || model.MarketingConsent);
        Assert.Equal(PolicyVersions.RegistrationFor(32), model.PolicyRevision);
        Assert.Single(_controller.ModelState["TermsAccepted"]!.Errors);
    }

    [Fact]
    public async Task Register_DuplicateEmail_ReturnsErrorWithoutAssigningRoleOrSigningIn()
    {
        var model = NewRegistration();
        _email.Setup(s => s.RegisterAsync(It.Is<RegistrationData>(d => d.Email == model.Email), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccountEmailResult(false, "Имейлът вече е регистриран."));

        var result = await _controller.Register(model);

        Assert.Same(model, Assert.IsType<ViewResult>(result).Model);
        Assert.Equal("Имейлът вече е регистриран.", SingleModelError());
        _email.Verify(s => s.RegisterAsync(It.Is<RegistrationData>(d => d.Email == model.Email), It.IsAny<CancellationToken>()), Times.Once);
        _users.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Register_ValidModel_PassesConsentAndRequestAuditAndRequiresConfirmationWithoutSignIn()
    {
        var model = NewRegistration();
        _identityDb.Tariffs.Add(new() { Id = 21 });
        _identityDb.Tariffs.Add(new() { Id = 18 });
        model.PolicyRevision = PolicyVersions.RegistrationFor(21);
        model.FirstName = "  Анна  ";
        model.LastName = "  Иванова  ";
        model.MarketingConsent = true;
        _http.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.15");
        _http.Request.Headers.UserAgent = "Account unit test";
        var submittedPassword = model.Password;
        RegistrationData? captured = null;
        _email.Setup(s => s.RegisterAsync(It.IsAny<RegistrationData>(), It.IsAny<CancellationToken>()))
            .Callback<RegistrationData, CancellationToken>((data, _) => captured = data)
            .ReturnsAsync(new AccountEmailResult(true));

        var result = await _controller.Register(model);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("RegistrationPending", redirect.ActionName);
        Assert.Equal("AccountEmail", redirect.ControllerName);
        Assert.NotNull(captured);
        Assert.Equal(model.Email, captured.Email);
        Assert.Equal(submittedPassword, captured.Password);
        Assert.Empty(model.Password);
        Assert.Empty(model.ConfirmPassword);
        Assert.Equal("Анна", captured.FirstName);
        Assert.Equal("Иванова", captured.LastName);
        Assert.Equal(model.PhoneNumber, captured.PhoneNumber);
        Assert.True(captured.MarketingConsent);
        Assert.True(captured.TermsAccepted);
        Assert.Equal(21, captured.ReturnTariffId);
        Assert.Equal("192.0.2.15", captured.IpAddress);
        Assert.Equal("Account unit test", captured.UserAgent);
        _email.Verify(s => s.RegisterAsync(It.IsAny<RegistrationData>(), It.IsAny<CancellationToken>()), Times.Once);
        _users.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Login_InvalidModel_ReturnsErrorsWithoutLookingUpOrSigningInUser(bool ajax)
    {
        var model = NewLogin();
        SetAjax(ajax);
        _controller.ModelState.AddModelError(nameof(model.Email), "Invalid email.");

        var result = await _controller.Login(model, "/Account/Profile");

        AssertLoginFailure(result, model, ajax, "Invalid email.", nameof(model.Email));
        _users.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Login_UnknownUserOrWrongPassword_ReturnsSameGenericErrorWithoutSigningIn(
        bool userExists, bool ajax)
    {
        var model = NewLogin();
        var password = model.Password;
        SetAjax(ajax);
        _users.Setup(s => s.GetUserByUsernameAsync(model.Email))
            .ReturnsAsync(userExists ? NewUser() : null);
        if (userExists)
            _users.Setup(s => s.ValidateUserAsync(model.Email, password)).ReturnsAsync(false);

        var result = await _controller.Login(model, "/Account/Profile");

        AssertLoginFailure(result, model, ajax, "Грешен имейл или парола.", string.Empty);
        _users.Verify(s => s.GetUserByUsernameAsync(model.Email), Times.Once);
        if (userExists)
            _users.Verify(s => s.ValidateUserAsync(model.Email, password), Times.Once);
        _users.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Login_PendingConfirmation_WithCorrectPassword_DoesNotSignIn(bool ajax)
    {
        var model = NewLogin();
        var password = model.Password;
        var user = NewUser();
        user.IsActive = true;
        user.RequireEmailConfirmation = true;
        user.EmailConfirmed = false;
        SetAjax(ajax);
        _users.Setup(s => s.GetUserByUsernameAsync(model.Email)).ReturnsAsync(user);
        _users.Setup(s => s.VerifyPasswordAsync(model.Email, password)).ReturnsAsync(true);
        var result = await _controller.Login(model, "/Account/Profile");
        AssertLoginFailure(result, model, ajax, "Потвърдете имейла си преди първия вход. Можете да поискате ново писмо за потвърждение.", string.Empty);
        _users.Verify(s => s.GetUserByUsernameAsync(model.Email), Times.Once);
        _users.Verify(s => s.VerifyPasswordAsync(model.Email, password), Times.Once);
        _users.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Login_PendingConfirmation_WithWrongPassword_KeepsGenericErrorAndCountsFailure()
    {
        var model = NewLogin();
        var password = model.Password;
        var user = NewUser();
        user.IsActive = true;
        user.RequireEmailConfirmation = true;
        _users.Setup(s => s.GetUserByUsernameAsync(model.Email)).ReturnsAsync(user);
        _users.Setup(s => s.VerifyPasswordAsync(model.Email, password)).ReturnsAsync(false);
        _users.Setup(s => s.ValidateUserAsync(model.Email, password)).ReturnsAsync(false);
        var result = await _controller.Login(model, "/Account/Profile");
        AssertLoginFailure(result, model, false, "Грешен имейл или парола.", string.Empty);
        _users.Verify(s => s.GetUserByUsernameAsync(model.Email), Times.Once);
        _users.Verify(s => s.VerifyPasswordAsync(model.Email, password), Times.Once);
        _users.Verify(s => s.ValidateUserAsync(model.Email, password), Times.Once);
        _users.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Login_EnglishErrorClearsEnteredPasswordAndAttemptedValue(bool ajax)
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        var model = NewLogin();
        _controller.ModelState.SetModelValue(nameof(model.Password), model.Password, model.Password);
        _controller.ModelState.MarkFieldValid(nameof(model.Password));
        SetAjax(ajax);
        _users.Setup(s => s.GetUserByUsernameAsync(model.Email)).ReturnsAsync((ApplicationUser?)null);

        var result = await _controller.Login(model, "/Account/Profile");

        AssertLoginFailure(result, model, ajax, "Incorrect email or password.", string.Empty);
        var field = _controller.ModelState[nameof(model.Password)]!;
        Assert.Null(field.RawValue);
        Assert.Null(field.AttemptedValue);
    }

    [Fact]
    public async Task Login_LockedUser_DoesNotValidatePasswordOrSignIn()
    {
        var model = NewLogin();
        var user = NewUser();
        user.LockoutUntil = DateTime.Now.AddDays(1);
        _users.Setup(s => s.GetUserByUsernameAsync(model.Email)).ReturnsAsync(user);

        var result = await _controller.Login(model);

        Assert.Same(model, Assert.IsType<ViewResult>(result).Model);
        Assert.Contains("заключен", SingleModelError());
        _users.Verify(s => s.GetUserByUsernameAsync(model.Email), Times.Once);
        _users.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, 180)]
    public async Task Login_ValidCredentials_ForwardsRememberMeAndTimeZone(bool rememberMe, int? offset)
    {
        var model = NewLogin();
        model.RememberMe = rememberMe;
        model.TimeZoneOffset = offset;
        var user = ArrangeSuccessfulLogin(model);

        var result = await _controller.Login(model, "/Account/Profile");

        Assert.Equal("/Account/Profile", Assert.IsType<RedirectResult>(result).Url);
        VerifySuccessfulLogin(model, user);
    }

    [Theory]
    [InlineData("/Account/Profile", false, "/Account/Profile")]
    [InlineData("/Account/Profile", true, "/Account/Profile")]
    [InlineData("~/Account/Profile", false, "~/Account/Profile")]
    [InlineData("https://untrusted.example/path", false, null)]
    [InlineData("https://untrusted.example/path", true, null)]
    [InlineData("//untrusted.example/path", false, null)]
    [InlineData("//untrusted.example/path", true, null)]
    [InlineData("/\\untrusted.example/path", false, null)]
    [InlineData("/\\untrusted.example/path", true, null)]
    [InlineData(null, false, null)]
    [InlineData(null, true, null)]
    public async Task Login_ValidCredentials_UsesOnlyLocalReturnUrl(
        string? returnUrl, bool ajax, string? expectedLocalUrl)
    {
        var model = NewLogin();
        SetAjax(ajax);
        var user = ArrangeSuccessfulLogin(model);

        var result = await _controller.Login(model, returnUrl);

        if (ajax)
        {
            var payload = JsonPayload(result);
            Assert.True(payload.GetProperty("success").GetBoolean());
            Assert.Equal(expectedLocalUrl ?? "/", payload.GetProperty("redirectUrl").GetString());
        }
        else if (expectedLocalUrl is not null)
        {
            Assert.Equal(expectedLocalUrl, Assert.IsType<RedirectResult>(result).Url);
        }
        else
        {
            AssertHomeRedirect(result);
        }
        VerifySuccessfulLogin(model, user);
    }

    [Theory]
    [InlineData("https://untrusted.example/path")]
    [InlineData("//untrusted.example/path")]
    public void Login_AlreadyAuthenticated_RejectsExternalReturnUrl(string returnUrl)
    {
        _http.User = new ClaimsPrincipal(new ClaimsIdentity("UnitTest"));

        var result = _controller.Login(returnUrl);

        AssertHomeRedirect(result);
        _users.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Logout_EndsCurrentSessionAndReturnsHome()
    {
        _users.Setup(s => s.SignOutAsync(_http)).Returns(Task.CompletedTask);

        var result = await _controller.Logout();

        AssertHomeRedirect(result);
        _users.Verify(s => s.SignOutAsync(_http), Times.Once);
        _users.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task OrderDetails_MissingUserIdentifier_ReturnsToLoginWithoutReadingOrders(string? userId)
    {
        Claim[] claims = userId is null ? [] : [new Claim(ClaimTypes.NameIdentifier, userId)];
        _http.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "UnitTest"));

        var result = await _controller.OrderDetails(42);

        Assert.Equal("Login", Assert.IsType<RedirectToActionResult>(result).ActionName);
        _users.VerifyNoOtherCalls();
    }

    private ApplicationUser ArrangeSuccessfulLogin(LoginViewModel model)
    {
        var user = NewUser();
        _users.Setup(s => s.GetUserByUsernameAsync(model.Email)).ReturnsAsync(user);
        _users.Setup(s => s.ValidateUserAsync(model.Email, model.Password)).ReturnsAsync(true);
        _users.Setup(s => s.SignInAsync(_http, user, model.RememberMe, model.TimeZoneOffset))
            .Returns(Task.CompletedTask);
        return user;
    }

    private void VerifySuccessfulLogin(LoginViewModel model, ApplicationUser user)
    {
        _users.Verify(s => s.GetUserByUsernameAsync(model.Email), Times.Once);
        _users.Verify(s => s.ValidateUserAsync(model.Email, model.Password), Times.Once);
        _users.Verify(s => s.SignInAsync(_http, user, model.RememberMe, model.TimeZoneOffset), Times.Once);
        _users.VerifyNoOtherCalls();
    }

    private void AssertLoginFailure(IActionResult result, LoginViewModel model, bool ajax, string error, string key)
    {
        Assert.Empty(model.Password);
        Assert.Equal(error, SingleModelError());
        if (ajax)
        {
            var payload = JsonPayload(result);
            Assert.False(payload.GetProperty("success").GetBoolean());
            var errors = payload.GetProperty("errors");
            Assert.Single(errors.EnumerateObject());
            Assert.Equal(error, Assert.Single(errors.GetProperty(key).EnumerateArray()).GetString());
            Assert.False(payload.TryGetProperty("redirectUrl", out _));
        }
        else
        {
            Assert.Same(model, Assert.IsType<ViewResult>(result).Model);
            Assert.Equal("/Account/Profile", _controller.ViewData["ReturnUrl"]);
        }
    }

    private string SingleModelError() => Assert.Single(_controller.ModelState.Values.SelectMany(v => v.Errors)).ErrorMessage;

    private void SetAjax(bool ajax)
    {
        if (ajax)
            _http.Request.Headers["X-Requested-With"] = "XMLHttpRequest";
    }

    private static JsonElement JsonPayload(IActionResult result) =>
        JsonSerializer.SerializeToElement(Assert.IsType<JsonResult>(result).Value);

    private static void AssertHomeRedirect(IActionResult result)
    {
        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("Index", redirect.ActionName);
        Assert.Equal("Home", redirect.ControllerName);
    }

    private static LoginViewModel NewLogin() => new()
    {
        Email = "customer@example.test",
        Password = "test-password"
    };

    private static RegisterViewModel NewRegistration() => new()
    {
        FirstName = "Анна",
        LastName = "Иванова",
        Email = "customer@example.test",
        Password = "test-password",
        ConfirmPassword = "test-password",
        PhoneNumber = "+359888123456",
        TermsAccepted = true,
        PolicyRevision = PolicyVersions.Registration
    };

    private static ApplicationUser NewUser() => new()
    {
        N = 7,
        UserName = "customer@example.test",
        Email = "customer@example.test"
    };

    // Keep the framework's real IsLocalUrl implementation; only route generation
    // is replaced because these tests do not start MVC's routing pipeline.
    private sealed class HomeUrlHelper(ActionContext context) : UrlHelper(context)
    {
        public override string? Action(UrlActionContext actionContext)
        {
            Assert.Equal("Index", actionContext.Action);
            Assert.Equal("Home", actionContext.Controller);
            return "/";
        }
    }

    public void Dispose()
    {
        CultureInfo.CurrentUICulture = _previousCulture;
        _identityDb.Dispose();
        _shopDb.Dispose();
    }
}
