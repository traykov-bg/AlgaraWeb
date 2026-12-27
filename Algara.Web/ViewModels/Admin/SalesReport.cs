using System.Globalization;

namespace Algara.Web.ViewModels.Admin;

// Money crosses the page boundary as signed integer cents, including the original VAT split.
public sealed record SalesReportLine(int ItemN, int ProductN, int? VariantN, string Sku, string Name,
    string Variant, string Unit, int Qty, bool Service, int Rate, long Net, long Vat, long Gross,
    decimal UnitPrice, decimal Discount, int? SourceItemN);

public sealed record SalesReportDocument
{
    public required string Key { get; init; }
    public required string Type { get; init; }
    public required string No { get; init; }
    public required int Order { get; init; }
    public required DateOnly Day { get; init; }
    public required string Buyer { get; init; }
    public required string Kind { get; init; }
    public required string Store { get; init; }
    public int? StoreN { get; init; }
    public int? PartnerN { get; init; }
    public int? DocumentN { get; init; }
    public string? PaymentN { get; init; }
    public string? OriginalPaymentN { get; init; }
    public int? OriginN { get; init; }
    public string? Origin { get; init; }
    public DateOnly? OriginalDay { get; init; }
    public string? FromNumber { get; init; }
    public string? SingleNumber { get; init; }
    public int? SingleDocumentN { get; init; }
    public string? Category { get; init; }
    public string? Invoice { get; init; }
    public DateOnly? InvoiceDay { get; init; }
    public string? Note { get; init; }
    public string? Reason { get; init; }
    public bool Review { get; init; }
    public string[] Requires { get; init; } = [];
    public SalesReportLine[] Lines { get; init; } = [];
    public int Rate { get; init; } = 20;
    public long Paid { get; init; }
    public required long Net { get; init; }
    public required long Vat { get; init; }
    public required long Gross { get; init; }
}

public sealed record SalesReportData(int CompanyN, string Company, string Registration, string? VatNumber,
    string Address, string Month, DateOnly Through, SalesReportDocument[] Documents)
{
    public DepositReviewStatus[] DepositReviews { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    internal DepositReviewContext? ReviewContext { get; init; }
    public string Version { get; init; } = "";
    public string[] Omitted { get; init; } = [];
    public string[] Included { get; init; } = [];
    public string? Number { get; init; }
    public DateOnly? Created { get; init; }
    public string? Author { get; init; }
}

public sealed record SalesReportPage(SalesReportData Data, DateOnly Today, bool CanClose, string? Ticket,
    string ActorKey, string? Error);

public sealed record SalesReportRegistration(DateOnly Period, string Number, DateOnly Created, string Author,
    decimal Net, decimal Vat, decimal Total, int? SingleDocumentN)
{
    public string Month => Period.ToString("yyyy-MM", CultureInfo.InvariantCulture);
}

public sealed record SalesReportRegister(string Company, SalesReportRegistration[] Reports, int Count, int Page, int Pages, int PageSize);
