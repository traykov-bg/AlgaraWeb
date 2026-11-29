namespace Algara.Data.Models;

public enum VisitStatus { Provisional, Confirmed, Completed, Cancelled }

public class SchedulePerson
{
    public int N { get; set; }
    public string Name { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public byte[] RowVersion { get; set; } = [];
}

public class ScheduleTeam
{
    public int N { get; set; }
    public string Name { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public byte[] RowVersion { get; set; } = [];
    public ICollection<ScheduleTeamMember> Members { get; set; } = [];
}

public class ScheduleTeamMember
{
    public int TeamN { get; set; }
    public ScheduleTeam Team { get; set; } = null!;
    public int PersonN { get; set; }
    public SchedulePerson Person { get; set; } = null!;
}

public class ScheduleVisit
{
    public int N { get; set; }
    public int OrderN { get; set; }
    public Order Order { get; set; } = null!;
    public Guid SubmissionId { get; set; }
    public bool Delivery { get; set; }
    public bool Assembly { get; set; }
    public DateOnly Date { get; set; }
    public TimeOnly? ArrivalFrom { get; set; }
    public TimeOnly? ArrivalTo { get; set; }
    public int? TeamN { get; set; }
    public ScheduleTeam? Team { get; set; }
    public string? TeamName { get; set; }
    public string? Note { get; set; }
    public VisitStatus Status { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public byte[] RowVersion { get; set; } = [];
    public ICollection<ScheduleVisitMember> Members { get; set; } = [];
    public ICollection<ScheduleVisitEvent> Events { get; set; } = [];
}

public class ScheduleVisitMember
{
    public int VisitN { get; set; }
    public ScheduleVisit Visit { get; set; } = null!;
    public int PersonN { get; set; }
    public SchedulePerson Person { get; set; } = null!;
    public string PersonName { get; set; } = "";
}

public class ScheduleVisitEvent
{
    public int N { get; set; }
    public int VisitN { get; set; }
    public ScheduleVisit Visit { get; set; } = null!;
    public string Action { get; set; } = "";
    public string ActorId { get; set; } = "";
    public DateTime AtUtc { get; set; }
    public string? Reason { get; set; }
    public string? Details { get; set; }
}
