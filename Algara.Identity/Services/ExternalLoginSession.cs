using System.Security.Claims;
using Algara.Identity.Models;

namespace Algara.Identity.Services;

public static class ExternalLoginSession
{
    public const string ProviderClaim = "ExternalLoginProvider";

    public static bool IsExternal(ClaimsPrincipal principal) => principal.HasClaim(c => c.Type == ProviderClaim);

    public static bool IsValidIdentity(string provider, string subject) =>
        provider is "google" or "facebook" or "apple" &&
        subject is { Length: > 0 and <= 255 } && subject.Trim() == subject && !subject.Any(char.IsControl);

    public static bool HasLocalPassword(ApplicationUser user) =>
        !string.IsNullOrEmpty(user.PasswordHash) && !string.IsNullOrEmpty(user.Salt);
}
