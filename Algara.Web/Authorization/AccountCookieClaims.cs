using System.Security.Claims;
using Algara.Identity.Models;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Algara.Web.Authorization;

public static class AccountCookieClaims
{
    public static void RefreshLoginAddress(CookieValidatePrincipalContext context, ApplicationUser user)
    {
        if (context.Principal?.Identity is not ClaimsIdentity identity ||
            (identity.Name == user.UserName && identity.FindFirst(ClaimTypes.Email)?.Value == user.Email))
            return;

        foreach (var claim in identity.FindAll(identity.NameClaimType).Concat(identity.FindAll(ClaimTypes.Email)).ToArray())
            identity.RemoveClaim(claim);

        identity.AddClaim(new Claim(identity.NameClaimType, user.UserName));
        identity.AddClaim(new Claim(ClaimTypes.Email, user.Email));
        context.ShouldRenew = true;
    }
}
