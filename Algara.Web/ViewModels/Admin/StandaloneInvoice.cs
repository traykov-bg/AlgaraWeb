using Algara.Data.Models;
using Algara.Web.Services.Inquiries;
using Microsoft.AspNetCore.Mvc;

namespace Algara.Web.ViewModels.Admin;

public sealed class StandaloneInput
{
    public Guid SubmissionId { get; set; }
    public int CompanyN { get; set; }
    public int? RecipientN { get; set; }
    public int? MethodN { get; set; }
    public DateOnly? TaxDate { get; set; }
    public DateOnly? DueOn { get; set; }
    public List<StandaloneLine> Lines { get; set; } = [];
}

public sealed class StandaloneLine
{
    public int? ProductN { get; set; }
    public int? VariantN { get; set; }
    public string? Name { get; set; }
    public int Quantity { get; set; }
    [ModelBinder(typeof(InquiryPriceBinder))] public decimal? UnitPrice { get; set; }
    [ModelBinder(typeof(InquiryPriceBinder))] public decimal Discount { get; set; }
}

public sealed class StandaloneForm(StandaloneInput input, DateOnly today)
{
    public StandaloneInput Input { get; } = input;
    public DateOnly Today { get; } = today;
    public string? IssuerName { get; set; }
    public string? Selected { get; set; }
    public InvoiceParty? Recipient { get; set; }
    public List<WarehouseOption> Methods { get; set; } = [];
    public List<SaleProduct> Products { get; set; } = [];
    public string? Error { get; set; }
    public StandalonePreview? Preview { get; set; }
}

public sealed record StandalonePreview : InvoicePage
{
    public override int OrderN => 0;
    public required DateOnly EventDate { get; init; }
    public override DateOnly TaxDate => EventDate;
    public required string RecipientSnapshot { get; init; }
    public int N { get; init; }
    public WarehouseOption? Handover { get; init; }
    public List<StandalonePayment> Payments { get; init; } = [];
    public decimal Paid => Payments.Sum(p => p.Amount);
    public decimal DebitedAmount { get; init; }
    public decimal AdjustedTotal => Totals.Total + DebitedAmount;
    public decimal Due => AdjustedTotal - Paid;
    public int Goods => Totals.Lines.Where(l => !l.Item.IsService).Sum(l => l.Quantity);
}

public sealed record HandoverRequest(Guid SubmissionId, int CompanyN, int InvoiceN, int StoreN, string Fingerprint);

public sealed class HandoverForm(StandalonePreview invoice, List<WarehouseOption> stores, int? storeN)
{
    public StandalonePreview Invoice { get; } = invoice;
    public List<WarehouseOption> Stores { get; } = stores;
    public int? StoreN { get; } = storeN;
    public SalesDocumentPage? Receipt { get; set; }
    public string? Token { get; set; }
    public string? Error { get; set; }
    public Dictionary<(int Product, int? Variant), int> Available { get; set; } = [];
}
