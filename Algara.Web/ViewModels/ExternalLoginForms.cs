using Algara.Web.Localization;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Algara.Web.Services.ExternalLogin;

namespace Algara.Web.ViewModels;

public sealed class ExternalRegistrationForm : IRegistrationPolicies
{
    [BindNever]
    public string ProviderName { get; set; } = string.Empty;

    [Required(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.FirstRequired))]
    [StringLength(60, MinimumLength = 2, ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.FirstLength))]
    [Display(Name = "Име")]
    public string FirstName { get; set; } = string.Empty;

    [Required(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.LastRequired))]
    [StringLength(60, MinimumLength = 2, ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.LastLength))]
    [Display(Name = "Фамилия")]
    public string LastName { get; set; } = string.Empty;

    [Required(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.EmailRequired))]
    [EmailAddress(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.EmailInvalid))]
    [StringLength(256, ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.EmailLength))]
    [Display(Name = "Имейл")]
    public string Email { get; set; } = string.Empty;

    [MustBeTrue(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.TermsRequired))]
    public bool TermsAccepted { get; set; }
    public string? PolicyRevision { get; set; }

    public bool MarketingConsent { get; set; }
}

public sealed class ExternalLinkForm
{
    [BindNever]
    public IReadOnlyList<ExternalLoginProvider> AvailableProviders { get; init; } = [];

    [Required(ErrorMessage = "Изберете доставчик."), StringLength(32)]
    [Display(Name = "Доставчик")]
    public string Provider { get; set; } = string.Empty;

    [Required(ErrorMessage = "Въведете текущата парола."), StringLength(1024), DataType(DataType.Password)]
    [Display(Name = "Парола за Алгара")]
    public string CurrentPassword { get; set; } = string.Empty;
}
