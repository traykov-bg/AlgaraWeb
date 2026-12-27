namespace Algara.Data.Models;

// The signed stock movement stays on the credit receipt row. These are the exact
// commercial amounts removed from the delivery, including prior price corrections.
public sealed class SupplierReturnLine
{
    public int DocumentItemN { get; set; }
    public DocumentItem DocumentItem { get; set; } = null!;
    public int? InvoiceItemN { get; set; }
    public InvoiceItem? InvoiceItem { get; set; }
    public decimal NetAmount { get; set; }
    public decimal VatAmount { get; set; }
}

// One non-cash settlement reduces an outstanding claim and a payable together.
public sealed class SupplierOffset
{
    public long N { get; set; }
    public int? DocumentN { get; set; }
    public int? InvoiceN { get; set; }
    public int? TargetDocumentN { get; set; }
    public int? TargetInvoiceN { get; set; }
    public Document Document { get; set; } = null!;
    public Invoice Invoice { get; set; } = null!;
    public Document TargetDocument { get; set; } = null!;
    public Invoice TargetInvoice { get; set; } = null!;
    public decimal Amount { get; set; }
    public Guid SubmissionId { get; set; }
    public DateOnly PaidOn { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public string ActorId { get; set; } = "";
    public string ActorName { get; set; } = "";
    public string? Note { get; set; }
}
