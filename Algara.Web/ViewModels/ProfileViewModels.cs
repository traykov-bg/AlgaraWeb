using Algara.Data.Models;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Algara.Web.Services.ExternalLogin;
using Algara.Web.Services.Checkout;

namespace Algara.Web.ViewModels
{
    public class ProfileViewModel
    {
        public CustomerAssistanceViewModel? Assistance { get; set; }
        public string DisplayName { get; set; } = string.Empty;
        public string LoginEmail { get; set; } = string.Empty;
        public ProfileDetailsViewModel Details { get; set; } = new();
        public ExternalLinkForm? ExternalLink { get; set; }
        public IReadOnlyList<ExternalLoginProvider> ExternalLinkedProviders { get; set; } = [];
        public ChangePasswordViewModel Password { get; set; } = new();
        public AddressFormViewModel Address { get; set; } = new();
        public DeleteAccountViewModel DeleteAccount { get; set; } = new();
        public bool MarketingConsent { get; set; }
        public string ActiveTab { get; set; } = "current";
        public bool ShowAddressModal { get; set; }
        public string AccountVersion { get; set; } = string.Empty;
        public string AddressBookVersion { get; set; } = string.Empty;
        public IReadOnlyList<ProfileAddressViewModel> Addresses { get; set; } = Array.Empty<ProfileAddressViewModel>();
        public IReadOnlyList<ProfileOrderRowViewModel> CurrentOrders { get; set; } = Array.Empty<ProfileOrderRowViewModel>();
        public IReadOnlyList<ProfileOrderRowViewModel> OrderHistory { get; set; } = Array.Empty<ProfileOrderRowViewModel>();
        public IReadOnlyList<CustomerSite> OrderSites { get; set; } = [];
        public bool CanManageSiteOrders { get; set; }
        public string OrderScope { get; set; } = "mine";
        public string OrderSearch { get; set; } = string.Empty;
        public string OrderFilter { get; set; } = "all";
        public int AllOrderCount { get; set; }
        public int ActiveOrderCount { get; set; }
        public int DoneOrderCount { get; set; }
        public int OrderPage { get; set; } = 1;
        public int OrderPageCount { get; set; } = 1;
        public bool HasMoreOrders { get; set; }
        public string? StatusMessage { get; set; }
        public string? ErrorMessage { get; set; }
    }

    public class ProfileDetailsViewModel
    {
        [BindRequired, Required(ErrorMessage = "Презаредете профила преди запис.")]
        public string? ExpectedVersion { get; set; }

        [Required(ErrorMessage = "Името е задължително.")]
        [StringLength(100, ErrorMessage = "Името може да бъде до 100 символа.")]
        [Display(Name = "Име")]
        public string FirstName { get; set; } = string.Empty;

        [Required(ErrorMessage = "Фамилията е задължителна.")]
        [StringLength(100, ErrorMessage = "Фамилията може да бъде до 100 символа.")]
        [Display(Name = "Фамилия")]
        public string LastName { get; set; } = string.Empty;

        [Phone(ErrorMessage = "Въведете валиден телефон.")]
        [StringLength(40, ErrorMessage = "Телефонът може да бъде до 40 символа.")]
        [Display(Name = "Телефон")]
        public string? PhoneNumber { get; set; }

        [StringLength(250, ErrorMessage = "Адресът може да бъде до 250 символа.")]
        [Display(Name = "Адрес")]
        public string? AddressLine1 { get; set; }

        [StringLength(250, ErrorMessage = "Допълнението към адреса може да бъде до 250 символа.")]
        [Display(Name = "Допълнение към адреса")]
        public string? AddressLine2 { get; set; }

        [StringLength(100, ErrorMessage = "Градът може да бъде до 100 символа.")]
        [Display(Name = "Град")]
        public string? City { get; set; }

        [StringLength(20, ErrorMessage = "Пощенският код може да бъде до 20 символа.")]
        [Display(Name = "Пощенски код")]
        public string? PostalCode { get; set; }

        [StringLength(100, ErrorMessage = "Държавата може да бъде до 100 символа.")]
        [Display(Name = "Държава")]
        public string? Country { get; set; }

        public string Email { get; set; } = string.Empty;
    }

    public class AddressFormViewModel
    {
        public int? N { get; set; }
        [BindRequired, Required(ErrorMessage = "Презаредете адресите преди запис.")]
        public string? ExpectedVersion { get; set; }
        [BindRequired, Required(ErrorMessage = "Презаредете профила преди запис.")]
        public string? ExpectedAccountVersion { get; set; }

        [Required(ErrorMessage = "Името е задължително.")]
        [StringLength(100, ErrorMessage = "Името може да бъде до 100 символа.")]
        [Display(Name = "Име")]
        public string FirstName { get; set; } = string.Empty;

        [Required(ErrorMessage = "Фамилията е задължителна.")]
        [StringLength(100, ErrorMessage = "Фамилията може да бъде до 100 символа.")]
        [Display(Name = "Фамилия")]
        public string LastName { get; set; } = string.Empty;

        [Phone(ErrorMessage = "Въведете валиден телефон.")]
        [StringLength(40, ErrorMessage = "Телефонът може да бъде до 40 символа.")]
        [Display(Name = "Телефон")]
        public string? PhoneNumber { get; set; }

        [Required(ErrorMessage = "Имейлът е задължителен.")]
        [EmailAddress(ErrorMessage = "Въведете валиден имейл.")]
        [StringLength(256, ErrorMessage = "Имейлът може да бъде до 256 символа.")]
        [Display(Name = "Имейл")]
        public string Email { get; set; } = string.Empty;

