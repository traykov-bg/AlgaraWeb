using Algara.Data.Models;
using Algara.Web.Services.Warehouse;

namespace Algara.Web.ViewModels.Admin;

public sealed record HandoverReviewRow(int OrderN, OrderStatus Status, DateOnly? Day, decimal Total,
    string State, int? ReceiptN, string? Number, string? Hint = null);

public sealed record HandoverReviewEvent(string Action, string Reason, DateTimeOffset Created, string Actor);

public sealed record HandoverReviewPayment(long N, DateOnly Day, decimal Amount, string Method, PaymentEntryKind Kind);

public sealed record HandoverReviewStock(int Deducted, int Reserved, int? Quantity, int? Free,
    DateOnly Activated, string? Store, string? Description);

public sealed record HandoverReviewPeriod(DateOnly Month, string? Number, decimal Total, bool Included);

public sealed record HandoverReviewDetail(HandoverReviewRow Row, int Quantity, int Services, decimal Delivery,
    DateOnly? IssuedOn, HandoverReviewStock? Stock, HandoverReviewPayment[]? Payments, decimal? Balance,
    HandoverReviewPeriod[] Periods, HandoverReviewEvent[] History, bool CanIssue, string? IssueProblem,
    bool CanLeave, string? Ticket, bool FreeDelivery);

public sealed record HandoverReviewPage(string Company, OrderDocumentMode Mode, bool Done, int PendingCount,
    int DoneCount, int Page, int Pages, HandoverReviewRow[] Rows, HandoverReviewDetail? Detail, string? Error);

public sealed record HandoverReviewRequest(Guid SubmissionId, int CompanyN, int OrderN, string Version,
    string Action, string Reason);
