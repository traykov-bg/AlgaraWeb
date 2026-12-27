namespace Algara.Data.Models;

// A sale billed before handover. The billing party is frozen on Invoice, the selected
// recipient (possibly a site of that party) is also needed on the future receipt.
public sealed class StandaloneInvoice
{
    // All versions share the original invoice's ledger. Each payment retains its actual invoice.
    public int? LedgerN { get; set; }
    public int InvoiceN { get; set; }
    public Invoice Invoice { get; set; } = null!;
    public int RecipientN { get; set; }
    public decimal DebitedAmount { get; set; }
    public string RecipientSnapshot { get; set; } = "";
    public Document? Receipt { get; set; }
    public List<StandalonePayment> Payments { get; set; } = [];
}

public sealed class StandalonePayment
{
    public long N { get; set; }
    public int InvoiceN { get; set; }
    public StandaloneInvoice StandaloneInvoice { get; set; } = null!;
    public Guid SubmissionId { get; set; }
    public decimal Amount { get; set; }
    public int MethodN { get; set; }
    public string MethodName { get; set; } = "";
    public DateOnly PaidOn { get; set; }
    public DateTime RecordedAtUtc { get; set; }
    public string ActorId { get; set; } = "";
    public string ActorName { get; set; } = "";
    public string Location { get; set; } = "";
    public string? Note { get; set; }
}
