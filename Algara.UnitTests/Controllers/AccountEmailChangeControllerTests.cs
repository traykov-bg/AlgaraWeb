using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Algara.Identity.Authorization;
using Algara.Web.Controllers;
using Algara.Web.Services.Email;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Moq;

namespace Algara.UnitTests.Controllers;

public sealed class AccountEmailChangeControllerTests
{
    private readonly Mock<IAccountEmailChangeService> _service = new(MockBehavior.Strict);
    private readonly string _token = AccountEmailRules.Issue().LinkValue;

    private AccountEmailChangeController Controller(StaffAccessTestContext db)
    {
        var http = new DefaultHttpContext();
        return new(_service.Object, new StaffAccessService(db), db, TimeProvider.System)
        {
            ControllerContext = new() { HttpContext = http },
            TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>())
        };
    }

    [Fact]
    public void LinkGetsDoNotUseAnySuppliedToken()
    {
        using var db = new StaffAccessTestContext();
        var confirmController = Controller(db);
        var undoController = Controller(db);
        confirmController.Request.QueryString = undoController.Request.QueryString = new("?Token=ignored");
        var change = Assert.IsType<ViewResult>(confirmController.ConfirmEmailChange());
        var undo = Assert.IsType<ViewResult>(undoController.UndoEmailChange());
        Assert.Empty(Assert.IsType<AccountEmailTokenForm>(change.Model).Token);
        Assert.Empty(Assert.IsType<ResetPasswordForm>(undo.Model).Token);
        _service.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConfirmationOnlyShowsAccountNavigationForAnActiveSession(bool active)
    {
        using var db = new StaffAccessTestContext("Customer", sessionActive: active);
        var controller = Controller(db);
        controller.HttpContext.User = StaffAccessTestContext.Principal();
        _service.Setup(s => s.ConfirmEmailChangeAsync(_token, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccountEmailResult(true));

        var result = await controller.ConfirmEmailChange(new AccountEmailTokenForm { Token = _token });

        Assert.Equal("EmailChangeConfirmed", Assert.IsType<ViewResult>(result).ViewName);
        Assert.Equal(active, controller.User.Identity!.IsAuthenticated);
        Assert.False(controller.Response.Headers.ContainsKey("Set-Cookie"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExpiredLinkHasNoFormOrRetainedModel(bool undo)
    {
        using var db = new StaffAccessTestContext();
        var controller = Controller(db);
        var form = new ResetPasswordForm { Token = _token, Password = "sample", ConfirmPassword = "sample" };
        var failure = new AccountEmailResult(false, AccountEmailRules.InvalidLink);
        if (undo)
            _service.Setup(s => s.UndoEmailChangeAsync(_token, form.Password, It.IsAny<CancellationToken>())).ReturnsAsync(failure);
        else
            _service.Setup(s => s.ConfirmEmailChangeAsync(_token, It.IsAny<CancellationToken>())).ReturnsAsync(failure);

        var result = undo ? await controller.UndoEmailChange(form) : await controller.ConfirmEmailChange(form);

        var view = Assert.IsType<ViewResult>(result);
        Assert.Equal("LinkExpired", view.ViewName);
        Assert.Null(view.Model);
    }

    [Fact]
    public async Task LanguageReturnRequiresAMatchingRecentResultAndNeverReplaysThePost()
    {
        using var db = new StaffAccessTestContext();
        var controller = Controller(db);
        Assert.IsType<NotFoundResult>(controller.EmailChangeResult("confirmed"));
        _service.Setup(s => s.ConfirmEmailChangeAsync(_token, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccountEmailResult(true));
        await controller.ConfirmEmailChange(new AccountEmailTokenForm { Token = _token });

        Assert.Equal("EmailChangeConfirmed", Assert.IsType<ViewResult>(controller.EmailChangeResult("confirmed")).ViewName);
        Assert.Equal("EmailChangeConfirmed", Assert.IsType<ViewResult>(controller.EmailChangeResult("confirmed")).ViewName);
        Assert.IsType<NotFoundResult>(controller.EmailChangeResult("restored"));
        Assert.DoesNotContain(_token, controller.TempData.Values);
        controller.TempData["EmailChangeUntil"] = DateTime.UtcNow.AddMinutes(-1);
        Assert.IsType<NotFoundResult>(controller.EmailChangeResult("confirmed"));
        _service.Verify(s => s.ConfirmEmailChangeAsync(_token, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task PasswordCorrectionRetainsOnlyTheLink()
    {
        using var db = new StaffAccessTestContext();
        var controller = Controller(db);
        var form = new ResetPasswordForm { Token = _token, Password = "example", ConfirmPassword = "different" };
        controller.ModelState.SetModelValue("Password", new ValueProviderResult(form.Password));
        controller.ModelState.SetModelValue("ConfirmPassword", new ValueProviderResult(form.ConfirmPassword));
        controller.ModelState.AddModelError("ConfirmPassword", "Mismatch");

        var result = await controller.UndoEmailChange(form);

        Assert.Same(form, Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(_token, form.Token);
        Assert.Empty(form.Password);
        Assert.Empty(form.ConfirmPassword);
        Assert.Null(controller.ModelState["Password"]!.AttemptedValue);
        Assert.Null(controller.ModelState["ConfirmPassword"]!.RawValue);
        _service.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("bg-BG", "Въведете имейл адрес.", "Въведи текущата си парола.")]
    [InlineData("en", "Enter your email address.", "Enter your current password.")]
    public void RequestErrorsUseTheSelectedLanguage(string language, string emailError, string passwordError)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            var form = new ChangeLoginEmailForm();
            var errors = new List<ValidationResult>();
            Assert.False(Validator.TryValidateObject(form, new ValidationContext(form), errors, true));
            Assert.Contains(errors, error => error.ErrorMessage == emailError);
            Assert.Contains(errors, error => error.ErrorMessage == passwordError);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
