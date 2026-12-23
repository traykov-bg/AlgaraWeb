namespace Algara.Web.ViewModels.Admin;

public sealed record CreditNotesPage(string CompanyName, int? OrderN, string? Search, string State,
    int Page, int PageSize, int Count, List<CreditNoteLink> Rows, int? Waiting = null, int? Total = null,
    CreditInvoiceSources? Invoices = null)
{
    public static CreditNotesPage FromInvoices(CreditInvoiceSources sources) =>
        new(sources.CompanyName, sources.OrderN, sources.Search, sources.Advances ? "advances" : "invoices",
            sources.Page, sources.PageSize, sources.Count, [], Invoices: sources);
}

public sealed class CreditNoteLink
{
    public const string Waiting = "За известие";
    public const string Included = "Включена във фактурата";
    public int? DocumentN { get; init; }
    public string? DocumentNumber { get; init; }
    public int? SaleN { get; init; }
    public string? SaleNumber { get; init; }
    public long? RefundN { get; init; }
    public long? PaymentN { get; init; }
    public int OrderN { get; init; }
    public DateOnly Date { get; init; }
    public decimal Amount { get; init; }
    public string? Reason { get; init; }
    public string? Store { get; init; }
    public string? ItemName { get; init; }
    public int? Quantity { get; init; }
    public string? Recipient { get; init; }
    public int? SourceInvoiceN { get; init; }
    public string? SourceNumber { get; init; }
    public int? NoteN { get; init; }
    public string? NoteNumber { get; init; }
    public string Status { get; init; } = "";
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public bool Pending => Status == Waiting;
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public WarehouseOption? SourceInvoice => SourceInvoiceN is int n ? new(n, SourceNumber!) : null;
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public WarehouseOption? Note => NoteN is int n ? new(n, NoteNumber!) : null;
}
