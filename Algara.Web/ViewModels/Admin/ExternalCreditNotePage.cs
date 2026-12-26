namespace Algara.Web.ViewModels.Admin;

public sealed record ExternalNoteReference(int N, string Number, DateOnly Date, decimal Total, int? OrderN = null);

// Total amounts on credit notes are signed. The order and payments are shown as they stand today.
public sealed record ExternalCreditNotePage(
    CreditNotePreview Note, long LastNumber, decimal SourceTotal, bool SourceExternal,
    int? SaleN, string? SaleNumber, long? PaymentN, decimal OrderTotal, decimal Paid,
    decimal? ToInvoice, ExternalNoteReference[] OtherNotes,
    string? Token = null, int? InvoiceN = null, string? FileName = null, DateTime? RegisteredAtUtc = null,
    decimal? ReceiptTotal = null, decimal? ReceiptAfterCredit = null, decimal DebitedAmount = 0m);
