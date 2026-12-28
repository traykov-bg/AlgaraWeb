using Algara.Web.Services.Warehouse;

namespace Algara.Web.ViewModels.Admin;

public sealed record HistoricalInvoiceInput
{
    public string? Mode { get; set; }
    public int? MethodN { get; set; }
    public string? TaxDate { get; set; }
    public string? Period { get; set; }
    public string? Note { get; set; }
    public string? Number { get; set; }
    public string? InvoiceDate { get; set; }
    public string? Amount { get; set; }
    public bool Proof { get; set; }
    public bool Terms { get; set; }
}

public sealed record HistoricalInvoicePage
{
    public required InvoicePreview Draft { get; init; }
    public DateOnly HandoverOn { get; init; }
    public DateOnly? DeliveredOn { get; init; }
    public DateOnly Today { get; init; }
    public decimal Paid { get; init; }
    public decimal Sale { get; init; }
    public HandoverReviewPayment[] Payments { get; init; } = [];
    public HandoverReviewPeriod[] Periods { get; init; } = [];
    public HandoverReviewEvent[] History { get; init; } = [];
    public WarehouseOption? Existing { get; init; }
    public string Mode { get; init; } = "Unknown";
    public HistoricalInvoiceInput Input { get; init; } = new();
    public string? Ticket { get; init; }
    public string? IssueToken { get; init; }
    public bool IsPreview => IssueToken != null;
    public string? Problem { get; init; }
    public string? Error { get; init; }
}
