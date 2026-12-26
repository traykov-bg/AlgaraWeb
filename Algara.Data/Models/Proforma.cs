namespace Algara.Data.Models;

// The original order is part of the issued document. Acceptance of a standalone
// proforma links a new order later without editing the invoice or its printed data.
public sealed class Proforma
{
    public int InvoiceN { get; set; }
    public Invoice Invoice { get; set; } = null!;
    public int RecipientN { get; set; }
    public string RecipientSnapshot { get; set; } = "";
    public string Kind { get; set; } = "Full";
    public int? OrderN { get; set; }
    public int? ConvertedOrderN { get; set; }
    public Order? ConvertedOrder { get; set; }
    public decimal OrderTotal { get; set; }
    public decimal PaidAtIssue { get; set; }
    public string? Remarks { get; set; }
}
