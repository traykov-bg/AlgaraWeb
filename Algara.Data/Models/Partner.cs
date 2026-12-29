using System.ComponentModel.DataAnnotations.Schema;

namespace Algara.Data.Models;

public enum PartnerKind { Person = 0, CompanySite = 1, GeneralCustomer = 2 }

public class Partner
{
    public int N { get; set; }
    public string Code { get; set; } = string.Empty;
    public string SiteName { get; set; } = string.Empty;
    public string NormalizedSiteName { get; set; } = string.Empty;
    // A company is also a site. Every site points directly to its titular partner.
    public int? CompanyPartnerN { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public Partner? Company { get; set; }
    public string? CountryCode { get; set; }
    public string? RegistrationType { get; set; }
    public string? RegistrationNumber { get; set; }
    public string? VatNumber { get; set; }
    public int GroupN { get; set; }
    public PartnerGroup? Group { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? ContactPerson { get; set; }
    public string? City { get; set; }
    public string? Address { get; set; }
    public string? Notes { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string? TransferBank { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string? TransferBic { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string? TransferIban { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string? TransferRecipient { get; set; }
    public int DeferredPaymentDays { get; set; }
    public bool DepositExempt { get; set; }
    public bool IsActive { get; set; } = true;
    // Only the verified account-linking workflow can enable this permission for a specific customer/site.
    public bool AllowAccountLinks { get; set; }
    public byte[] RowVersion { get; set; } = [];

    [NotMapped]
    public string DisplayName => SiteName;

    [NotMapped]
    public bool IsCompany => CompanyPartnerN == N;

    // Preserve the historic order snapshot classification (both are orderable sites).
    [NotMapped]
    public PartnerKind Kind => CompanyPartnerN.HasValue ? PartnerKind.CompanySite : PartnerKind.Person;
}
