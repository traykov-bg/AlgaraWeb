using System.ComponentModel.DataAnnotations;
using Algara.Web.Services.Checkout;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Algara.Web.ViewModels;

public sealed record SiteMemberAccess(int UserN, string Name, bool ViewAll, string Version);
public sealed record CustomerSiteAccessViewModel(IReadOnlyList<CustomerSite> Sites, CustomerSite SelectedSite,
    IReadOnlyList<SiteMemberAccess> Members, string DisplayName, string LoginEmail);

public sealed class CustomerSiteAccessForm
{
    [Range(1, int.MaxValue)] public int UserN { get; set; }
    [BindRequired, Required] public string? ExpectedVersion { get; set; }
    [BindRequired] public bool ViewAll { get; set; }
}
