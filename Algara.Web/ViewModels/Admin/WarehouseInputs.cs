using Algara.Web.Services.Inquiries;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json.Serialization;

namespace Algara.Web.ViewModels.Admin;

public sealed class WarehouseInput
{
    public Guid SubmissionId { get; set; }
    public int CompanyN { get; set; }
    public int StoreN { get; set; }
    public int? PartnerN { get; set; }
    public int? DestinationStoreN { get; set; }
    public int? SourceDocumentN { get; set; }
    public string Operation { get; set; } = "";
    public DateOnly? DocumentDate { get; set; }
    public DateOnly? DueOn { get; set; }
    public string? Number { get; set; }
    public string? Note { get; set; }
    public bool PricesIncludeVat { get; set; }
    public List<WarehouseLineInput> Lines { get; set; } = [];
}

public sealed class WarehouseLineInput
{
    [JsonRequired]
    public int ProductN { get; set; }
    [JsonRequired]
    public int Quantity { get; set; }
    public int? VariantN { get; set; }
    public int? OrderItemN { get; set; }
    [ModelBinder(typeof(InquiryPriceBinder))] public decimal? UnitPrice { get; set; }
    [ModelBinder(typeof(InquiryPriceBinder))] public decimal Discount { get; set; }
    public bool? UnitPriceIncludesVat { get; set; }
    public string? Version { get; set; }
}

public sealed class SupplierPaymentInput
{
    public Guid SubmissionId { get; set; }
    public int CompanyN { get; set; }
    public int DocumentN { get; set; }
    public int MethodN { get; set; }
    public DateOnly? PaidOn { get; set; }
    [ModelBinder(typeof(InquiryPriceBinder))] public decimal Amount { get; set; }
    public string? Note { get; set; }
}

public sealed class SupplierReferenceInput
{
    public int CompanyN { get; set; }
    public int DocumentN { get; set; }
    public string? Number { get; set; }
    public string? Version { get; set; }
}
