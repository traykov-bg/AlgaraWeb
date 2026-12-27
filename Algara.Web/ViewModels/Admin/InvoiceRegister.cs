namespace Algara.Web.ViewModels.Admin;

public sealed record InvoiceRegister(string CompanyName, bool SalesActive, string? Search,
    int Page, int PageSize, int Count, List<InvoiceRegisterRow> Rows, DocumentMethodFilter Methods)
{
    public bool SelectCancellation { get; init; }
    public string? Status { get; init; }
    public bool SelectDebit { get; init; }
    public string? Kind { get; init; }
}

public sealed record InvoiceRegisterRow(int N, string Number, DateOnly Date, string? Recipient,
    string ActorName, decimal Total, List<InvoiceRegisterReceipt> Receipts, string? PaymentMethod,
    InvoiceRegisterAdvance? Advance = null, bool HasDeductions = false, InvoiceRegisterCredit? Credit = null,
    bool IsExternalSale = false, StandaloneRegistration? Standalone = null)
{
    public bool Cancelled { get; init; }
    public WarehouseOption? Original { get; init; }
    public WarehouseOption? Replacement { get; init; }
    public WarehouseOption? Retained { get; init; }
    public bool HasHistory { get; init; }
    public InvoiceRegisterDebit? Debit { get; init; }
    public List<DebitLink> Debits { get; init; } = [];
}

public sealed record InvoiceRegisterDebit(int SourceInvoiceN, string SourceNumber, int? OrderN, int? ReceiptN, string? ReceiptNumber);

public sealed record StandaloneRegistration(int? DocumentN, string? Number, bool Goods, decimal Paid, decimal DebitedAmount = 0m);

public sealed record InvoiceRegisterCredit(int OrderN, int SourceInvoiceN, string SourceNumber,
    int? DocumentN, string? DocumentNumber, long? RefundN, bool IsExternal = false);

public sealed record InvoiceRegisterAdvance(int OrderN, long PaymentN, bool Deducted, bool NeedsReview, bool FullyCredited = false)
{
    public bool IsExternal { get; init; }
}

public sealed record InvoiceRegisterReceipt(int DocumentN, int OrderN, string Number, string Store, bool IsCancelled = false);
