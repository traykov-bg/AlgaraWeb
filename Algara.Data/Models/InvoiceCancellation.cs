namespace Algara.Data.Models;

// One terminal action per original. A duplicate retains an independent valid document.
public sealed class InvoiceCancellation
{
    public int InvoiceN { get; set; }
    public Invoice Invoice { get; set; } = null!;
    public int? ReplacementN { get; set; }
    public Invoice? Replacement { get; set; }
    public int? RetainedN { get; set; }
    public Invoice? Retained { get; set; }
    public Guid SubmissionId { get; set; }
    public string Fingerprint { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Reason { get; set; } = "";
    public bool InJournal { get; set; }
    public DateOnly ActedOn { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public string ActorId { get; set; } = "";
    public string ActorName { get; set; } = "";
    public List<ReceiptReplacement> Receipts { get; set; } = [];
}

public sealed class ReceiptReplacement
{
    public int DocumentN { get; set; }
    public Document Document { get; set; } = null!;
    public int ReplacementN { get; set; }
    public Document Replacement { get; set; } = null!;
    public int InvoiceN { get; set; }
    public InvoiceCancellation Cancellation { get; set; } = null!;
}
