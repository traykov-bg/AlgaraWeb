namespace Algara.Data.Models;

public sealed class OrderAutomationSettings
{
    public int N { get; set; } = 1;
    public bool AutoCancel { get; set; } = true;
    public int ExpiryDays { get; set; } = 7;
    public int ReminderHours { get; set; } = 24;
    public bool AutoConfirm { get; set; } = true;
    public bool NotifyOverdue { get; set; } = true;
    public byte[] RowVersion { get; set; } = [];

    // The customer's deadline is fixed at creation, including the absence of one.
    public DateTime? Deadline(DateTime createdUtc) => AutoCancel ? createdUtc.AddDays(ExpiryDays) : null;
}
