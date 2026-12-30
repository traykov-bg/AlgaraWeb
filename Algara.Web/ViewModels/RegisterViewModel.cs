using Algara.Web.Localization;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;

namespace Algara.Web.ViewModels
{
    public class RegisterViewModel : IRegistrationPolicies
    {
        [Required(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.FirstRequired))]
        [StringLength(60, MinimumLength = 2, ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.FirstLength))]
        [DisplayName("Име")]
        public string FirstName { get; set; } = string.Empty;

        [Required(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.LastRequired))]
        [StringLength(60, MinimumLength = 2, ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.LastLength))]
        [DisplayName("Фамилия")]
        public string LastName { get; set; } = string.Empty;

        [Required(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.EmailRequired))]
        [EmailAddress(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.EmailInvalid))]
        [StringLength(256, ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.EmailLength))]
        [DisplayName("Имейл")]
        public string Email { get; set; } = string.Empty;

        [Phone(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.PhoneInvalid))]
        [StringLength(20, ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.PhoneLength))]
        [DisplayName("Телефон")]
        public string? PhoneNumber { get; set; }

        [Required(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.PasswordRequired))]
        [DataType(DataType.Password)]
        [MinLength(6, ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.PasswordLength))]
        [StringLength(1024, ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.PasswordLength))]
        [DisplayName("Парола")]
        public string Password { get; set; } = string.Empty;

        [Required(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.ConfirmRequired))]
        [DataType(DataType.Password)]
        [Compare("Password", ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.Mismatch))]
        [DisplayName("Потвърди паролата")]
        public string ConfirmPassword { get; set; } = string.Empty;

        [MustBeTrue(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.TermsRequired))]
        public bool TermsAccepted { get; set; }
        public string? PolicyRevision { get; set; }

        /// <summary>
        /// Маркетингово съгласие — не е задължително (GDPR чл. 7: freely given).
        /// </summary>
        public bool MarketingConsent { get; set; }
    }
}
