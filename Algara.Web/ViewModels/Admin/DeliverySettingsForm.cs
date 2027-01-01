using System.ComponentModel.DataAnnotations;
using Algara.Web.Services.Inquiries;
using Algara.Web.Services.Shipping;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;

namespace Algara.Web.ViewModels.Admin;

public sealed class DeliverySettingsForm
{
    [Required] public CourierSettingsForm Econt { get; set; } = new();
    [Required] public CourierSettingsForm Speedy { get; set; } = new();
    [Required] public TransportSettingsForm Transport { get; set; } = new();
    [BindNever, ValidateNever] public IReadOnlyList<string> Regions { get; set; } = [];
    [BindNever, ValidateNever] public IReadOnlyDictionary<string, Settlement>? FreeSettlements { get; set; }
    [BindNever, ValidateNever] public IReadOnlyList<string> History { get; set; } = [];
}

public sealed class CourierSettingsForm
{
    [Required, StringLength(24)] public string ExpectedVersion { get; set; } = "none";
    public bool Enabled { get; set; }
    public bool UseSandbox { get; set; }
    [StringLength(200)] public string? UserName { get; set; }
    [StringLength(1000), DataType(DataType.Password)] public string? Password { get; set; }
    public bool RemovePassword { get; set; }
    [StringLength(64)] public string? SenderClientNumber { get; set; }
    [StringLength(64)] public string? SenderOfficeCode { get; set; }
    [StringLength(200)] public string? SenderName { get; set; }
    [StringLength(40)] public string? SenderPhone { get; set; }
    [Range(1, int.MaxValue)] public int? ServiceId { get; set; }
    [BindNever, ValidateNever] public bool HasReadablePassword { get; set; }
}

public sealed class TransportSettingsForm
{
    [BindRequired, Required, StringLength(24)] public string ExpectedVersion { get; set; } = "none";
    [BindRequired] public bool Enabled { get; set; } = true;
    [BindRequired, ModelBinder(typeof(InquiryPriceBinder))] public decimal OutsideFee { get; set; } = 100m;
    [BindRequired, ModelBinder(typeof(InquiryPriceBinder))] public decimal? ReturnInsideFee { get; set; }
    [BindRequired, ModelBinder(typeof(InquiryPriceBinder))] public decimal? ReturnOutsideFee { get; set; }
    [BindRequired, ModelBinder(typeof(InquiryPriceBinder))] public decimal FreeCourierThreshold { get; set; } = 100m;
    [BindRequired] public bool FreeCourierEnabled { get; set; } = true;
    [BindRequired] public bool OfferTransportFallback { get; set; } = true;
    [BindRequired, StringLength(36000), DisplayFormat(ConvertEmptyStringToNull = false)]
    public string? FreeSettlementCodes { get; set; }
}
