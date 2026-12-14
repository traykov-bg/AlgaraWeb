using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Algara.Web.ViewModels;

namespace Algara.UnitTests.Controllers;

public sealed class ProfileSettingsLocalizationTests
{
    [Theory]
    [InlineData("bg", "Презаредете профила преди запис.", "Градът е задължителен.", "Текущата парола е задължителна.", "Въведете паролата си, за да потвърдите.")]
    [InlineData("en", "Reload your profile before saving.", "Enter your city.", "Enter your current password.", "Enter your password to confirm.")]
    public void ProfileValidationFollowsUICulture(string language, string version, string city, string current, string deletion)
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            Assert.Contains(version, Validate(new ProfileDetailsViewModel()));
            Assert.Contains(city, Validate(new AddressFormViewModel()));
            Assert.Contains(current, Validate(new ChangePasswordViewModel()));
            Assert.Contains(deletion, Validate(new DeleteAccountViewModel()));
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }

    [Fact]
    public void ProfileSettingsKeepTheirOwnLimitsAfterSharingRegistrationMessages()
    {
        var details = new ProfileDetailsViewModel
        {
            FirstName = new string('A', 100), LastName = "B", PhoneNumber = new string('5', 40), ExpectedVersion = "v"
        };
        Assert.Empty(Validate(details));
        details.FirstName += "A";
        details.PhoneNumber += "5";
        Assert.Collection(Validate(details), message => Assert.NotEmpty(message), message => Assert.NotEmpty(message));
        var password = new ChangePasswordViewModel
        {
            CurrentPassword = "sample", NewPassword = new string('a', 100), ConfirmPassword = new string('a', 100)
        };
        Assert.Empty(Validate(password));
        password.NewPassword = password.ConfirmPassword = new string('a', 101);
        Assert.Single(Validate(password));
    }

    private static string[] Validate(object model)
    {
        var errors = new List<ValidationResult>();
        Validator.TryValidateObject(model, new ValidationContext(model), errors, validateAllProperties: true);
        return errors.Select(result => result.ErrorMessage!).ToArray();
    }
}
