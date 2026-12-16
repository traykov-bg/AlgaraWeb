using System.Globalization;
using Algara.Data.Models;

namespace Algara.Web.ViewModels.Admin;

public sealed class PaymentMovementFilter
{
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public int? MethodN { get; set; }
    public string? Location { get; set; }
    public PaymentEntryKind? Kind { get; set; }
    public int? OrderN { get; set; }

    public void ApplyInitialPeriod(DateOnly today, bool datesSubmitted)
    {
        if (!datesSubmitted && From == null && To == null) From = today.AddMonths(-1);
    }

    public Dictionary<string, string> RouteValues()
    {
        var values = new Dictionary<string, string>();
        if (From is { } from) values[nameof(From)] = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (To is { } to) values[nameof(To)] = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (MethodN is { } method) values[nameof(MethodN)] = method.ToString(CultureInfo.InvariantCulture);
        if (!string.IsNullOrEmpty(Location)) values[nameof(Location)] = Location;
        if (Kind is { } kind) values[nameof(Kind)] = kind.ToString();
        if (OrderN is { } order) values[nameof(OrderN)] = order.ToString(CultureInfo.InvariantCulture);
        return values;
    }
}

public sealed record PaymentMovementRow(long N, int OrderN, DateOnly PaidOn, PaymentEntryKind Kind,
    decimal Amount, string MethodName, string Location, string ActorName, string? Note, long? ReversesN, int? RelatedOrderN);

public sealed record PaymentMovementSubtotal(PaymentEntryKind Kind, int Count, decimal Amount);

public sealed class PaymentMovementTotals(IReadOnlyList<PaymentMovementSubtotal> subtotals)
{
    public int Count => subtotals.Sum(s => s.Count);
    public decimal Net => subtotals.Where(s => s.Kind != PaymentEntryKind.Allocation).Sum(s => s.Amount);
    public PaymentMovementSubtotal For(PaymentEntryKind kind) => subtotals.SingleOrDefault(s => s.Kind == kind) ?? new(kind, 0, 0m);

    public static PaymentMovementTotals FromRows(IEnumerable<PaymentMovementRow> rows)
        => new(rows.GroupBy(r => r.Kind).Select(g => new PaymentMovementSubtotal(g.Key, g.Count(), g.Sum(r => r.Amount))).ToList());
}

public sealed class PaymentMovementReport
{
    public int PageSize { get; init; } = ReportPager.DefaultSize;
    public required PaymentMovementFilter Filter { get; init; }
    public IReadOnlyDictionary<int, string?> Customers { get; init; } = new Dictionary<int, string?>();
    public required IReadOnlyList<PaymentMethod> Methods { get; init; }
    public IReadOnlyList<PaymentMovementRow> Rows { get; init; } = [];
    public PaymentMovementTotals Totals { get; init; } = new([]);
    public int Page { get; init; } = 1;
    public int Pages { get; init; } = 1;
}
