namespace Algara.Web.ViewModels.Admin;

public sealed record InvoiceRegister(string CompanyName, bool SalesActive, string? Search,
    int Page, int PageSize, int Count, List<InvoiceRegisterRow> Rows, DocumentMethodFilter Methods);

public sealed record InvoiceRegisterRow(int N, string Number, DateOnly Date, string? Recipient,
    string ActorName, decimal Total, List<InvoiceRegisterReceipt> Receipts, string? PaymentMethod,
    InvoiceRegisterAdvance? Advance = null, bool HasDeductions = false, InvoiceRegisterCredit? Credit = null,
    bool IsExternalSale = false, StandaloneRegistration? Standalone = null);

public sealed record StandaloneRegistration(int? DocumentN, string? Number, bool Goods, decimal Paid);

public sealed record InvoiceRegisterCredit(int OrderN, int SourceInvoiceN, string SourceNumber,
    int? DocumentN, string? DocumentNumber, long? RefundN, bool IsExternal = false);

public sealed record InvoiceRegisterAdvance(int OrderN, long PaymentN, bool Deducted, bool NeedsReview, bool FullyCredited = false)
{
    public bool IsExternal { get; init; }
}

public sealed record InvoiceRegisterReceipt(int DocumentN, int OrderN, string Number, string Store);
