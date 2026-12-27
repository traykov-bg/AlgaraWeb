namespace Algara.Data.Models;

public enum InvoiceLineType
{
    Sale = 1,
    Advance = 2,
    AdvanceDeduction = 3,
    Credit = 4,
    Debit = 5,
    AdditionalService = 6
}

public sealed class InvoiceLineTypeDefinition
{
    public InvoiceLineType N { get; set; }
    public string Name { get; set; } = string.Empty;
}

// Information shared by all lines of an advance, credit note or debit note.
// DocumentN identifies the credit receipt on a credit or the sale receipt on a debit.
public sealed class InvoiceDetail
{
    public bool IsCancelled { get; set; }
    public int InvoiceN { get; set; }
    public Invoice Invoice { get; set; } = null!;
    public int CompanyN { get; set; }
    public int InvoiceTypeN { get; set; }
    public int? SourceInvoiceN { get; set; }
    public Invoice? SourceInvoice { get; set; }
    public string? SourceNumber { get; set; }
    public DateOnly? SourceDate { get; set; }
    public int? OrderN { get; set; }
    public Order? Order { get; set; }
    public int? DocumentN { get; set; }
    public Document? Document { get; set; }
    public string? DocumentNumber { get; set; }
    public long? PaymentN { get; set; }
    public OrderPayment? Payment { get; set; }
    public string? Reason { get; set; }
    public decimal? DueBefore { get; set; }
    public ExternalCreditNoteFile? CreditFile { get; set; }
    public ExternalAdvanceFile? AdvanceFile { get; set; }
}

public sealed class InvoiceItemDetail
{
    public int InvoiceItemN { get; set; }
    public InvoiceItem InvoiceItem { get; set; } = null!;
    public decimal? PreviousPrice { get; set; }
    public decimal? NewPrice { get; set; }
    public decimal? PreviousTotal { get; set; }
    // Snapshot of issued advance credits used to calculate the signed deduction.
    public string? CreditNotes { get; set; }
}
