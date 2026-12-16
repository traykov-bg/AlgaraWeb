using Algara.Data.Models;

namespace Algara.Web.ViewModels.Admin;

// A null counter means this section must not be shown, even as a zero.
public sealed record AdminTaskCounts(DateOnly Today, int? Pending, int? Confirmed, int? Inquiries, int? Visits)
{
    public int Open => (Pending ?? 0) + (Confirmed ?? 0) + (Inquiries ?? 0) + (Visits ?? 0);
    public bool HasWorkSections => Pending.HasValue || Inquiries.HasValue;
}

public sealed record DashboardOrder(int N, string? Client, string? Product, int? ProductN, DateTime Created,
    decimal Amount, bool Ready, bool InProduction);
public sealed record DashboardInquiry(int N, string Client, string? Product, int? ProductN, DateTime ReceivedUtc, string Channel);
public sealed record DashboardTile(string Action, string Title, int Count, string Caption, string Icon);

public sealed class AdminDashboardViewModel(AdminTaskCounts counts, DateOnly selected)
{
    public AdminTaskCounts Counts { get; } = counts;
    public DateOnly Selected { get; } = selected;
    public DateOnly WeekStart { get; } = ScheduleDashboard.Range(selected, "week").First;
    public string Queue { get; set; } = "pending";
    public List<DashboardTile> Directory { get; } = [];
    public List<DashboardOrder> Pending { get; set; } = [];
    public List<DashboardOrder> Confirmed { get; set; } = [];
    public List<DashboardInquiry> Inquiries { get; set; } = [];
    public List<ScheduleCalendarVisit> Visits { get; set; } = [];
    public Dictionary<DateOnly, int> VisitCounts { get; set; } = [];
    public Dictionary<int, string?> Images { get; set; } = [];
    public List<Product> Products { get; set; } = [];
    public bool CreateOrder { get; set; }
    public bool CreateInquiry { get; set; }
    public bool CreateProduct { get; set; }
}
