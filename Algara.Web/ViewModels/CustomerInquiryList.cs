using Algara.Data.Models;

namespace Algara.Web.ViewModels;

public sealed record CustomerInquiryRow(int N, InquiryStatus Status, DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc, string? ProductName, string Summary, string? ImageUrl, decimal? Price, int? OrderN);

public sealed class CustomerInquiryList
{
    public const int PageSize = 50;
    public List<CustomerInquiryRow> Items { get; } = [];
    public int Total { get; }
    public int ReplyCount { get; }
    public int WaitingCount { get; }
    public int HistoryCount { get; }
    public int Page { get; }
    public int PageCount { get; }
    public string? Filter { get; }

    public static string? NormalizeFilter(string? filter) =>
        filter is "reply" or "waiting" or "history" ? filter : null;

    // Both the counters and the paged query use the same grouping.
    private static string Group(InquiryStatus status) => status switch
    {
        InquiryStatus.Offered => "reply",
        InquiryStatus.New or InquiryStatus.InProgress => "waiting",
        _ => "history"
    };

    public CustomerInquiryList(IReadOnlyDictionary<InquiryStatus, int> counts, string? filter, int page)
    {
        int Count(string? key) => counts.Where(c => key == null || Group(c.Key) == key).Sum(c => c.Value);
        Filter = NormalizeFilter(filter);
        Total = Count(null);
        ReplyCount = Count("reply");
        WaitingCount = Count("waiting");
        HistoryCount = Count("history");
        PageCount = Math.Max(1, (int)Math.Ceiling(Count(Filter) / (double)PageSize));
        Page = Math.Clamp(page, 1, PageCount);
    }

    public IQueryable<FurnitureInquiry> ApplyPage(IQueryable<FurnitureInquiry> own)
    {
        if (Filter != null)
        {
            var statuses = Enum.GetValues<InquiryStatus>().Where(s => Group(s) == Filter).ToArray();
            own = own.Where(q => statuses.Contains(q.Status));
        }
        return own.OrderByDescending(q => q.N).Skip((Page - 1) * PageSize).Take(PageSize);
    }
}
