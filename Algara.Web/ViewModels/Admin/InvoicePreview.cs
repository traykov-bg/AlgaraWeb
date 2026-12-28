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

public abstract record InvoicePage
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
public sealed record AdvanceCredit(int InvoiceN, string Number, DateOnly InvoiceDate,
    decimal Net, decimal Vat, decimal Total);

public sealed record AdvanceDeduction(int InvoiceN, string Number, DateOnly InvoiceDate,
    decimal Net, decimal Vat, decimal Total, AdvanceCredit[]? CreditNotes = null)
{
    public int SourceInvoiceItemN { get; init; }
    public decimal RemainingNet => Net + (CreditNotes?.Sum(c => c.Net) ?? 0m);
    public decimal RemainingVat => Vat + (CreditNotes?.Sum(c => c.Vat) ?? 0m);
    public decimal RemainingTotal => Total + (CreditNotes?.Sum(c => c.Total) ?? 0m);

    public bool IsValid(DateOnly today) =>
        InvoiceN > 0 && !string.IsNullOrWhiteSpace(Number) && InvoiceDate <= today &&
        Total > 0 && Net >= 0 && Vat >= 0 && Net + Vat == Total &&
        (CreditNotes == null || CreditNotes.All(c => c.InvoiceN > 0 && c.InvoiceN != InvoiceN &&
            !string.IsNullOrWhiteSpace(c.Number) && c.InvoiceDate >= InvoiceDate && c.InvoiceDate <= today &&
            c.Net <= 0 && c.Vat <= 0 && c.Total < 0 && c.Net + c.Vat == c.Total)) &&
        RemainingNet >= 0 && RemainingVat >= 0;
}

public sealed record ExternalAdvancePage(AdvancePreview Draft, int? ReceiptN, string? ReceiptNumber,
    DateOnly LatestDate, decimal SaleTotal, decimal OtherAdvances, int? MethodN);

public sealed record ExternalAdvanceInfo(int InvoiceN, string FileName, DateTime RegisteredAtUtc,
    int? ReceiptN, string? ReceiptNumber);

public sealed record AdvancePreview : InvoicePage
{
    public ExternalAdvanceInfo? External { get; set; }
    public required AdvancePayment Payment { get; init; }
    public required string Name { get; init; }
    public override int OrderN => Payment.OrderN;
    public override DateOnly TaxDate => Payment.PaidOn;
    public WarehouseOption? FinalInvoice { get; set; }
    public bool RequiresReview { get; set; }
    public AdvanceCredit[] CreditNotes { get; set; } = [];
    public decimal RemainingTotal => Totals.Total + CreditNotes.Sum(c => c.Total);
}

public sealed record ExternalSaleCredit(int N, string Number, DateOnly Date, string? Reason, DocumentItem Item)
{
    public int ItemN => Item.SourceDocumentItemN!.Value;
    public string Name => Item.Name;
    public int Quantity => Item.Quantity;
    public bool ValueOnly => Item.ValueOnly;
    public decimal Amount => Item.SaleLineTotal;
}

public sealed record ExternalSalePage(InvoicePreview Draft, ExternalSaleCredit[] Credits, decimal CurrentTotal, decimal Paid);

public sealed record ExternalSaleInfo(int InvoiceN, string FileName, DateTime RegisteredAtUtc,
    ExternalSaleCredit[] Credits, decimal CurrentTotal, decimal Paid, decimal ReceiptTotal, bool CreditsVerified);

public sealed record InvoicePart(InvoiceSource Receipt, string Store, string[] CreditNumbers,
    InvoiceDraftLine[] Lines, AdvanceDeduction[] Deductions, decimal Paid = 0,
    AdvancePayment[]? UnbilledPayments = null, bool NoExternalAdvance = false)
{
    public decimal Sale => Lines.Sum(l => l.Total);
    public decimal Due => Math.Max(0, Sale - Paid);
}

public sealed record InvoicePreview : InvoicePage
{
    public HashSet<int> CancelledReceipts { get; internal set; } = [];
    public InvoicePart[] Parts { get; init; } = [];
    public bool Combined => Parts.Length > 1;
    public InvoicePart[] Groups => Combined ? Parts :
        [new(Receipt, Store, CreditNumbers, Totals.Lines.ToArray(), Deductions)];
    public ExternalSaleInfo? External { get; set; }
    public required InvoiceSource Receipt { get; init; }
    public required string Store { get; init; }
    public required string[] CreditNumbers { get; init; }
    public override int OrderN => Receipt.OrderN;
    public DateOnly? HistoricalTaxDate { get; init; }
    public override DateOnly TaxDate => Combined ? Parts.Max(p => p.Receipt.DocumentDate)
        : HistoricalTaxDate ?? Receipt.DocumentDate;
    public AdvanceDeduction[] Deductions { get; init; } = [];
    public AdvancePayment[] UnbilledPayments { get; init; } = [];
    // Historic deposits were covered by the original invoices even if refunded later.
    public bool NeedsAdvanceCheck => UnbilledPayments.Length > 0 ||
        Receipt.DepositAtIssue > Deductions.Sum(d => d.Total);
    public bool NoExternalAdvance { get; init; }
}
