using Algara.Data.Models;
using Algara.Web.Services.Warehouse;

namespace Algara.Web.ViewModels.Admin;

public sealed record InvoiceParty(string Name, string? RegistrationType, string? RegistrationNumber,
    string? VatNumber, string? City, string? Address)
{
    public static InvoiceParty From(Partner partner) => new(partner.SiteName, partner.RegistrationType,
        partner.RegistrationNumber, partner.VatNumber, partner.City, partner.Address);
}

public sealed record InvoiceSource(int N, int OrderN, string Number, DateOnly DocumentDate, decimal DepositAtIssue);

public sealed class InvoicePreview
{
    public required InvoiceSource Receipt { get; init; }
    public required InvoiceDraftTotals Totals { get; init; }
    public required int CompanyN { get; init; }
    public required InvoiceParty Issuer { get; init; }
    public InvoiceParty? Recipient { get; init; }
    public int? RecipientN { get; init; }
    public int? BillingPartnerN { get; init; }
    public string? RecipientSearch { get; init; }
    public List<WarehouseOption> Matches { get; init; } = [];
    public string? RequestedDetails { get; init; }
    public required string Store { get; init; }
    public required string[] CreditNumbers { get; init; }
    public DateOnly InvoiceDate { get; init; }
    public DateOnly? DueOn { get; init; }
    public string? Number { get; init; }
    public string? IssuedBy { get; init; }
    public int? MethodN { get; init; }
    public string? PaymentMethod { get; init; }
    public List<WarehouseOption> Methods { get; init; } = [];
    public long? LastNumber { get; init; }
    public string? IssueToken { get; set; }
    public string? Error { get; set; }
}
