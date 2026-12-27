namespace Algara.Web.ViewModels.Admin;

public sealed record DepositChoice(string PaymentN, string Kind);

public sealed record DepositPaymentRow(string PaymentN, DateOnly Day, string Kind, long Amount, long Balance,
    string? OriginalN, string? ReportNumber, string? ReportMonth, string? Note, bool NeedsChoice);

public sealed record DepositReviewHistory(string Actor, DateTimeOffset Created, bool Reopened, DepositChoice[] Choices,
    string? Settlement, string? Note, DateOnly? RefundDate, long RefundCents);

public sealed record DepositReviewPage(string Month, int OrderN, string Company, DepositPaymentRow[] Payments,
    SalesReportDocument? Receipt, long CurrentTotal, long CurrentOrderTotal, long ErrorOrderTotal, long OldBalance,
    long NewBalance, DateOnly Through, string? Ticket, DepositReviewHistory[] History, bool Resolved, bool Closed,
    string? Error, bool ReceiptIncluded);

public sealed record DepositReviewStatus(int OrderN, int Revision, bool Resolved, int Count, long Amount, string Fingerprint);

internal sealed record DepositReviewContext(DepositPaymentRow[] Payments, SalesReportDocument? Receipt,
    long ErrorOrderTotal, long OldBalance, long NewBalance, bool ReceiptIncluded, bool CanResolve);

public sealed record DepositReviewRequest(Guid SubmissionId, int CompanyN, int OrderN, DateOnly Period,
    DateOnly ReviewedOn, string Version, bool Reopen, DepositChoice[] Choices,
    string? Settlement, string? Note, DateOnly? RefundDate, decimal RefundAmount);
