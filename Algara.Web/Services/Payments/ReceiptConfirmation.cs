using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Checkout;

namespace Algara.Web.Services.Payments;

internal enum ReceiptConfirmationState
{
    Eligible, Confirmed, Shortfall, Manual, NoPermission, UnknownTerms, Expired, StockUnavailable, Review
}

// The same calculation drives the payment form and the locked post-payment check.
// The initial amount must be the balance before this receipt, including reversals.
internal sealed record ReceiptConfirmation(ReceiptConfirmationState State, decimal Shortfall = 0m, bool FullTransfer = false)
{
    internal static bool IsCandidate(Order order, OrderPayment payment) =>
        order.Status == OrderStatus.Pending && payment.OrderN == order.N &&
        payment.Kind == PaymentEntryKind.Receipt && payment.Amount > 0m;

    internal static bool WasExpired(Order order, decimal previouslyPaid, DateTime recordedAtUtc)
    {
        if (order.ExpiresAtUtc is not DateTime deadline || recordedAtUtc < deadline) return false;
        if (previouslyPaid <= 0m) return true;

        // A hold must have remained protected since the deadline. A pair of
        // late receipts must not silently revive a released reservation.
        var balance = order.Payments.Where(p => p.RecordedAtUtc < deadline).Sum(p => p.Amount);
        if (balance <= 0m) return true;
        foreach (var entry in order.Payments.Where(p => p.RecordedAtUtc >= deadline).OrderBy(p => p.N))
        {
            balance += entry.Amount;
            if (balance <= 0m) return true;
        }
        return false;
    }

    internal static async Task<ReceiptConfirmation> CheckAsync(ShopDbContext db, Order order, decimal paid,
        decimal previouslyPaid, DateTime recordedAtUtc, CancellationToken ct)
    {
        if (WasExpired(order, previouslyPaid, recordedAtUtc))
            return new(ReceiptConfirmationState.Expired);
        var terms = await OrderAutomation.AssessAsync(db, order, paid, ct);
        if (!terms.KnownTerms) return new(ReceiptConfirmationState.UnknownTerms);
        return new(terms.Sufficient ? ReceiptConfirmationState.Eligible : ReceiptConfirmationState.Shortfall,
            terms.Shortfall, terms.FullTransfer);
    }
}

// Created exclusively by the successful new-receipt path. A replay has no trigger.
internal sealed class ReceiptConfirmationAttempt(OrderPayment payment, decimal previouslyPaid)
{
    internal long PaymentN => payment.N;
    internal ReceiptConfirmation Result { get; private set; } = new(ReceiptConfirmationState.Review);

    internal bool Decline(ReceiptConfirmationState reason)
    {
        Result = new(reason);
        return false;
    }

    internal async Task<bool> EligibleAsync(ShopDbContext db, Order order, decimal paid, CancellationToken ct)
    {
        if (!ReceiptConfirmation.IsCandidate(order, payment) || payment.N <= 0 ||
            paid <= 0m || previouslyPaid + payment.Amount != paid) return false;
        var check = await ReceiptConfirmation.CheckAsync(db, order, paid, previouslyPaid, payment.RecordedAtUtc, ct);
        if (check.State == ReceiptConfirmationState.Eligible) return true;
        Result = check;
        return false;
    }
}
