using Microsoft.AspNetCore.WebUtilities;

namespace Algara.Web.ViewModels;

/// <summary>Links entered in the content editor can be site paths or public web URLs.</summary>
public static class StorefrontLink
{
    public static string? Resolve(string? value, PathString pathBase)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var address = value.Trim();
        if (address.Contains('\\') || address.Any(char.IsControl) || address.StartsWith("//", StringComparison.Ordinal))
            return null;

        if (address.StartsWith("~/", StringComparison.Ordinal))
            return address.StartsWith("~//", StringComparison.Ordinal) ? null : pathBase + address[1..];

        if (address.StartsWith('/'))
            return pathBase.HasValue && !new PathString(address).StartsWithSegments(pathBase)
                ? pathBase + address
                : address;

        if (Uri.TryCreate(address, UriKind.Absolute, out var url))
            return url.Scheme is "http" or "https" && url.Host.Length > 0 && url.UserInfo.Length == 0 ? address : null;

        return address.Contains(':') ? null : pathBase + "/" + address;
    }

    public static int? ProductNumber(string address, string detailPath)
    {
        var query = address.IndexOf('?');
        if (query < 0 || !address[..query].TrimEnd('/').Equals(detailPath, StringComparison.OrdinalIgnoreCase))
            return null;

        var values = QueryHelpers.ParseQuery(address[query..].Split('#', 2)[0]);
        return values.TryGetValue("n", out var n) && int.TryParse(n, out var id) && id > 0 ? id : null;
    }
}
