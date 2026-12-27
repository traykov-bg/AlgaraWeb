using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Services;

public sealed class ReportedDepositPaymentTests
{
    private readonly SalesReport november = new() { CompanyN = 1, Period = new(2026, 11, 1) };
    private readonly SalesReport december = new() { CompanyN = 1, Period = new(2026, 12, 1) };
    private readonly OrderPayment reduction = new()
    {
        OrderN = 19, ReversesN = 4, Kind = PaymentEntryKind.Correction, Amount = -100m,
        PaidOn = new(2026, 12, 5), RecordedAtUtc = new(2027, 1, 2), SubmissionId = Guid.NewGuid()
    };

    private bool Blocked(Document? document = null, string kind = "Deposit", OrderPayment? original = null)
    {
        SalesReportSource[] sources = [new() { Report = november, OrderN = 19, PaymentN = 4, Kind = kind }];
        Document[] documents = document == null ? [] : [document];
        return PaymentService.ClosedDepositSources(sources.AsQueryable(), new[] { november, december }.AsQueryable(),
            documents.AsQueryable(), reduction, original ?? new() { N = reduction.ReversesN!.Value }).Any();
    }

    [Fact]
    public void ProtectsTheOriginalMonthAndALaterClosedMonthOfTheSameIssuer()
    {
        Assert.True(Blocked());
        reduction.Kind = PaymentEntryKind.Refund;
        reduction.PaidOn = new(2026, 11, 30);
        Assert.True(Blocked());
        reduction.PaidOn = new(2027, 1, 1);
        Assert.False(Blocked());
    }

    [Fact]
    public void RestoringARefundUsesThePeriodOfTheRestorationAndTheOriginalReceipt()
    {
        reduction.ReversesN = 6;
        reduction.Amount = 40;
        var refund = new OrderPayment { Kind = PaymentEntryKind.Refund, N = 6, OrderN = 19, Amount = -100, ReversesN = 4 };
        Assert.True(Blocked(original: refund));
        refund.ReversesN = 10;
        Assert.False(Blocked(original: refund));
        refund.ReversesN = 4;
        reduction.PaidOn = new(2027, 1, 2);
        Assert.False(Blocked(original: refund));
    }

    [Fact]
    public void RequiresAnIncludedDepositAndAMonthlyReportOfItsIssuer()
    {
        Assert.False(Blocked(kind: "Deduction"));
        reduction.ReversesN = 10;
        Assert.False(Blocked());
        reduction.ReversesN = 4;
        december.IsSingle = true;
        Assert.False(Blocked());
        december.IsSingle = false;
        december.CompanyN = 2;
        Assert.False(Blocked());
    }

    [Fact]
    public void UsesTheActualHandoverEvenForAReplacementAndIgnoresCancelledOrIncomingDocuments()
    {
        var sale = new Document
        {
            OrderN = 19, DocumentTypeN = DocumentType.Receipt, Direction = DocumentDirection.Outgoing,
            DocumentDate = new(2027, 1, 3), CreatedAtUtc = new(2027, 1, 3), SubmissionId = Guid.NewGuid()
        };
        Assert.True(Blocked(sale));
        sale.OriginalCreatedAtUtc = new(2026, 12, 26);
        sale.PostedOn = new(2026, 12, 26);
        Assert.False(Blocked(sale));
        sale.IsCancelled = true;
        Assert.True(Blocked(sale));
        sale.IsCancelled = false;
        sale.Direction = DocumentDirection.Incoming;
        Assert.True(Blocked(sale));
    }

    [Fact]
    public void ClosedDepositCheckTranslatesTogetherWithTheHandoverAndPeriodConditions()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var sql = PaymentService.ClosedDepositSources(db.SalesReportSources, db.SalesReports, db.Documents, reduction, new() { N = 4 })
            .ToQueryString();
        Assert.Contains("OriginalCreatedAtUtc", sql);
        Assert.Contains("SalesReportSources", sql);
        Assert.Contains("IsSingle", sql);
    }
}
