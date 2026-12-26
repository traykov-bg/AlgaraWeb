namespace Algara.Web.ViewModels.Admin;

public sealed record CreditInvoiceSources(string CompanyName, bool Advances, int? OrderN, string? Search,
    int Page, int PageSize, int Count, List<CreditInvoiceSource> Rows);

// Available is the gross limit for a new operation. Pending links reuse an existing receipt
// or refund, even when that correction has consumed the entire remaining invoice amount.
public sealed record CreditInvoiceSource(int InvoiceN, string Number, DateOnly Date, string? Recipient,
    int OrderN, int? ReceiptN, string? ReceiptNumber, string? Store, long? PaymentN,
    decimal Total, decimal Available, List<CreditNoteLink> Pending, bool Combined = false);
