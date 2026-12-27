namespace Algara.Data.Models;

// Goods are payable on delivery. Only a separate expense invoice opens a new balance.
public sealed class SupplierInvoiceDetail
{
    public int InvoiceN { get; set; }
    public Invoice Invoice { get; set; } = null!;
    public bool IsExpense { get; set; }
    public int? SourceInvoiceN { get; set; }
    public Invoice? SourceInvoice { get; set; }
    // A linked credit confirms a physical return already deducted from the delivery.
    public int? ReturnDocumentN { get; set; }
    public Document? ReturnDocument { get; set; }
    public string? Reason { get; set; }
    public string? FileName { get; set; }
    public byte[]? Contents { get; set; }
}
