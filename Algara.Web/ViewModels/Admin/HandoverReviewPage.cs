using Algara.Data.Models;
using Algara.Web.Services.Warehouse;

namespace Algara.Web.ViewModels.Admin;

public sealed record HandoverReviewRow(int OrderN, OrderStatus Status, DateOnly? Day, decimal Total,
    string State, int? ReceiptN, string? Number, string? Hint = null)
{
    public DateOnly? DeliveredOn { get; init; }
}

public sealed record HandoverReviewEvent(string Action, string Reason, DateTimeOffset Created, string Actor);

public sealed record HandoverReviewPayment(long N, DateOnly Day, decimal Amount, string Method, PaymentEntryKind Kind);

public sealed record HandoverReviewStock(int Deducted, int Reserved, int? Quantity, int? Free,
    DateOnly Activated, string? Store, string? Description);

public sealed record HandoverReviewPeriod(DateOnly Month, string? Number, decimal Total, bool Included);

public sealed record HandoverReviewDetail(HandoverReviewRow Row, int Quantity, int Services, decimal Delivery,
    DateOnly? IssuedOn, HandoverReviewStock? Stock, HandoverReviewPayment[]? Payments, decimal? Balance,
    HandoverReviewPeriod[] Periods, HandoverReviewEvent[] History, bool CanIssue, string? IssueProblem,
    bool CanLeave, string? Ticket, bool FreeDelivery)
{
    public HandoverDateReview? DeliveryDate { get; init; }
    public bool HistoricalInvoice { get; init; }
    public bool CheckInvoice { get; init; }
}

public sealed record HandoverDateReview(DateOnly Earliest, DateOnly Today, DateOnly? Proposed, long? EventN,
    int? SecondsAfterShipment, string? Ticket, string? Problem);

internal sealed record HandoverDateRequest(Guid SubmissionId, int CompanyN, int OrderN, string Version,
    string Source, DateOnly? DeliveredOn, string Reason, bool Verified);

public sealed record HandoverReviewPage(string Company, OrderDocumentMode Mode, bool Done, int PendingCount,
    int DoneCount, int Page, int Pages, HandoverReviewRow[] Rows, HandoverReviewDetail? Detail, string? Error);

public sealed record HandoverReviewRequest(Guid SubmissionId, int CompanyN, int OrderN, string Version,
    string Action, string Reason);
