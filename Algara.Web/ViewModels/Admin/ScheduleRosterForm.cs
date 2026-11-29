using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;

namespace Algara.Web.ViewModels.Admin;

public sealed record ScheduleRosterPerson(int N, string Name, bool IsActive);
public sealed record ScheduleRosterTeam(int N, string Name, bool IsActive, List<ScheduleRosterPerson> Members);
public sealed record ScheduleRosterIndex(List<ScheduleRosterTeam> Teams, List<ScheduleRosterPerson> People);

public sealed class ScheduleRosterForm
{
    public string? Name { get; set; }
    public bool IsActive { get; set; } = true;
    public string? Version { get; set; }
    public List<int> MemberNs { get; set; } = [];

    [BindNever, ValidateNever] public bool IsTeam { get; set; }
    [BindNever, ValidateNever] public List<ScheduleRosterPerson> People { get; set; } = [];
}
