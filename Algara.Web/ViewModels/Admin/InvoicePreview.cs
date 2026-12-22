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

public abstract class InvoicePage
{
    public abstract int OrderN { get; }
    public abstract DateOnly TaxDate { get; }
    public required InvoiceDraftTotals Totals { get; init; }
    public required int CompanyN { get; init; }
    public required InvoiceParty Issuer { get; init; }
    public InvoiceParty? Recipient { get; init; }
    public int? RecipientN { get; init; }
    public int? BillingPartnerN { get; init; }
    public string? RecipientSearch { get; init; }
    public List<WarehouseOption> Matches { get; init; } = [];
    public string? RequestedDetails { get; init; }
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
    public string? Conflict { get; init; }
}

public sealed record AdvancePayment(long N, int OrderN, DateOnly PaidOn, decimal Amount, bool Transferred = false);
public sealed record AdvanceDeduction(int InvoiceN, string Number, DateOnly InvoiceDate,
    decimal Net, decimal Vat, decimal Total);

public sealed class AdvancePreview : InvoicePage
{
    public required AdvancePayment Payment { get; init; }
    public required string Name { get; init; }
    public override int OrderN => Payment.OrderN;
    public override DateOnly TaxDate => Payment.PaidOn;
    public WarehouseOption? FinalInvoice { get; set; }
    public bool RequiresReview { get; set; }
}

public sealed class InvoicePreview : InvoicePage
{
    public required InvoiceSource Receipt { get; init; }
    public required string Store { get; init; }
    public required string[] CreditNumbers { get; init; }
    public override int OrderN => Receipt.OrderN;
    public override DateOnly TaxDate => Receipt.DocumentDate;
    public AdvanceDeduction[] Deductions { get; init; } = [];
    public AdvancePayment[] UnbilledPayments { get; init; } = [];
    public bool NeedsAdvanceCheck => UnbilledPayments.Length > 0 ||
        Receipt.DepositAtIssue > Deductions.Sum(d => d.Total);
    public bool NoExternalAdvance { get; init; }
}
