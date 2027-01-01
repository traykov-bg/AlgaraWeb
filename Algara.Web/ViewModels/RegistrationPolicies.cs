using Algara.Identity.Data;
using Algara.Web.Localization;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Algara.Web.ViewModels;

public interface IRegistrationPolicies
{
    string? PolicyRevision { get; set; }
    bool TermsAccepted { get; set; }
    bool MarketingConsent { get; set; }
}

internal static class RegistrationPolicies
{
    // A revision posted by an open page is only a freshness check. Never persist it.
    internal static void CheckRevision(this IRegistrationPolicies form, ModelStateDictionary state, int tariffId = 0)
    {
        var current = PolicyVersions.RegistrationFor(tariffId);
        if (form.PolicyRevision == current) return;
        form.PolicyRevision = current;
        form.TermsAccepted = form.MarketingConsent = false;
        state.Remove(nameof(form.TermsAccepted));
        state.Remove(nameof(form.MarketingConsent));
        state.AddModelError(nameof(form.TermsAccepted), AccessResources.Get("PoliciesChanged"));
    }
}
