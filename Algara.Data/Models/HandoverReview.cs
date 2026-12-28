namespace Algara.Data.Models;

// Each manual decision adds a row. A subsequent receipt is identified from the active documents.
public sealed class HandoverReview
{
    public int N { get; set; }
    public int CompanyN { get; set; }
    public int OrderN { get; set; }
    public string Action { get; set; } = "";
    public string Reason { get; set; } = "";
    public Guid SubmissionId { get; set; }
    public string ActorId { get; set; } = "";
    public string ActorName { get; set; } = "";
    public DateTimeOffset Created { get; set; }
}
