using System.ComponentModel.DataAnnotations;
using Algara.Data.Models;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Algara.Web.ViewModels.Admin;

public sealed class CustomerDossierViewModel
{
    public CustomerProfileViewModel Customer { get; set; } = new();
    public List<CustomerAddressViewModel> Addresses { get; set; } = [];
    public int AddressPage { get; set; } = 1;
    public int AddressCount { get; set; }
    public bool HasMoreAddresses { get; set; }
    public List<CustomerMembershipViewModel> Memberships { get; set; } = [];
    public bool CanManageSiteMembershipAccess { get; set; }
    public List<CustomerOrderViewModel> Orders { get; set; } = [];
    public int OrderPage { get; set; } = 1;
    public int OrderCount { get; set; }
    public bool HasMoreOrders { get; set; }
    public List<CustomerHistoryViewModel> History { get; set; } = [];
    public int HistoryPage { get; set; } = 1;
    public bool HasMoreHistory { get; set; }
    public List<CustomerHistoryViewModel> Notes { get; set; } = [];
    public int NotePage { get; set; } = 1;
    public int NoteCount { get; set; }
    public bool HasMoreNotes { get; set; }
    public bool CanViewOrders { get; set; }
    public bool CanViewPartners { get; set; }
    public bool CanViewHistory { get; set; }
    public bool CanAddNotes { get; set; }
    public bool CanManageLinks { get; set; }
    public bool CanSendAccountEmails { get; set; }
    public bool CanViewEmailHistory { get; set; }
    public bool CanPreviewCustomer { get; set; }
    public bool CanAssistCustomer { get; set; }
    public string AssistanceAccountVersion { get; set; } = string.Empty;
    public bool CanEditProfile { get; set; }
    public bool CanManageAddresses { get; set; }
    public bool CanUnlock { get; set; }
    public bool CanSuspendAccess { get; set; }
    public bool CanRestoreAccess { get; set; }
    public bool CanViewSessions { get; set; }
    public bool CanRevokeSessions { get; set; }
    public bool CanResetPassword { get; set; }
    public bool IsProtectedStaffTarget { get; set; }
    public CustomerProfileEditForm ProfileForm { get; set; } = new();
    public CustomerPasswordResetForm PasswordForm { get; set; } = new();
    public CustomerAddressEditForm AddressForm { get; set; } = new();
    public CustomerAddressActionForm AddressActionForm { get; set; } = new();
    public CustomerManagementActionForm UnlockForm { get; set; } = new();
    public CustomerManagementActionForm AccessForm { get; set; } = new();
    public CustomerManagementActionForm RevokeAllForm { get; set; } = new();
    public CustomerSessionActionForm SessionForm { get; set; } = new();
    public List<CustomerSessionViewModel> Sessions { get; set; } = [];
    public CustomerAccountEmailForm EmailForm { get; set; } = new();
    public List<AccountEmailHistoryViewModel> EmailHistory { get; set; } = [];
    public string? PartnerSearch { get; set; }
    public int PartnerPage { get; set; } = 1;
    public bool HasMorePartners { get; set; }
    public List<CustomerPartnerViewModel> PartnerChoices { get; set; } = [];
    public CustomerPartnerViewModel? SelectedPartner { get; set; }
    public int? SelectedPartnerOrderCount { get; set; }
    public CustomerNoteForm NoteForm { get; set; } = new();
    public CustomerLinkForm LinkForm { get; set; } = new();
    public CustomerUnlinkForm UnlinkForm { get; set; } = new();
}

// Deliberately separate from ApplicationUser: credentials and session identifiers
// must never become properties of the dossier's view model.
public sealed class CustomerProfileViewModel
{
    public int N { get; set; }
    public string UserName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string Email { get; set; } = string.Empty;
    public string? PhoneNumber { get; set; }
    public bool IsActive { get; set; }
    public bool EmailConfirmed { get; set; }
    public bool RequireEmailConfirmation { get; set; }
    public DateTime? AccessSuspendedAtUtc { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? LastLoginDate { get; set; }
    public DateTime? LockoutUntil { get; set; }
    public int FailedLoginAttempts { get; set; }
    public string? AddressLine1 { get; set; }
    public string? AddressLine2 { get; set; }
    public string? City { get; set; }
    public string? PostalCode { get; set; }
    public string? Country { get; set; }
}

public sealed class CustomerAddressViewModel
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
}

