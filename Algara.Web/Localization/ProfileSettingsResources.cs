using System.Globalization;
using System.Resources;

namespace Algara.Web.Localization;

public sealed class ProfileSettingsResources
{
    private static readonly ResourceManager Messages =
        new("Algara.Web.Resources.Localization.ProfileSettingsResources", typeof(ProfileSettingsResources).Assembly);

    internal static string Get(string key) => Messages.GetString(key, CultureInfo.CurrentUICulture) ?? key;

    public static string ProfileVersion => Get(nameof(ProfileVersion));
    public static string AddressVersion => Get(nameof(AddressVersion));
    public static string FirstLength => Get(nameof(FirstLength));
    public static string LastLength => Get(nameof(LastLength));
    public static string PhoneLength => Get(nameof(PhoneLength));
    public static string StreetLength => Get(nameof(StreetLength));
    public static string ExtraLength => Get(nameof(ExtraLength));
    public static string CityLength => Get(nameof(CityLength));
    public static string PostcodeLength => Get(nameof(PostcodeLength));
    public static string CountryLength => Get(nameof(CountryLength));
    public static string StreetRequired => Get(nameof(StreetRequired));
    public static string CityRequired => Get(nameof(CityRequired));
    public static string CountryRequired => Get(nameof(CountryRequired));
    public static string CurrentRequired => Get(nameof(CurrentRequired));
    public static string NewRequired => Get(nameof(NewRequired));
    public static string PasswordLength => Get(nameof(PasswordLength));
    public static string RepeatRequired => Get(nameof(RepeatRequired));
    public static string DeletionPassword => Get(nameof(DeletionPassword));
    public static string DeletionConfirmation => Get(nameof(DeletionConfirmation));
}
