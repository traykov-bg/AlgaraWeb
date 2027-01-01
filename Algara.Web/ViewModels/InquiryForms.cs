using System.ComponentModel.DataAnnotations;
using Algara.Data.Models;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;

namespace Algara.Web.ViewModels;

public sealed record StaffInquiryRow(int N, string Client, string Phone, string? Product, string? Photo,
    string Channel, int Attachments, InquiryStatus Status, DateTime UpdatedAtUtc, string? Owner, string Description = "");

public sealed record StaffInquiryList(List<StaffInquiryRow> Items, string? Query, InquiryStatus? Status,
    string? Assignment, int Page, bool HasNext);

public sealed record InquiryProductCard(string Name, string Sku, string? ImageUrl,
    string? FabricName, string? ColorName, string? SwatchImageUrl, string? ColorHex);

public sealed class InquiryForm
{
    internal const int DescriptionLimit = 4000;
    internal const string SelectionSeparator = "\n\n";

    public string SubmissionToken { get; set; } = "";
    public int? ProductN { get; set; }
    public int? VariantN { get; set; }
    [Range(1, 99)] public int Quantity { get; set; } = 1;
    [BindNever, ValidateNever] public string? ProductSelection { get; set; }
    [BindNever, ValidateNever] public InquiryProductCard? SelectedProduct { get; set; }
    [BindNever, ValidateNever] public string? CustomImageUrl { get; set; }
    public int DescriptionMaxLength => ProductSelection == null ? DescriptionLimit :
        Math.Max(0, DescriptionLimit - ProductSelection.Length - SelectionSeparator.Length);
    public bool Staff { get; set; }
    [Required, StringLength(121)] public string ContactName { get; set; } = "";
    [Required, StringLength(20), Phone] public string Phone { get; set; } = "";
    [StringLength(256)] public string? Email { get; set; }
    [StringLength(500)] public string? Dimensions { get; set; } = "";
    [StringLength(1000)] public string? Materials { get; set; } = "";
    [Required, StringLength(DescriptionLimit)] public string Description { get; set; } = "";
    [StringLength(2000)] public string? Reason { get; set; }
    public string Channel { get; set; } = "Phone";
    public bool Consent { get; set; }
    public List<IFormFile> Files { get; set; } = [];
    public string? Error { get; set; }
}
public sealed class InquiryUpdate
{
    [Range(0,1000000)] public int ScrollY { get; set; }
    public int N { get; set; }
    public string Version { get; set; } = "";
    public string Command { get; set; } = "";
    [StringLength(2000)] public string? Note { get; set; } = "";
    [Microsoft.AspNetCore.Mvc.ModelBinder(BinderType = typeof(Algara.Web.Services.Inquiries.InquiryPriceBinder))]
    public decimal? Price { get; set; }
    [StringLength(1000)] public string? Terms { get; set; } = "";
    [StringLength(4000)] public string? Description { get; set; } = "";
    public List<AgreedOfferLine> Lines { get; set; } = [];
    public List<AgreedService> Services { get; set; } = [];
    [Microsoft.AspNetCore.Mvc.ModelBinder(BinderType = typeof(Algara.Web.Services.Inquiries.InquiryPriceBinder))]
    public decimal? DeliveryAmount { get; set; }
    public string? ProductSearch { get; set; }
    public bool Agreement { get; set; }
    public string? PolicyRevision { get; set; }
}
public sealed class InquiryDetails
{
    public int ReturnTariffId { get; set; }
    public InquiryUpdate Draft { get; set; } = new();
    public string? AssemblyServiceName { get; set; }
    public FurnitureInquiry Inquiry { get; set; } = null!;
    public string? ImageUrl { get; set; }
    public string? SwatchImageUrl { get; set; }
    public string? SwatchColorHex { get; set; }
    public string? SelectedDescription { get; set; }
    public string CustomerMessage { get; set; } = "";
    public int Page { get; set; } = 1;
    public string? Filter { get; set; }
    public List<(int N, string FileName)> Attachments { get; set; } = [];
    public bool Staff { get; set; }
    public bool CanManage { get; set; }
    public bool CanConvert { get; set; }
    public bool AssignedToMe { get; set; }
    public bool CanAct(string command) => Staff && CanManage
        && Services.Inquiries.InquiryService.Next(Inquiry.Status, command, true, AssignedToMe).HasValue
        && (CanConvert || (command != "Offer" && (command != "Complete" || Inquiry.Offers.Count != 0)));
    public bool CanCreateOrder => Staff && CanManage && CanConvert && Inquiry.Status == InquiryStatus.Accepted
        && !Inquiry.OrderN.HasValue && Inquiry.Offers.MaxBy(o => o.N)?.LinesJson != null;
    public List<AgreedOfferLine> Choices { get; set; } = [];
    public OrderStatus? LinkedOrderStatus { get; set; }
    public bool CanViewLinkedOrder { get; set; }
    public string? AccessLink { get; set; }
    public string? Error { get; set; }
}
