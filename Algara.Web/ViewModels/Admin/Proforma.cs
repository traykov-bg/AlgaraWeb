using Algara.Web.Services.Warehouse;

namespace Algara.Web.ViewModels.Admin;

public sealed class ProformaInput
{
    public Guid SubmissionId { get; set; }
    public int CompanyN { get; set; }
    public int? OrderN { get; set; }
    public string Kind { get; set; } = "Full";
    public int? RecipientN { get; set; }
    public int? MethodN { get; set; }
    public DateOnly? DueOn { get; set; }
    public string? Remarks { get; set; }
    public List<StandaloneLine> Lines { get; set; } = [];
}

public sealed class ProformaForm(ProformaInput input, DateOnly today)
{
    public ProformaInput Input { get; } = input;
    public DateOnly Today { get; } = today;
    public string? IssuerName { get; set; }
    public long? LastNumber { get; set; }
    public ProformaSources? Orders { get; set; }
    public ProformaSource? Order { get; set; }
    public InvoiceDraftTotals? OrderLines { get; set; }
    public WarehouseOption? Previous { get; set; }
    public bool FixedRecipient { get; set; }
    public string? Selected { get; set; }
    public InvoiceParty? Recipient { get; set; }
    public List<WarehouseOption> Methods { get; set; } = [];
    public List<SaleProduct> Products { get; set; } = [];
    public string? Error { get; set; }
    public ProformaPreview? Preview { get; set; }
}

public sealed record ProformaSource(int N, string Customer, DateTime CreatedAt, decimal Total, decimal Paid, decimal Deposit)
{
    public decimal Balance => Math.Max(0, Total - Paid);
    public decimal DepositDue => Math.Clamp(Deposit - Paid, 0m, Balance);
}

public sealed record ProformaSources(string? Search, int Page, int PageSize, int Count, List<ProformaSource> Rows);

public sealed record ProformaPreview : InvoicePage
{
    public int N { get; init; }
    public int? SourceOrderN { get; init; }
    public int? ConvertedOrderN { get; init; }
    public override int OrderN => SourceOrderN ?? 0;
    public int? LinkedOrderN => SourceOrderN ?? ConvertedOrderN;
    public override DateOnly TaxDate => InvoiceDate;
    public required string RecipientSnapshot { get; init; }
    public string? SiteName { get; init; }
    public required string Kind { get; init; }
    public string? Remarks { get; init; }
    public decimal OrderTotal { get; init; }
    public decimal PaidAtIssue { get; init; }
    public decimal Requested => Totals.Total - (Kind == "Full" ? PaidAtIssue : 0m);
    public decimal? CurrentPaid { get; init; }
    public decimal? CurrentBalance { get; init; }
    public DateOnly Today { get; init; }
    public bool Expired => DueOn < Today;
    public string? OrderVersion { get; init; }
}

public sealed record ProformaRegister(string CompanyName, bool SalesActive, string? Search, string? Status,
    int? OrderN, int Page, int PageSize, int Count, List<ProformaRow> Rows, long? LastNumber);

public sealed record ProformaRow(int N, string Number, DateOnly Date, DateOnly DueOn, string Recipient,
    int? SourceOrderN, int? ConvertedOrderN, string Kind, decimal Total, decimal Requested, string Status);
