namespace Algara.Data.Models;

public sealed class Invoice
{
    public int N { get; set; }
    public int CompanyN { get; set; }
    public int PartnerN { get; set; }
    public int InvoiceTypeN { get; set; }
    public int InvoiceNumberN { get; set; }
    public string Number { get; set; } = "";
    public bool IsSupplierNumber { get; set; }
    public DocumentDirection Direction { get; set; }
    public string Status { get; set; } = "Issued";
    public DateOnly InvoiceDate { get; set; }
    public DateOnly TaxDate { get; set; }
    public DateOnly? DueOn { get; set; }
    public string IssuerSnapshot { get; set; } = "";
    public string PartnerSnapshot { get; set; } = "";
    public int? PayType { get; set; }
    public string? PaymentMethod { get; set; }
    public decimal NetAmount { get; set; }
    public decimal VatAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public Guid SubmissionId { get; set; }
    public string ActorId { get; set; } = "";
    public string ActorName { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    public string? UpdateById { get; set; }
    public List<InvoiceItem> Items { get; set; } = [];
    public List<InvoiceHistory> History { get; set; } = [];
    public List<InvoiceReceipt> Receipts { get; set; } = [];
    public InvoiceDetail? Details { get; set; }
    public SupplierInvoiceDetail? Supplier { get; set; }
    public Proforma? Proforma { get; set; }
    public StandaloneInvoice? Standalone { get; set; }
}

public sealed class ExternalCreditNoteFile
{
    public int InvoiceN { get; set; }
    public InvoiceDetail Details { get; set; } = null!;
    public string FileName { get; set; } = "";
    public byte[] Contents { get; set; } = [];
}

// Only externally issued advances have an original. Keep its bytes out of register queries.
public sealed class ExternalAdvanceFile
{
    public int InvoiceN { get; set; }
    public InvoiceDetail Details { get; set; } = null!;
    public string FileName { get; set; } = "";
    public byte[] Contents { get; set; } = [];
}

public sealed class InvoiceReceipt
{
    public bool IsCancelled { get; set; }
    public DateOnly? DocumentDate { get; set; }
    public int InvoiceN { get; set; }
    public int DocumentN { get; set; }
    public int OrderN { get; set; }
    public string Number { get; set; } = "";
    public string Store { get; set; } = "";
    public string CreditNumbers { get; set; } = "[]";
    public decimal DepositAtIssue { get; set; }
    public Invoice Invoice { get; set; } = null!;
    public Document Document { get; set; } = null!;
    public ExternalSaleFile? ExternalFile { get; set; }
}

public sealed class ExternalSaleFile
{
    public int InvoiceN { get; set; }
    public int DocumentN { get; set; }
    public InvoiceReceipt Receipt { get; set; } = null!;
    public string FileName { get; set; } = "";
    public byte[] Contents { get; set; } = [];
}

public sealed class InvoiceItem
{
    public bool IsCancelled { get; set; }
    public InvoiceLineType LineType { get; set; } = InvoiceLineType.Sale;
    public int? SourceInvoiceItemN { get; set; }
    public InvoiceItem? SourceInvoiceItem { get; set; }
    public InvoiceItemDetail? Details { get; set; }
    public int? ReceiptDocumentN { get; set; }
    public int N { get; set; }
    public int InvoiceN { get; set; }
    public int? DocumentItemN { get; set; }
    public int? ProductN { get; set; }
    public int? ProformaN { get; set; }
    public Proforma? Proforma { get; set; }
    public int? StandaloneInvoiceN { get; set; }
    public StandaloneInvoice? StandaloneInvoice { get; set; }
    public int? SupplierInvoiceN { get; set; }
    public SupplierInvoiceDetail? SupplierInvoice { get; set; }
    // Preserve the actual catalog or agreed price before discount for later stock issue.
    public decimal? GrossUnitPrice { get; set; }
    public int? VariantN { get; set; }
    public string Name { get; set; } = "";
    public string? Sku { get; set; }
    public string? Specification { get; set; }
    public string Unit { get; set; } = "";
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal Discount { get; set; }
    public decimal VatRate { get; set; }
    public decimal NetAmount { get; set; }
    public decimal VatAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public bool Adjusted { get; set; }
    public bool IsService { get; set; }
    public Invoice Invoice { get; set; } = null!;
}

public sealed class InvoiceHistory
{
    public long N { get; set; }
    public int InvoiceN { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public string ActorId { get; set; } = "";
    public string ActorName { get; set; } = "";
    public string Action { get; set; } = "";
    public string? Details { get; set; }
    public Invoice Invoice { get; set; } = null!;
}
