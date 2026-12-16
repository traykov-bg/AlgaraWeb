using Algara.Data.Models;
using Algara.Web.Services.Scheduling;
using System.Text.Json;

namespace Algara.Web.ViewModels.Admin;

public sealed record ScheduleBacklogRow(int OrderN, string? Client, string? Phone, bool Delivery, bool Assembly,
    string? ProductName = null, string? ImageUrl = null, string? City = null);
public sealed record ScheduleCalendarVisit(int N, int OrderN, string? Client, DateOnly Date, TimeOnly? From,
    TimeOnly? To, string? Team, bool Delivery, bool Assembly, VisitStatus Status);
public sealed record ScheduleDashboard(DateOnly Week, DateOnly Today, List<ScheduleCalendarVisit> Visits,
    List<ScheduleBacklogRow> Backlog, int Page, bool HasMore, string? Search)
{
    public DateOnly Selected { get; init; }
    public DateOnly End { get; init; }
    public string Mode { get; init; } = "week";
    public bool Pending { get; init; }
    public int ToPlanCount { get; init; }
    public int PendingCount { get; init; }
    public List<ScheduleCalendarVisit> Cancelled { get; init; } = [];
    public Dictionary<int, string?> VisitCities { get; init; } = [];

    public static (DateOnly First, DateOnly End) Range(DateOnly selected, string mode)
    {
        static DateOnly Monday(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
        if (mode == "day") return (selected, selected.AddDays(1));
        if (mode != "month") return (Monday(selected), Monday(selected).AddDays(7));
        var first = new DateOnly(selected.Year, selected.Month, 1);
        return (Monday(first), Monday(first.AddMonths(1).AddDays(-1)).AddDays(7));
    }

    public DateOnly Move(int delta) => Mode switch
    {
        "day" => Selected.AddDays(delta),
        "month" => Selected.AddMonths(delta),
        _ => Selected.AddDays(7 * delta)
    };
}

public sealed record ScheduleOrderInfo(Order Order, string? Address, bool Delivery, bool Assembly, bool Ready,
    bool DepositReview, decimal? Shortfall)
{
    public string? ProductName { get; init; }
    public string? ImageUrl { get; init; }
}

public sealed record ScheduleOrderPage(ScheduleOrderInfo Info, List<ScheduleVisit> Visits,
    IReadOnlyDictionary<string, string> ActorNames);

public sealed record ScheduleTeamChoice(int N, string Name, bool IsActive, List<int> Members);
public sealed record SchedulePersonChoice(int N, string Name, bool IsActive);
public sealed record ScheduleEditor(ScheduleOrderInfo Info, VisitForm Form, List<ScheduleTeamChoice> Teams,
    List<SchedulePersonChoice> People, bool CanOverride, List<ScheduleCalendarVisit> Conflicts, DateOnly Today);

public sealed record ScheduleEventSnapshot(bool Delivery, bool Assembly, DateOnly Date, TimeOnly? ArrivalFrom,
    TimeOnly? ArrivalTo, string? TeamName, List<ScheduleEventMember>? Members, string? Status, string? Note);
public sealed record ScheduleEventMember(string PersonName);
public sealed record ScheduleEventChange(ScheduleEventSnapshot? Before, ScheduleEventSnapshot? After,
    bool CustomerAgreed, List<int>? ConflictVisitNs)
{
    public static ScheduleEventChange? Read(string? details)
    {
        if (string.IsNullOrEmpty(details)) return null;
        try { return JsonSerializer.Deserialize<ScheduleEventChange>(details); }
        catch (JsonException) { return null; }
    }
}

public static class ScheduleLabels
{
    public static string Work(bool delivery, bool assembly) =>
        delivery && assembly ? "DeliveryAssembly" : delivery ? "Delivery" : "Assembly";
}
