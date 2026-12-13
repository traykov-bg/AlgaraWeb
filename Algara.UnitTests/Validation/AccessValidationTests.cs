using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Algara.Web.ViewModels;

namespace Algara.UnitTests.Validation;

public sealed class AccessValidationTests
{
    [Theory]
    [InlineData("bg-BG", "Въведете имейл адрес.", "Общите условия", "Паролите не съвпадат.")]
    [InlineData("en", "Enter your email address.", "Terms and conditions", "The passwords do not match.")]
    public void SignInAndRegistrationErrorsUseTheSelectedLanguage(string culture, string email, string terms, string mismatch)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            foreach (var form in new object[] { new LoginViewModel(), new AccountEmailRequestForm(), new RegisterViewModel(), new ExternalRegistrationForm() })
                Assert.Equal(email, Error(form, "Email"));
            foreach (var form in new object[] { new AcceptInvitationForm(), new RegisterViewModel(), new ExternalRegistrationForm() })
                Assert.Contains(terms, Error(form, "TermsAccepted"));
            Assert.Equal(mismatch, Error(new ResetPasswordForm { Password = "password", ConfirmPassword = "another" }, "ConfirmPassword"));
            Assert.Equal(mismatch, Error(new RegisterViewModel { Password = "password", ConfirmPassword = "another" }, "ConfirmPassword"));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    private static string Error(object model, string name)
    {
        var errors = new List<ValidationResult>();
        var context = new ValidationContext(model) { MemberName = name };
        Assert.False(Validator.TryValidateProperty(model.GetType().GetProperty(name)!.GetValue(model), context, errors));
        return Assert.Single(errors).ErrorMessage!;
    }
}
