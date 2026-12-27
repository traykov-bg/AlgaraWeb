using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Authorization;
using Algara.Web.Controllers;
using Algara.Web.Services.Payments;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static Algara.Data.Models.PaymentEntryKind;

namespace Algara.UnitTests.Services;

public class CorrectionUndoTests
{
    private static OrderPayment Entry(long n, decimal amount, PaymentEntryKind kind = Receipt, long? source = null) =>
        new() { N = n, OrderN = 1026, Amount = amount, Kind = kind, ReversesN = source };

    private static Order Example() => new()
    {
        N = 1026, Status = OrderStatus.Delivered, TotalAmount = 768.98m, CreditedAmount = 320,
        PaymentDueOn = new(2026, 12, 21), Payments = [Entry(12, 768.98m)]
    };

    private static OrderPayment? Source(Order o, long n) => PaymentRules.UndoSource(o, o.Payments.Single(p => p.N == n),
        o.Payments.Sum(p => p.Amount), PaymentRules.AppliedAmounts(o.Payments));

    [Fact]
    public void CrossingZeroRequiresConfirmationAndCannotBypassTheRefundLimit()
    {
        var order = Example();
        var receipt = order.Payments.Single();
        Assert.Equal(0.01m, PaymentRules.NewDebt(order, 768.98m, receipt, 320.01m));
        Assert.Null(PaymentRules.ReversalError(order, 768.98m, Correction, receipt, 320));
        Assert.NotNull(PaymentRules.ReversalError(order, 768.98m, Correction, receipt, 320.01m));
        Assert.Null(PaymentRules.ReversalError(order, 768.98m, Correction, receipt, 320.01m, true));
        Assert.NotNull(PaymentRules.ReversalError(order, 768.98m, Refund, receipt, 320.01m, true));
        Assert.NotNull(PaymentRules.ReversalError(order, 768.98m, Correction, receipt, 769, true));
        order.Status = OrderStatus.Cancelled;
        Assert.Equal(0m, PaymentRules.NewDebt(order, 768.98m, receipt, 320.01m));
    }

    [Fact]
    public void Undo20RestoresThePaymentAndOverpaymentOnceWithoutAnAdditionalReceipt()
    {
        var order = Example();
        var receipt = order.Payments.Single();
        var day = new DateOnly(2026, 12, 27);
        order.Payments.Add(Entry(20, -320.01m, Correction, 12));
        Assert.Equal("Overdue", PaymentRules.State(order, 448.97m, day));
        Assert.Same(receipt, Source(order, 20));
        Assert.Null(Source(order, 12));
        order.Payments.Add(Entry(21, 320.01m, Correction, 20));
        var paid = order.Payments.Sum(p => p.Amount);
        Assert.Equal("Overpaid", PaymentRules.State(order, paid, day));
        Assert.Equal(21L, PaymentRules.CorrectionUndos(order.Payments)[20]);
        Assert.Equal(320m, PaymentRules.ReversalLimit(order, paid, Refund, receipt));
        Assert.Equal(768.98m, PaymentRules.ReversalLimit(order, paid, Correction, receipt));
        Assert.Null(Source(order, 20));
        Assert.Null(Source(order, 21));
        Assert.Same(receipt, PaymentRules.EffectivePayments(order.Payments.AsQueryable()).Single());
        order.Payments.Add(Entry(22, -320m, Refund, 12));
        Assert.Equal("Paid", PaymentRules.State(order, order.Payments.Sum(p => p.Amount), day));
        Assert.Equal(320m, PaymentRules.AppliedAmounts(order.Payments)[12]);
    }

    [Fact]
    public void UndoOfRefundCorrectionReinstatesOnlyThatPartOfOriginalRefund()
    {
        var order = Example();
        order.Payments.Add(Entry(13, -320, Refund, 12));
        order.Payments.Add(Entry(14, 120, Correction, 13));
        order.Payments.Add(Entry(15, 50, Correction, 13));
        Assert.Equal(13L, Source(order, 14)!.N);
        order.Payments.Add(Entry(16, -120, Correction, 14));
        var used = PaymentRules.AppliedAmounts(order.Payments.Reverse());
        Assert.Equal(270m, used[12]);
        Assert.Equal(50m, used[13]);
        Assert.Equal(new long[] { 12, 13, 15 }, PaymentRules.EffectivePayments(order.Payments.AsQueryable()).Select(p => p.N));
        Assert.Null(Source(order, 14));
        Assert.Null(Source(order, 16));
    }

    [Fact]
    public void CannotUndoRestorationAlreadyUsedByAnotherRefundEvenWithOtherMoney()
    {
        var order = Example();
        order.Payments.Add(Entry(13, -768.98m, Refund, 12));
        order.Payments.Add(Entry(14, 120, Correction, 13));
        order.Payments.Add(Entry(15, -0.01m, Refund, 12));
        order.Payments.Add(Entry(16, 200));
        Assert.Null(Source(order, 14));
    }

    [Theory]
    [InlineData("partial")]
    [InlineData("otherOrder")]
    [InlineData("duplicate")]
    [InlineData("chain")]
    public void InvalidPairsDoNotReleaseTheOriginalOrDisappearFromReports(string problem)
    {
        var order = Example();
        order.Payments.Add(Entry(20, -320.01m, Correction, 12));
        var undo = Entry(21, problem == "partial" ? 320 : 320.01m, Correction, 20);
        if (problem == "otherOrder") undo.OrderN++;
        order.Payments.Add(undo);
        if (problem == "duplicate") order.Payments.Add(Entry(22, 320.01m, Correction, 20));
        if (problem == "chain") order.Payments.Add(Entry(22, -320.01m, Correction, 21));
        Assert.Empty(PaymentRules.CorrectionUndos(order.Payments));
        Assert.Equal(320.01m, PaymentRules.AppliedAmounts(order.Payments)[12]);
        Assert.Equal(order.Payments.Count, PaymentRules.EffectivePayments(order.Payments.AsQueryable()).Count());
    }

    [Fact]
    public void MatchingCorrectionsTranslateBeforeLedgerDateFiltering()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var sql = PaymentRules.EffectivePayments(db.OrderPayments)
            .Where(p => p.PaidOn <= new DateOnly(2026, 12, 27)).ToQueryString();
        Assert.Contains("ReversesN", sql);
        Assert.Contains("NOT EXISTS", sql);
    }

    [Fact]
    public void UndoRequiresExplicitPostWithCorrectionPermissionAndAntiforgery()
    {
        var action = typeof(AdminPaymentsController).GetMethod(nameof(AdminPaymentsController.UndoCorrection))!;
        var attributes = action.GetCustomAttributes(false);
        Assert.Single(attributes.OfType<HttpPostAttribute>());
        Assert.Single(attributes.OfType<ValidateAntiForgeryTokenAttribute>());
        Assert.Contains("Payments.Correct", attributes.OfType<RequirePermissionAttribute>().Single().Permissions);
    }
}
