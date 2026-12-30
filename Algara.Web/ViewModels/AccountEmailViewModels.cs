using Algara.Web.Localization;
using System.ComponentModel.DataAnnotations;

namespace Algara.Web.ViewModels;

public sealed class AccountEmailRequestForm
{
    [Required(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.EmailRequired))]
    [EmailAddress(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.EmailInvalid))]
    [StringLength(256, ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.EmailLength))]
    public string Email { get; set; } = string.Empty;
}

public class AccountEmailTokenForm
{
    [Required(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.Reopen))]
    [StringLength(76, ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.Reopen))]
    [RegularExpression("[0-9a-f]{32}\\.[A-Za-z0-9_-]{43}", ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.Reopen))]
    public string Token { get; set; } = string.Empty;
}

public class ResetPasswordForm : AccountEmailTokenForm
{
    [Required(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.PasswordRequired))]
    [StringLength(1024, MinimumLength = 6, ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.PasswordLength))]
    [DataType(DataType.Password)]
    public string Password { get; set; } = string.Empty;
    [Required(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.ConfirmRequired))]
    [Compare(nameof(Password), ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.Mismatch))]
    [DataType(DataType.Password)]
    public string ConfirmPassword { get; set; } = string.Empty;
}

public sealed class AcceptInvitationForm : ResetPasswordForm, IRegistrationPolicies
{
    [Required(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.FirstRequired))]
    [StringLength(60, MinimumLength = 2, ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.FirstLength))]
    public string FirstName { get; set; } = string.Empty;
    [Required(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.LastRequired))]
    [StringLength(60, MinimumLength = 2, ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.LastLength))]
    public string LastName { get; set; } = string.Empty;
    [Phone(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.PhoneInvalid))]
    [StringLength(20, ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.PhoneLength))]
    public string? PhoneNumber { get; set; }
    [MustBeTrue(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.TermsRequired))]
    public bool TermsAccepted { get; set; }
    public string? PolicyRevision { get; set; }
    public bool MarketingConsent { get; set; }
}
