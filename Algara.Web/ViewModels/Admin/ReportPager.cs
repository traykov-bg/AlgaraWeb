using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;

namespace Algara.Web.ViewModels.Admin;

public sealed record ReportPager(string Action, int Page, int Pages, int Count, int PageSize, Dictionary<string, string> Filters)
{
    public const int DefaultSize = 10;
    public static IReadOnlyList<int> Sizes { get; } = [DefaultSize, 20, 50];
    public static int Normalize(int size) => Sizes.Contains(size) ? size : DefaultSize;
    public static int PageCount(int count, int size) => Math.Max(1, (int)Math.Ceiling(count / (double)size));
    public int First => Count == 0 ? 0 : (Page - 1) * PageSize + 1;
    public int Last => First + Math.Min(PageSize, Count - First + 1) - 1;

    public IEnumerable<int> Numbers() =>
        Enumerable.Range(Math.Max(1, Page - 2), Math.Min(Pages, Page + 2) - Math.Max(1, Page - 2) + 1)
            .Prepend(1).Append(Pages).Distinct();
}

// The other report's filters travel in the URL, without a return URL or session storage.
public sealed class PaymentTabs
{
    private static readonly string[] Balances = ["Search", "State", "PartnerN", "MethodN", "From", "To", "page", "pageSize"];
    private static readonly string[] Movements = ["From", "To", "Location", "MethodN", "Kind", "OrderN", "allDates", "page", "pageSize"];
    public Dictionary<string, string> Other { get; } = new();
    public string? Previous { get; }

    public PaymentTabs(bool movements, string? other, ReportPager current)
    {
        if (!string.IsNullOrEmpty(other) && other.Length <= 2500)
        {
            var query = QueryHelpers.ParseQuery(other);
            foreach (var key in movements ? Balances : Movements)
                if (query.TryGetValue(key, out var value)) Other[key] = value.ToString();
            Previous = QueryString.Create(Other.Select(x => KeyValuePair.Create(x.Key, (string?)x.Value))).Value;
        }
        var values = new Dictionary<string, string>(current.Filters)
        {
            ["page"] = current.Page.ToString(CultureInfo.InvariantCulture),
            ["pageSize"] = current.PageSize.ToString(CultureInfo.InvariantCulture)
        };
        Other["other"] = QueryString.Create(values.Select(x => KeyValuePair.Create(x.Key, (string?)x.Value))).Value!;
        if (!string.IsNullOrEmpty(Previous)) current.Filters["other"] = Previous;
    }
}
