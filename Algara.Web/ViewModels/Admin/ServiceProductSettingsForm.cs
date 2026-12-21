using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;

namespace Algara.Web.ViewModels.Admin;

public sealed class ServiceProductSettingsForm
{
    public int? DeliveryProductN { get; set; }
    public int? AssemblyProductN { get; set; }
    public int? AdditionalProductN { get; set; }
    public string? DeliveryVersion { get; set; }
    public string? AssemblyVersion { get; set; }
    public string? AdditionalVersion { get; set; }
    [BindNever] public List<SelectListItem> Products { get; set; } = [];
    [BindNever, ValidateNever] public RetailPartnerSettingsForm? Retail { get; set; }
    [BindNever, ValidateNever] public DocumentRegisterSettings? DocumentRegisters { get; set; }
}

public sealed class RetailPartnerSettingsForm
{
    public string? Code { get; set; }
    public string? Version { get; set; }
    [BindNever] public string? CurrentName { get; set; }
    [BindNever] public string? CurrentCode { get; set; }
    [BindNever] public bool ByName { get; set; }
}
