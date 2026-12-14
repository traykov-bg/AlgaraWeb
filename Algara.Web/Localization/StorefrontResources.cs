namespace Algara.Web.Localization;

using System.Globalization;
using System.Resources;

public sealed class StorefrontResources
{
    private static readonly ResourceManager Messages =
        new("Algara.Web.Resources.Localization.StorefrontResources", typeof(StorefrontResources).Assembly);

    // The fallback page needs both languages in the same response.
    internal static string Format(string key, string language, params object[] args)
    {
        var culture = CultureInfo.GetCultureInfo(language);
        return string.Format(culture, Messages.GetString(key, culture) ?? key, args);
    }
}
