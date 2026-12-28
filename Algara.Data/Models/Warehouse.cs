namespace Algara.Data.Models;

public sealed class StoreStock
{
    public int N { get; set; }
    public int StoreN { get; set; }
    public int ProductN { get; set; }
    public int Quantity { get; set; }
    public int ReservedQuantity { get; set; }
    public int? VariantN { get; set; }
    public decimal StockValue { get; set; }
    public Store Store { get; set; } = null!;
    public Product Product { get; set; } = null!;
    public ProductVariant? Variant { get; set; }
    public byte[] RowVersion { get; set; } = [];
}

public sealed class StoreReservation
{
    public long N { get; set; }
    public int StoreStockN { get; set; }
    public int OrderItemN { get; set; }
    public int Quantity { get; set; }
    public StoreStock StoreStock { get; set; } = null!;
    public OrderItem OrderItem { get; set; } = null!;
    public DateTime CreatedAtUtc { get; set; }
    public string ActorId { get; set; } = "";
    public byte[] RowVersion { get; set; } = [];
}

public sealed class Document
{
    public bool IsCancelled { get; set; }
    // Populated only for a receipt issued after the order was handed over.
    public DateOnly? HandoverOn { get; set; }
    // A replacement is printed today, but handover and the original payment cutoff do not move.
    public DateTime? OriginalCreatedAtUtc { get; set; }
    public Guid? OriginalSubmissionId { get; set; }
    public int N { get; set; }
    public int StoreN { get; set; }
    public int DocumentTypeN { get; set; }
    public int? PartnerN { get; set; }
    public int? OrderN { get; set; }
    public int? SourceDocumentN { get; set; }
    public int? StandaloneInvoiceN { get; set; }
    public StandaloneInvoice? StandaloneInvoice { get; set; }
    public DocumentDirection Direction { get; set; }
    public string Number { get; set; } = "";
    public string IssuerSnapshot { get; set; } = "";
    public string CreatedById { get; set; } = "";
    public string CreatedByName { get; set; } = "";
    public string? PartnerSnapshot { get; set; }
    public string? Note { get; set; }
    public bool IsSupplierNumber { get; set; }
    public bool PricesIncludeVat { get; set; }
    public DateOnly DocumentDate { get; set; }
    public DateOnly PostedOn { get; set; }
    public DateOnly? DueOn { get; set; }
    // Expected method at issue. Actual payments may use more than one method.
    public int? PayType { get; set; }
    public string? PaymentMethod { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    public string? UpdateById { get; set; }
    public Guid SubmissionId { get; set; }
    public decimal NetAmount { get; set; }
    public decimal VatAmount { get; set; }
    public decimal TotalAmount { get; set; }
    // Frozen at issue. Subsequent payments and credits affect only the current balance.
    public decimal PaidAtIssue { get; set; }
    public decimal DueAtIssue { get; set; }
    public decimal DepositAtIssue { get; set; }
    public Store Store { get; set; } = null!;
    public Partner? Partner { get; set; }
    public Document? SourceDocument { get; set; }
    public List<DocumentItem> Items { get; set; } = [];
    public List<DocumentHistory> History { get; set; } = [];
    public List<SupplierPayment> SupplierPayments { get; set; } = [];
    public byte[] RowVersion { get; set; } = [];
}

public sealed class DocumentItem
{
    // An old catalogue issue predates the warehouse ledger and has no valuation there.
    public bool IsCatalogueIssue { get; set; }
    // Replacements and later receipts can reference the original physical issue.
    public int? OriginalItemN { get; set; }
    public int N { get; set; }
    public int DocumentN { get; set; }
    public int ProductN { get; set; }
    // Stock issues are negative. Commercial amounts and printouts use the number of units.
    public int Quantity { get; set; }
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public int Units => Math.Abs(Quantity);
    public decimal? CostPrice { get; set; }
    // Exact signed carrying amount, including the last fraction on a full withdrawal.
    // Null means no physical movement. A zero-cost movement still affects quantity.
    public decimal? StockValue { get; set; }
    public int? VariantN { get; set; }
    public int? OrderItemN { get; set; }
    public int? SourceDocumentItemN { get; set; }
    public int? SourceInvoiceItemN { get; set; }
    public string Name { get; set; } = "";
    public string? Sku { get; set; }
    public string? Specification { get; set; }
    public bool IsService { get; set; }
    public bool ValueOnly { get; set; }
    // The order stores unit prices to cents. A prorated return can carry fractional cents.
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public decimal SaleUnitPrice => Discount == 0 ? UnitPrice :
        decimal.Round(UnitPrice * (100m - Discount) / 100m, 2, MidpointRounding.AwayFromZero);
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public decimal SaleLineTotal => decimal.Round(SaleUnitPrice * Units, 2, MidpointRounding.AwayFromZero);
    public string Unit { get; set; } = "";
    public decimal UnitPrice { get; set; }
    public decimal Discount { get; set; }
    public decimal VatRate { get; set; }
    public bool UnitPriceIncludesVat { get; set; }
    public Document Document { get; set; } = null!;
    public Product Product { get; set; } = null!;
    public ProductVariant? Variant { get; set; }
    public DocumentItem? SourceDocumentItem { get; set; }
    public SupplierReturnLine? SupplierReturn { get; set; }
}

public sealed class DocumentHistory
{
    public long N { get; set; }
    public int DocumentN { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public string ActorId { get; set; } = "";
    public string ActorName { get; set; } = "";
    public string Action { get; set; } = "";
    public string? Details { get; set; }
    public Document Document { get; set; } = null!;
}

public sealed class StockMovement
{
    public long N { get; set; }
    public int StoreStockN { get; set; }
    public int DocumentItemN { get; set; }
    public int Quantity { get; set; }
    public int QuantityAfter { get; set; }
    public decimal Value { get; set; }
    public decimal StockValueAfter { get; set; }
    public decimal Revaluation { get; set; }
    public StoreStock StoreStock { get; set; } = null!;
    public DocumentItem DocumentItem { get; set; } = null!;
}

public sealed class SupplierPayment
{
    public long N { get; set; }
    public int? DocumentN { get; set; }
    public int? InvoiceN { get; set; }
    public int MethodN { get; set; }
    public Guid SubmissionId { get; set; }
    // Outgoing payments are positive. Money received back from a supplier is negative.
    public decimal Amount { get; set; }
    public DateOnly PaidOn { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public string ActorId { get; set; } = "";
    public string ActorName { get; set; } = "";
    public string MethodName { get; set; } = "";
    public string? Note { get; set; }
    public Document Document { get; set; } = null!;
    public Invoice Invoice { get; set; } = null!;
}