        [Required(ErrorMessage = "Адресът е задължителен.")]
        [StringLength(250, ErrorMessage = "Адресът може да бъде до 250 символа.")]
        [Display(Name = "Адрес")]
        public string AddressLine1 { get; set; } = string.Empty;

        [StringLength(250, ErrorMessage = "Допълнението към адреса може да бъде до 250 символа.")]
        [Display(Name = "Допълнение към адреса")]
        public string? AddressLine2 { get; set; }

        [Required(ErrorMessage = "Градът е задължителен.")]
        [StringLength(100, ErrorMessage = "Градът може да бъде до 100 символа.")]
        [Display(Name = "Град")]
        public string City { get; set; } = string.Empty;

        [StringLength(20, ErrorMessage = "Пощенският код може да бъде до 20 символа.")]
        [Display(Name = "Пощенски код")]
        public string? PostalCode { get; set; }

        [Required(ErrorMessage = "Държавата е задължителна.")]
        [StringLength(100, ErrorMessage = "Държавата може да бъде до 100 символа.")]
        [Display(Name = "Държава")]
        public string Country { get; set; } = "България";

        [Display(Name = "Основен адрес")]
        public bool IsDefault { get; set; }
    }

    public class ProfileAddressViewModel
    {
        public int N { get; set; }
        public string FirstName { get; set; } = string.Empty;
        public string LastName { get; set; } = string.Empty;
        public string? PhoneNumber { get; set; }
        public string Email { get; set; } = string.Empty;
        public string AddressLine1 { get; set; } = string.Empty;
        public string? AddressLine2 { get; set; }
        public string City { get; set; } = string.Empty;
        public string? PostalCode { get; set; }
        public string Country { get; set; } = string.Empty;
        public bool IsDefault { get; set; }

        public string FullName => $"{FirstName} {LastName}".Trim();
        public string AddressText => string.Join(", ", new[] { AddressLine1, AddressLine2, City, PostalCode, Country }
            .Where(part => !string.IsNullOrWhiteSpace(part)));
    }

    public class ChangePasswordViewModel
    {
        [Required(ErrorMessage = "Текущата парола е задължителна.")]
        [DataType(DataType.Password)]
        [Display(Name = "Текуща парола")]
        public string CurrentPassword { get; set; } = string.Empty;

        [Required(ErrorMessage = "Новата парола е задължителна.")]
        [StringLength(100, MinimumLength = 6, ErrorMessage = "Паролата трябва да бъде поне 6 символа.")]
        [DataType(DataType.Password)]
        [Display(Name = "Нова парола")]
        public string NewPassword { get; set; } = string.Empty;

        [Required(ErrorMessage = "Потвърдете новата парола.")]
        [DataType(DataType.Password)]
        [Compare(nameof(NewPassword), ErrorMessage = "Паролите не съвпадат.")]
        [Display(Name = "Повтори новата парола")]
        public string ConfirmPassword { get; set; } = string.Empty;
    }

    public class DeleteAccountViewModel
    {
        [Required(ErrorMessage = "Въведете паролата си, за да потвърдите.")]
        [DataType(DataType.Password)]
        [Display(Name = "Парола")]
        public string Password { get; set; } = string.Empty;

        [Required(ErrorMessage = "Потвърждението е задължително.")]
        [Display(Name = "Потвърждавам")]
        public bool ConfirmDeletion { get; set; }
    }

    public sealed class ProfileOrderLineViewModel
    {
        public int ProductN { get; init; }
        public int? VariantN { get; init; }
        public string ProductName { get; init; } = string.Empty;
        public string? VariantName { get; init; }
        internal string? SnapshotSku { get; init; }
        internal string? CatalogSku { get; init; }
        public string? Sku => SnapshotSku ?? CatalogSku;
        public int Quantity { get; init; }
        public string ImageUrl { get; set; } = string.Empty;
    }

    public class ProfileOrderRowViewModel
    {
        public int N { get; set; }
        public string? SiteName { get; set; }
        public OrderStatus Status { get; set; }
        public decimal TotalAmount { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
        public int ItemCount { get; set; }
        public bool IsShared { get; set; }
        public bool IsCustom { get; set; }
        public IReadOnlyList<ProfileOrderLineViewModel> Lines { get; set; } = [];
        public int LineCount { get; set; }
        public int RemainingLineCount => Math.Max(0, LineCount - Lines.Count);
        public string StatusLabel { get; set; } = string.Empty;
        public string StatusCssClass { get; set; } = string.Empty;
    }

    public class ProfileOrderDetailViewModel
    {
        public CustomerAssistanceViewModel? Assistance { get; set; }
        public string DisplayName { get; set; } = string.Empty;
        public string LoginEmail { get; set; } = string.Empty;
        public string OrderScope { get; set; } = "mine";
        public string OrderSearch { get; set; } = string.Empty;
        public string OrderFilter { get; set; } = "all";
        public int OrderPage { get; set; } = 1;
        public bool IsShared { get; set; }
        public string? SiteName { get; set; }
        public int? InquiryN { get; set; }
        public string? OfferTerms { get; set; }
        public string? OfferDescription { get; set; }
        public IReadOnlyDictionary<(int ProductN, int? VariantN), string> Images { get; set; }
            = new Dictionary<(int, int?), string>();
        public string ImageUrlFor(OrderItem item) => item.IsService
            ? string.Empty : Images.GetValueOrDefault((item.ProductN, item.VariantN), string.Empty);
        public Order Order { get; set; } = null!;
        public string StatusLabel { get; set; } = string.Empty;
        public string StatusCssClass { get; set; } = string.Empty;
    }
}
