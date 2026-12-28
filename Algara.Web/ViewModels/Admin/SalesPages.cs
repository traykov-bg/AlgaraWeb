using Algara.Data.Models;
using Algara.Web.Services.Inquiries;
using Algara.Web.Services.Payments;
using Microsoft.AspNetCore.Mvc;

namespace Algara.Web.ViewModels.Admin;

public sealed class SaleInput
{
    public Guid SubmissionId { get; set; }
    public int CompanyN { get; set; }
    public int StoreN { get; set; }
    public int? OrderN { get; set; }
    public string? Version { get; set; }
    public OrderStatus Status { get; set; } = OrderStatus.Delivered;
    public string? Waybill { get; set; }
    public string? PaymentException { get; set; }
    public int? PartnerN { get; set; }
    public List<SaleLineInput> Lines { get; set; } = [];
    public string Payment { get; set; } = "full"; // full, partial, none
    // Contracted on the receipt, independent of how any money is actually collected.
    public int? PayType { get; set; }
    public int? MethodN { get; set; }
    [ModelBinder(typeof(InquiryPriceBinder))] public decimal? Amount { get; set; }
    public DateOnly? DueOn { get; set; }
    public int? SourceDocumentN { get; set; }
    public int? SourceDocumentItemN { get; set; }
    public bool ValueOnly { get; set; }
    public bool IssueInvoice { get; set; }
    public int? InvoiceMethodN { get; set; }
    public bool IssueCreditNote { get; set; }
    public int? SourceInvoiceN { get; set; }
    public int? Quantity { get; set; }
    [ModelBinder(typeof(InquiryPriceBinder))] public decimal? CreditAmount { get; set; }
    public string? Note { get; set; }
}

public sealed class SaleLineInput
{
    public int ProductN { get; set; }
    public int? VariantN { get; set; }
    public int Quantity { get; set; }
    [ModelBinder(typeof(InquiryPriceBinder))] public decimal UnitPrice { get; set; }
    [ModelBinder(typeof(InquiryPriceBinder))] public decimal Discount { get; set; }
}

public sealed record SaleProduct(int ProductN, int? VariantN, string Name, string Sku, decimal Price,
    int Available, bool IsService);
public sealed record CreditOption(int N, string Name, int Quantity, decimal Amount, bool IsService);

public sealed record HandoverStock(string Product, int Physical, int Reserved, int Own, int Units)
{
    public int Other => Reserved - Own;
    public int After => Physical - Units;
    public int Free => After - Other;
}

public sealed record ReceiptPayment(long N, DateOnly PaidOn, string Method, decimal Amount);

public sealed class SalesPage
{
    public bool AccountingEnabled { get; set; }
    public bool IsLate => Order?.Status is OrderStatus.Shipped or OrderStatus.Delivered;
    public DateOnly? HandoverOn { get; set; }
    public string? StockEffect { get; set; }
    public List<ReceiptPayment> Payments { get; set; } = [];
    public SaleInput Input { get; set; } = new();
    public List<WarehouseOption> Stores { get; set; } = [];
    public List<WarehouseOption> Methods { get; set; } = [];
    public DateOnly Today { get; set; }
    public bool SalesActive { get; set; }
    public bool CanChoosePartner { get; set; }
    public bool CanIssueInvoice { get; set; }
    public WarehouseOption? RequestedPartner { get; set; }
    public string? PartnerName { get; set; }
    public string? SourceNumber { get; set; }
    public WarehouseOption? SourceInvoice { get; set; }
    public CreditInvoiceSource? CreditSource { get; set; }
    public List<CreditOption> CreditOptions { get; set; } = [];
    public List<SaleProduct> Products { get; set; } = [];
    public Order? Order { get; set; }
    public SalesDocumentPage? Preview { get; set; }
    public string? Token { get; set; }
    public string? Error { get; set; }
}

public sealed class SalesDocumentPage
{
    public IReadOnlyList<HandoverStock> Stock { get; set; } = [];
    public PaymentSettlement? Settlement { get; set; }
    public InvoicePreview? PairedInvoice { get; set; }
    public SalesReportData? SingleReport { get; set; }
    public CreditNotePreview? PairedNote { get; set; }
    public CreditNoteLink? CreditLink { get; set; }
    public required Document Document { get; init; }
    public string CompanyName { get; set; } = "";
    public string CompanyDetails { get; set; } = "";
    public string PartnerDetails { get; set; } = "";
    public string StoreName { get; set; } = "";
    public string PartnerName { get; set; } = "";
    public string? SourceNumber { get; set; }
    public decimal PaidAtIssue { get; set; }
    public decimal DueAtIssue { get; set; }
    public decimal Deposit { get; set; }
    public decimal Paid { get; set; }
    public decimal Due { get; set; }
    public decimal Credited { get; set; }
    public decimal Debited { get; set; }
    public bool CanCredit { get; set; }
    public bool CanPreviewInvoice { get; set; }
    public bool CanCombine { get; set; }
    public bool CanRegisterExternalSale { get; set; }
    public string? ReportMonth { get; set; }
    public string? ReportNumber { get; set; }
    public WarehouseOption? Invoice { get; set; }
    public List<WarehouseOption> Related { get; set; } = [];
}

public sealed class SalesFilter
{
    public string? Q { get; set; }
    public string? Method { get; set; }
    public int? StoreN { get; set; }
    public int? TypeN { get; set; }
    public DocumentDirection? Direction { get; set; }
    public int? OrderN { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

public sealed record SalesRow(int N, string Number, int TypeN, string Type, DocumentDirection Direction,
    DateOnly Date, string Store, string? Partner, int? OrderN, decimal? Total, string? PaymentMethod)
{
    public bool IsReplacement { get; init; }
}

public sealed record DocumentMethodFilter(string? Selected, List<string> Options)
{
    public const string Unspecified = "__none";
}

public sealed record SalesSource(int OrderN, DateOnly Date, string? Customer, decimal Total,
    string? Phone = null, bool InProduction = false, int? ReceiptN = null, string? Number = null, string? Store = null,
    bool HasDeposit = false)
{
    public bool Late { get; init; }
}

public enum SaleSourcePurpose { Sale, Credit, Invoice }

public sealed record SalesSources(SaleSourcePurpose Purpose, string? Search, int Page, int PageSize, int Count,
    List<SalesSource> Rows);

public sealed class SalesRegister
{
    public SalesFilter Filter { get; set; } = new();
    public DocumentMethodFilter Methods { get; set; } = new(null, []);
    public int? OperationStoreN { get; set; }
    public List<WarehouseOption> Stores { get; set; } = [];
    public List<WarehouseOption> Types { get; set; } = [];
    public List<SalesRow> Rows { get; set; } = [];
    public int Count { get; set; }
    public int Pages => Math.Max(1, (int)Math.Ceiling(Count / (double)Filter.PageSize));
    public bool SalesActive { get; set; }
    public string? CompanyName { get; set; }
}
