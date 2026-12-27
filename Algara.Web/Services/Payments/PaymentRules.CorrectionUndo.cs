using Algara.Data.Models;
using static Algara.Data.Models.PaymentEntryKind;

namespace Algara.Web.Services.Payments;

public static partial class PaymentRules
{
    // An undo is a complete, opposite correction of a correction. Ordinary
    // partial corrections of a refund have a different source and stay active.
    private static IQueryable<UndoPair> UndoPairs(IQueryable<OrderPayment> ledger) =>
        from undo in ledger
        join change in ledger on undo.ReversesN equals (long?)change.N
        join source in ledger on change.ReversesN equals (long?)source.N
        where undo.Kind == Correction && change.Kind == Correction &&
            undo.OrderN == change.OrderN && change.OrderN == source.OrderN &&
            undo.Amount == -change.Amount && undo.N > change.N && change.N > source.N &&
            (source.Kind == Receipt && change.Amount < 0 && -change.Amount <= source.Amount ||
             source.Kind == Refund && change.Amount > 0 && change.Amount <= -source.Amount) &&
            !ledger.Any(other => other.ReversesN == undo.N ||
                other.ReversesN == change.N && other.N != undo.N)
        select new UndoPair { Change = change.N, Undo = undo.N };

    private sealed class UndoPair
    {
        public long Change { get; init; }
        public long Undo { get; init; }
    }

    // Apply to the complete ledger before filtering by report date or handover.
    // The audit trail and sums of signed payments always retain both records.
    internal static IQueryable<OrderPayment> EffectivePayments(IQueryable<OrderPayment> ledger)
    {
        var pairs = UndoPairs(ledger);
        return ledger.Where(p => p.Kind != Correction || !pairs.Any(x => x.Change == p.N || x.Undo == p.N));
    }

    public static Dictionary<long, long> CorrectionUndos(ICollection<OrderPayment> ledger) =>
        ledger.Count(p => p.Kind == Correction) < 2 ? [] :
            UndoPairs(ledger.AsQueryable()).ToDictionary(p => p.Change, p => p.Undo);

    public static OrderPayment? UndoSource(Order order, OrderPayment change, decimal paid,
        IReadOnlyDictionary<long, decimal> used)
    {
        if (change.Kind != Correction || change.OrderN != order.N || change.ReversesN == null ||
            order.Payments.Any(t => t.ReversesN == change.N)) return null;

        var source = order.Payments.SingleOrDefault(p => p.N == change.ReversesN && p.OrderN == order.N);
        if (source == null || source.N >= change.N) return null;
        if (source.Kind == Receipt && change.Amount < 0 && -change.Amount <= source.Amount) return source;

        // Undoing a positive correction reinstates the refund. Its original share
        // must still be free, even if another receipt covers the overall balance.
        if (source.Kind != Refund || change.Amount <= 0 || change.Amount > -source.Amount ||
            paid < change.Amount) return null;
        var receipt = order.Payments.SingleOrDefault(p => p.N == source.ReversesN && p.OrderN == order.N);
        return receipt != null && CanReverse(Refund, receipt) &&
            receipt.Amount - used.GetValueOrDefault(receipt.N) >= change.Amount ? source : null;
    }
}
