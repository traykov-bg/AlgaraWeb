using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Services;

public sealed class PaymentMovementTests
{
    [Fact]
    public void FilteredOrderNetIncludesSignedCorrectionsButExcludesOneSidedAllocation()
    {
        var day = new DateOnly(2026, 12, 5);
        OrderPayment[] ledger =
        [
            new() { N = 1, OrderN = 1, PaidOn = day, Amount = 70.50m, Kind = PaymentEntryKind.Receipt },
            new() { N = 2, OrderN = 1, PaidOn = day, Amount = -15m, Kind = PaymentEntryKind.Refund },
            new() { N = 3, OrderN = 1, PaidOn = day, Amount = 5.25m, Kind = PaymentEntryKind.Correction },
            new() { N = 4, OrderN = 1, PaidOn = day, Amount = -3m, Kind = PaymentEntryKind.Correction },
            new() { N = 5, OrderN = 1, PaidOn = day, Amount = -30m, Kind = PaymentEntryKind.Allocation },
            new() { N = 6, OrderN = 2, PaidOn = day, Amount = 30m, Kind = PaymentEntryKind.Allocation },
            new() { N = 7, OrderN = 1, PaidOn = day.AddDays(-1), Amount = 20m, Kind = PaymentEntryKind.Receipt }
        ];

        var query = PaymentMovements.Filter(ledger.AsQueryable(), new() { From = day, To = day, OrderN = 1 });
        var rows = PaymentMovements.Rows(query).ToList();
        var totals = PaymentMovementTotals.FromRows(rows);

        Assert.Equal(new long[] { 5, 4, 3, 2, 1 }, rows.Select(r => r.N));
        Assert.Equal(57.75m, totals.Net);
        Assert.Equal(2.25m, totals.For(PaymentEntryKind.Correction).Amount);
        Assert.Equal(-30m, totals.For(PaymentEntryKind.Allocation).Amount);
    }
}