public sealed class CustomerPartnerViewModel
{
    public int N { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int? CompanyPartnerN { get; set; }
    public string? CompanyName { get; set; }
    public string? CompanyLabel => CompanyPartnerN == N ? "Фирма" : CompanyName;
    public string? RegistrationType { get; set; }
    public string? RegistrationNumber { get; set; }
    public string? RegistrationLabel => string.IsNullOrWhiteSpace(RegistrationNumber) ? null :
        (RegistrationType switch { "EIK" => "ЕИК", "BULSTAT" => "БУЛСТАТ", _ => "Рег. №" }) + " " + RegistrationNumber;
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? City { get; set; }
    public string? Address { get; set; }
    public bool IsActive { get; set; }
    public bool AllowAccountLinks { get; set; }
    public string RowVersion { get; set; } = string.Empty;
}

public sealed class CustomerOrderViewModel
{
    public int N { get; set; }
    public string? FirstProductName { get; set; }
    public OrderStatus Status { get; set; }
    public decimal TotalAmount { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class CustomerHistoryViewModel
{
    public long N { get; set; }
    public string Action { get; set; } = string.Empty;
    public string ActorName { get; set; } = string.Empty;
    public DateTime OccurredAtUtc { get; set; }
    public string? Reason { get; set; }
    public string? VerificationMethod { get; set; }
    public string? Note { get; set; }
    public string? BeforePartner { get; set; }
    public string? AfterPartner { get; set; }
    public List<CustomerHistoryFieldChange> Changes { get; set; } = [];
}

public sealed class CustomerHistoryFieldChange
{
    public string Label { get; set; } = string.Empty;
    public string Before { get; set; } = string.Empty;
    public string After { get; set; } = string.Empty;
}

public sealed class CustomerNoteForm
{
    [BindRequired, Required] public string? ExpectedAccountVersion { get; set; }
    [Required(ErrorMessage = "Въведете бележка."), StringLength(4000)]
    public string? Note { get; set; }
}

public sealed class CustomerAccountEmailForm
{
    [BindRequired, Required] public string? ExpectedAccountVersion { get; set; }
    [Required(ErrorMessage = "Запишете основание за изпращането."), StringLength(2000)]
    public string? Reason { get; set; }
}

public sealed class AccountEmailHistoryViewModel
{
    public string ActorName { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public DateTime OccurredAtUtc { get; set; }
    public string? DeliveryState { get; set; }
}

public sealed class CustomerLinkForm
{
    [Range(1, int.MaxValue)] public int PartnerN { get; set; }
    [BindRequired, Required] public string? ExpectedAccountVersion { get; set; }
    [BindRequired, Required] public string? ExpectedLinkVersion { get; set; }
    [BindRequired, Required] public string? ExpectedPartnerVersion { get; set; }
    public bool ConfirmedSpecificPartner { get; set; }
    public bool ConfirmedCustomerRequest { get; set; }
    [Required(ErrorMessage = "Изберете начин на проверка."), RegularExpression("in_person|known_contact|documented_request")]
    public string? VerificationMethod { get; set; }
    [Required(ErrorMessage = "Запишете основанието и извършената проверка."), StringLength(2000)]
    public string? Reason { get; set; }
}

public sealed record CustomerMembershipViewModel(CustomerPartnerViewModel Partner, string LinkVersion,
    bool CanViewSiteOrders, bool CanManageSiteOrderAccess);

public sealed class StaffSiteAccessForm
{
    [Range(1, int.MaxValue)] public int PartnerN { get; set; }
    [BindRequired, Required] public string? ExpectedAccountVersion { get; set; }
    [BindRequired, Required] public string? ExpectedLinkVersion { get; set; }
    [BindRequired] public bool ViewAll { get; set; }
    [BindRequired] public bool ManageAccess { get; set; }
}

public sealed class CustomerUnlinkForm
{
    [Range(1, int.MaxValue)] public int PartnerN { get; set; }
    [BindRequired, Required] public string? ExpectedAccountVersion { get; set; }
    [BindRequired, Required] public string? ExpectedLinkVersion { get; set; }
    [Required(ErrorMessage = "Запишете основание за прекратяване на връзката."), StringLength(2000)]
    public string? Reason { get; set; }
}

public sealed class PartnerLinkedAccountViewModel
{
    public int N { get; set; }
    public string UserName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public bool IsActive { get; set; }
}
