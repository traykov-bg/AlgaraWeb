using System.Globalization;
using System.Resources;

namespace Algara.Web.Localization;

public sealed class AccessResources
{
    private static readonly ResourceManager Messages =
        new("Algara.Web.Resources.Localization.AccessResources", typeof(AccessResources).Assembly);

    internal static string Get(string key) => Messages.GetString(key, CultureInfo.CurrentUICulture) ?? key;

    // DataAnnotations resolves these properties in the current request culture.
    public static string FirstRequired => Get(nameof(FirstRequired));
    public static string FirstLength => Get(nameof(FirstLength));
    public static string LastRequired => Get(nameof(LastRequired));
    public static string LastLength => Get(nameof(LastLength));
    public static string EmailRequired => Get(nameof(EmailRequired));
    public static string EmailInvalid => Get(nameof(EmailInvalid));
    public static string EmailLength => Get(nameof(EmailLength));
    public static string PhoneInvalid => Get(nameof(PhoneInvalid));
    public static string PhoneLength => Get(nameof(PhoneLength));
    public static string PasswordRequired => Get(nameof(PasswordRequired));
    public static string CurrentPasswordRequired => Get(nameof(CurrentPasswordRequired));
    public static string CurrentPasswordLength => Get(nameof(CurrentPasswordLength));
    public static string PasswordLength => Get(nameof(PasswordLength));
    public static string ConfirmRequired => Get(nameof(ConfirmRequired));
    public static string Mismatch => Get(nameof(Mismatch));
    public static string TermsRequired => Get(nameof(TermsRequired));
    public static string Reopen => Get(nameof(Reopen));
}
