using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;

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
}
