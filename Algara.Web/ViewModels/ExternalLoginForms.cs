using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Algara.Web.Services.ExternalLogin;

namespace Algara.Web.ViewModels;

public sealed class ExternalRegistrationForm
{
    [BindNever]
    public string ProviderName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Името е задължително.")]
    [StringLength(60, MinimumLength = 2, ErrorMessage = "Името трябва да е между 2 и 60 символа.")]
    [Display(Name = "Име")]
    public string FirstName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Фамилията е задължителна.")]
    [StringLength(60, MinimumLength = 2, ErrorMessage = "Фамилията трябва да е между 2 и 60 символа.")]
    [Display(Name = "Фамилия")]
    public string LastName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Въведете имейл.")]
    [EmailAddress(ErrorMessage = "Невалиден имейл адрес."), StringLength(256)]
    [Display(Name = "Имейл")]
    public string Email { get; set; } = string.Empty;

    [MustBeTrue(ErrorMessage = "Трябва да приемете Общите условия и Политиката за поверителност.")]
    public bool TermsAccepted { get; set; }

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
