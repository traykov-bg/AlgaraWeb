using Algara.Data.Models;

namespace Algara.Web.ViewModels.Admin;

public sealed record AdvancesPage(string CompanyName, string? Search, int Page, int PageSize, int Count,
    AdvanceOrderSummary? Order, List<AdvancePaymentRow> Rows);

public sealed record AdvanceOrderSummary(int N, string? Customer, string Items, OrderStatus Status,
    decimal Total, decimal Received, decimal Refunded, decimal Transferred, decimal Invoiced, decimal Deducted,
    int? ReceiptN, WarehouseOption? FinalInvoice)
{
    public decimal Balance => (Status == OrderStatus.Cancelled ? 0m : Total) - Received + Refunded - Transferred;
}

public sealed record AdvancePaymentRow(long N, int OrderN, string? Customer, DateOnly PaidOn, string Method,
    decimal Amount, AdvancePaymentLink? Link, List<AdvanceAdjustment> Adjustments);

public sealed record AdvanceAdjustment(long N, PaymentEntryKind Kind, DateOnly PaidOn, string Method, decimal Amount);

public sealed record AdvancePaymentLink(WarehouseOption? Invoice, bool Deducted, bool Changed, bool ExceedsOrder,
    bool FullyCredited = false)
{
    public bool NeedsReview => Changed || ExceedsOrder;
    public bool CanIssue { get; init; }
    public bool CanRegisterExternal { get; init; }
    public bool IsExternal { get; init; }

    public static AdvancePaymentLink ForCandidate(bool canIssue, bool canRegister, bool changed,
        decimal amount, decimal available)
    {
        var exceeds = amount > available;
        return new(null, false, changed, exceeds)
        {
            CanIssue = canIssue && !changed && !exceeds,
            CanRegisterExternal = canRegister && !changed && !exceeds
        };
    }
}
