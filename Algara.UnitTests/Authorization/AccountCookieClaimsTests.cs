using System.Security.Claims;
using Algara.Identity.Models;
using Algara.Web.Authorization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;

namespace Algara.UnitTests.Authorization;

public sealed class AccountCookieClaimsTests
{
    [Theory]
    [InlineData("previous-user@example.test", "previous-email@example.test", true)]
    [InlineData("current-user@example.test", "previous-email@example.test", true)]
    [InlineData("previous-user@example.test", "current-email@example.test", true)]
    [InlineData("current-user@example.test", "current-email@example.test", false)]
    public void RefreshLoginAddress_UpdatesStaleClaimsWithoutReplacingTheSession(
        string previousName, string previousEmail, bool shouldRenew)
    {
        var scheme = new AuthenticationScheme(
            CookieAuthenticationDefaults.AuthenticationScheme, null, typeof(CookieAuthenticationHandler));
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, "stable-user-id"),
            new Claim(ClaimTypes.Name, previousName),
            new Claim(ClaimTypes.Email, previousEmail),
            new Claim(ClaimTypes.Role, "User"),
            new Claim("SecurityStamp", "unchanged-security-stamp"),
            new Claim("SessionId", "original-session")
        };
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, scheme.Name));
        var properties = new AuthenticationProperties { IsPersistent = true, AllowRefresh = true };
        var ticket = new AuthenticationTicket(principal, properties, scheme.Name);
        var context = new CookieValidatePrincipalContext(new DefaultHttpContext(), scheme, new(), ticket);
        var user = new ApplicationUser
        {
            Id = "stable-user-id",
            UserName = "current-user@example.test",
            Email = "current-email@example.test"
        };

        AccountCookieClaims.RefreshLoginAddress(context, user);

        Assert.Equal(shouldRenew, context.ShouldRenew);
        Assert.Same(principal, context.Principal);
        Assert.Same(properties, context.Properties);
        Assert.Equal(user.UserName, principal.Identity!.Name);
        Assert.Equal(user.Email, Assert.Single(principal.FindAll(ClaimTypes.Email)).Value);
        Assert.Equal(user.Id, principal.FindFirstValue(ClaimTypes.NameIdentifier));
        Assert.Equal("unchanged-security-stamp", principal.FindFirstValue("SecurityStamp"));
        Assert.Equal("original-session", principal.FindFirstValue("SessionId"));
        Assert.True(principal.IsInRole("User"));
    }
}
