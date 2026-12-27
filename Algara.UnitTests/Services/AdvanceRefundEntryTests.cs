using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Services;

public sealed class AdvanceRefundEntryTests
{
    private const long PaymentN = 5_000_000_001L;

    private static PaymentForm Form() => new()
    {
        PaidOn = new(2026, 12, 22),
        Methods = [new PaymentMethod { N = 1, Name = "В брой" }],
        Order = new Order
        {
            N = 42, Status = OrderStatus.Confirmed, TotalAmount = 1200m,
            Payments =
            [
                new() { N = 10, OrderN = 42, Kind = PaymentEntryKind.Receipt, Amount = 240m },
                new() { N = PaymentN, OrderN = 42, Kind = PaymentEntryKind.Receipt, Amount = 360m },
                new() { N = PaymentN + 1, OrderN = 42, Kind = PaymentEntryKind.Refund, Amount = -60m, ReversesN = PaymentN }
            ]
        },
        Paid = 540m
    };

    [Fact]
    public void PrefillSelectsOnlyTheRequestedReceiptAndLeavesTheActualRefundForTheOperator()
    {
        var form = Form();
        var entries = form.Order.Payments.ToArray();
        Assert.Null(form.AdvanceRefundLimit);
        form.PrepareAdvanceRefund(PaymentN, 300m);
        Assert.Equal(PaymentEntryKind.Refund, form.Kind);
        Assert.Equal(PaymentN, form.ReversesN);
        Assert.Equal(300m, form.AdvanceRefundLimit);
        Assert.Empty(form.Amount);
        Assert.Null(form.MethodN);
        Assert.Empty(form.Location);
        Assert.Null(form.Note);
        Assert.Equal(new DateOnly(2026, 12, 22), form.PaidOn);
        Assert.Equal(entries, form.Order.Payments);
    }

    [Theory]
    [InlineData(540, 360, 300)]
    [InlineData(540, 180, 180)]
    [InlineData(100, 300, 100)]
    public void LimitRespectsTheInvoiceTheOriginalReceiptAndTheOrder(int paid, int available, int expected)
    {
        var form = Form();
        form.Paid = paid;
        form.PrepareAdvanceRefund(PaymentN, available);
        Assert.Equal((decimal)expected, form.AdvanceRefundLimit);
    }

    [Fact]
    public void CorrectedRefundRestoresThePaymentShareWithinTheInvoiceLimit()
    {
        var form = Form();
        form.Order.Payments.Add(new()
        {
            N = PaymentN + 2, OrderN = 42, Kind = PaymentEntryKind.Correction, Amount = 40m,
            ReversesN = PaymentN + 1
        });
        form.Paid += 40m;

        form.PrepareAdvanceRefund(PaymentN, 360m);
        Assert.Equal(340m, form.AdvanceRefundLimit);
        form.PrepareAdvanceRefund(PaymentN, 310m);
        Assert.Equal(310m, form.AdvanceRefundLimit);
    }

    [Fact]
    public void AStaleOrExhaustedReceiptNeverSelectsAnotherPayment()
    {
        static void Unavailable(PaymentForm form, long id, decimal limit = 300m)
        {
            form.PrepareAdvanceRefund(id, limit);
            Assert.Equal(0m, form.AdvanceRefundLimit);
            Assert.Null(form.ReversesN);
        }

        Unavailable(Form(), 999);
        Unavailable(Form(), PaymentN + 1);
        Unavailable(Form(), PaymentN, 0m);
        var otherOrder = Form();
        otherOrder.Order.N++;
        Unavailable(otherOrder, PaymentN);
        var exhausted = Form();
        exhausted.Order.Payments.Add(new()
        {
            OrderN = 42, N = PaymentN + 2, Kind = PaymentEntryKind.Refund, ReversesN = PaymentN, Amount = -300m
        });
        Unavailable(exhausted, PaymentN);
        var unavailableMethod = Form();
        unavailableMethod.Methods.Clear();
        Unavailable(unavailableMethod, PaymentN);
    }
}
