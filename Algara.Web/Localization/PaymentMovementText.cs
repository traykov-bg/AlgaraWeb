using Algara.Data.Models;
using System.Globalization;

namespace Algara.Web.Localization;

public sealed class PaymentMovementText
{
    public static string KindKey(PaymentEntryKind kind) => "Kind" + kind;
    public static string TotalKey(PaymentEntryKind kind) => "Total" + kind;

    public static string MethodName(PaymentMethod method)
        => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en" && !string.IsNullOrWhiteSpace(method.EnglishName)
            ? method.EnglishName : method.Name;
}
