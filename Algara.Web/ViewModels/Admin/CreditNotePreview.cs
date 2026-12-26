namespace Algara.Web.ViewModels.Admin;

// Only the values reviewed on screen travel from the source documents to the issued copy.
public sealed record CreditNotePreview(
    int CompanyN, int PartnerN, InvoiceParty Issuer, InvoiceParty Recipient,
    int OrderN, int SourceInvoiceN, string SourceNumber, DateOnly SourceDate,
    int? DocumentN, string? DocumentNumber, int? SourceInvoiceItemN, long? RefundN,
    DateOnly InvoiceDate, DateOnly TaxDate, string Reason,
    string Name, string? Specification, string Unit, int Quantity, decimal VatRate,
    decimal Net, decimal Vat, decimal Total, int? PayType, string? PaymentMethod,
    string? Number = null, string? IssuedBy = null)
{
    public int? AdvanceItemN { get; init; }
    public bool IsService { get; init; }
    public int? ProductN { get; init; }
    public int? VariantN { get; init; }
    public string? Sku { get; init; }
}

public sealed record CreditNotePage(CreditNotePreview Note, string? Token = null, SalesDocumentPage? Receipt = null);
