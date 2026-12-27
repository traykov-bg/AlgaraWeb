using Algara.Data.Models;

namespace Algara.Web.ViewModels.Admin;

public sealed record HandoverCancellation(Document Receipt, Order Order, int CompanyN, string Store, decimal Paid, DateOnly Today)
{
    public string? Blocked { get; set; }
    public string? Ticket { get; set; }
}

public sealed record HandoverCancellationRequest(int DocumentN, int CompanyN, Guid SubmissionId, string Fingerprint);
