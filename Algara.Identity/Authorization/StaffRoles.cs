namespace Algara.Identity.Authorization;

public static class StaffRoles
{
    public const string Admin = "Admin";
    public const string Moderator = "Moderator";
    public const string CatalogEditor = "CatalogEditor";
    public const string OrderManager = "OrderManager";
    public const string CustomPrefix = "Custom:";
    public const int MaxCustomNameLength = 80;

    /// <summary>Only the built-in staff roles have default permissions.</summary>
    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly(new[] { Admin, Moderator, CatalogEditor, OrderManager });

    private static readonly HashSet<string> ReservedNames = All.Append("User")
        .SelectMany(name => new[] { name, DisplayName(name) })
        .Append("Служител за поръчки")
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    // Unknown legacy roles must not gain access simply because they have stored grants.
    public static bool IsStaff(string? name) => name != null &&
        (All.Contains(name, StringComparer.Ordinal) ||
         name.StartsWith(CustomPrefix, StringComparison.Ordinal) && name == CustomName(name[CustomPrefix.Length..]));

    /// <summary>Returns the canonical database key, or an empty string for invalid or reserved names.</summary>
    public static string CustomName(string? displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName) || displayName.Length > MaxCustomNameLength ||
            displayName.Any(c => !char.IsLetterOrDigit(c) && c is not (' ' or '-' or '.' or '/' or '(' or ')')) ||
            !displayName.Any(char.IsLetterOrDigit))
            return string.Empty;

        var label = string.Join(' ', displayName.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Normalize();
        return ReservedNames.Contains(label) ? string.Empty : CustomPrefix + label;
    }

    public static string DisplayName(string name) => name switch
    {
        Admin => "Администратор",
        Moderator => "Модератор",
        CatalogEditor => "Редактор на каталог",
        OrderManager => "Мениджър поръчки",
        "User" => "Клиент",
        _ => name.StartsWith(CustomPrefix, StringComparison.Ordinal) && IsStaff(name)
            ? name[CustomPrefix.Length..] : name
    };
}
