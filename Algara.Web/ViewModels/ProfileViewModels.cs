using Algara.Data.Models;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Algara.Web.Services.ExternalLogin;
using Algara.Web.Services.Checkout;
using Algara.Web.Localization;

namespace Algara.Web.ViewModels
{
    public class ProfileViewModel
    {
        public CustomerAssistanceViewModel? Assistance { get; set; }
        public string DisplayName { get; set; } = string.Empty;
        public string LoginEmail { get; set; } = string.Empty;
        public string? PendingEmail { get; set; }
        public ProfileDetailsViewModel Details { get; set; } = new();
        public ExternalLinkForm? ExternalLink { get; set; }
        public IReadOnlyList<ExternalLoginProvider> ExternalLinkedProviders { get; set; } = [];
        public ChangePasswordViewModel Password { get; set; } = new();
        public AddressFormViewModel Address { get; set; } = new();
        public DeleteAccountViewModel DeleteAccount { get; set; } = new();
        public bool MarketingConsent { get; set; }
        public IReadOnlyList<PolicyRecord> PolicyRecords { get; set; } = [];
        public string ActiveTab { get; set; } = "current";
        public bool ShowAddressModal { get; set; }
        public string AccountVersion { get; set; } = string.Empty;
        public string AddressBookVersion { get; set; } = string.Empty;
        public IReadOnlyList<ProfileAddressViewModel> Addresses { get; set; } = Array.Empty<ProfileAddressViewModel>();
        public IReadOnlyList<ProfileOrderRowViewModel> CurrentOrders { get; set; } = Array.Empty<ProfileOrderRowViewModel>();
        public IReadOnlyList<ProfileDocumentLink> Documents { get; set; } = [];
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
        [BindRequired, Required(ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.ProfileVersion))]
        public string? ExpectedVersion { get; set; }

        [Required(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.FirstRequired))]
        [StringLength(100, ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.FirstLength))]
        [Display(Name = "Име")]
        public string FirstName { get; set; } = string.Empty;

        [Required(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.LastRequired))]
        [StringLength(100, ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.LastLength))]
        [Display(Name = "Фамилия")]
        public string LastName { get; set; } = string.Empty;

        [Phone(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.PhoneInvalid))]
        [StringLength(40, ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.PhoneLength))]
        [Display(Name = "Телефон")]
        public string? PhoneNumber { get; set; }

        [StringLength(250, ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.StreetLength))]
        [Display(Name = "Адрес")]
        public string? AddressLine1 { get; set; }

        [StringLength(250, ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.ExtraLength))]
        [Display(Name = "Допълнение към адреса")]
        public string? AddressLine2 { get; set; }

        [StringLength(100, ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.CityLength))]
        [Display(Name = "Град")]
        public string? City { get; set; }

        [StringLength(20, ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.PostcodeLength))]
        [Display(Name = "Пощенски код")]
        public string? PostalCode { get; set; }

        [StringLength(100, ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.CountryLength))]
        [Display(Name = "Държава")]
        public string? Country { get; set; }

        public string Email { get; set; } = string.Empty;
    }

    public class AddressFormViewModel
    {
        public int? N { get; set; }
        [BindRequired, Required(ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.AddressVersion))]
        public string? ExpectedVersion { get; set; }
        [BindRequired, Required(ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.ProfileVersion))]
        public string? ExpectedAccountVersion { get; set; }

        [Required(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.FirstRequired))]
        [StringLength(100, ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.FirstLength))]
        [Display(Name = "Име")]
        public string FirstName { get; set; } = string.Empty;

        [Required(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.LastRequired))]
        [StringLength(100, ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.LastLength))]
        [Display(Name = "Фамилия")]
        public string LastName { get; set; } = string.Empty;

        [Phone(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.PhoneInvalid))]
        [StringLength(40, ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.PhoneLength))]
        [Display(Name = "Телефон")]
        public string? PhoneNumber { get; set; }

        [Required(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.EmailRequired))]
        [EmailAddress(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.EmailInvalid))]
        [StringLength(256, ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.EmailLength))]
        [Display(Name = "Имейл")]
        public string Email { get; set; } = string.Empty;

        [Required(ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.StreetRequired))]
        [StringLength(250, ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.StreetLength))]
        [Display(Name = "Адрес")]
        public string AddressLine1 { get; set; } = string.Empty;

        [StringLength(250, ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.ExtraLength))]
        [Display(Name = "Допълнение към адреса")]
        public string? AddressLine2 { get; set; }

        [Required(ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.CityRequired))]
        [StringLength(100, ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.CityLength))]
        [Display(Name = "Град")]
        public string City { get; set; } = string.Empty;

        [StringLength(20, ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.PostcodeLength))]
        [Display(Name = "Пощенски код")]
        public string? PostalCode { get; set; }

        [Required(ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.CountryRequired))]
        [StringLength(100, ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.CountryLength))]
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
        [Required(ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.CurrentRequired))]
        [DataType(DataType.Password)]
        [Display(Name = "Текуща парола")]
        public string CurrentPassword { get; set; } = string.Empty;

        [Required(ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.NewRequired))]
        [StringLength(100, MinimumLength = 6, ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.PasswordLength))]
        [DataType(DataType.Password)]
        [Display(Name = "Нова парола")]
        public string NewPassword { get; set; } = string.Empty;

        [Required(ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.RepeatRequired))]
        [DataType(DataType.Password)]
        [Compare(nameof(NewPassword), ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.Mismatch))]
        [Display(Name = "Повтори новата парола")]
        public string ConfirmPassword { get; set; } = string.Empty;
    }

    public class DeleteAccountViewModel
    {
        [Required(ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.DeletionPassword))]
        [DataType(DataType.Password)]
        [Display(Name = "Парола")]
        public string Password { get; set; } = string.Empty;

        [Required(ErrorMessageResourceType = typeof(ProfileSettingsResources), ErrorMessageResourceName = nameof(ProfileSettingsResources.DeletionConfirmation))]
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

    public sealed record ProfileDocumentLink(int OrderN, int N, string Number, decimal Total, bool Invoice, bool Combined);

    public sealed record ProfileDocumentPage(int N, bool Print, Admin.SalesDocumentPage? Receipt = null,
        Admin.InvoicePreview? Invoice = null);

    public class ProfileOrderDetailViewModel
    {
        public CustomerPaymentSummary? Payment { get; set; }
        public CustomerExpiryNotice? Expiry { get; set; }
        public IReadOnlyList<ProfileDocumentLink> Documents { get; set; } = [];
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
