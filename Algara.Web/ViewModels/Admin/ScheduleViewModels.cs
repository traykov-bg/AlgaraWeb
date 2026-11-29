using Algara.Data.Models;
using Algara.Web.Services.Scheduling;
using System.Text.Json;

namespace Algara.Web.ViewModels.Admin;

public sealed record ScheduleBacklogRow(int OrderN, string? Client, string? Phone, bool Delivery, bool Assembly);
public sealed record ScheduleCalendarVisit(int N, int OrderN, string? Client, DateOnly Date, TimeOnly? From,
    TimeOnly? To, string? Team, bool Delivery, bool Assembly, VisitStatus Status);
public sealed record ScheduleDashboard(DateOnly Week, DateOnly Today, List<ScheduleCalendarVisit> Visits,
    List<ScheduleBacklogRow> Backlog, int Page, bool HasMore, string? Search);

public sealed record ScheduleOrderInfo(Order Order, string? Address, bool Delivery, bool Assembly, bool Ready,
    bool DepositReview, decimal? Shortfall);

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
