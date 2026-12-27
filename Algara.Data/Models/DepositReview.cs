namespace Algara.Data.Models;

// Each confirmation or reopening appends a revision. The monthly snapshot references
// the accepted revision, never a mutable "latest" decision for a closed month.
public sealed class DepositReview
{
    public int N { get; set; }
    public int CompanyN { get; set; }
    public int OrderN { get; set; }
    public DateOnly Period { get; set; }
    public Guid SubmissionId { get; set; }
    public string ActorId { get; set; } = "";
    public string ActorName { get; set; } = "";
    public DateTimeOffset Created { get; set; }
    public string Fingerprint { get; set; } = "";
    public bool Reopened { get; set; }
    public string Choices { get; set; } = "[]";
    public string? Settlement { get; set; }
    public string? Note { get; set; }
    public DateOnly? RefundDate { get; set; }
    public decimal RefundAmount { get; set; }
    public string Snapshot { get; set; } = "";
}
