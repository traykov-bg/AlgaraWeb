using Algara.Data.Models;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using static Algara.Web.Services.Warehouse.SalesReportRules;

namespace Algara.UnitTests.Services;

public sealed class DepositReviewTests
{
    private static readonly DateOnly MonthStart = new(2026, 12, 1);
    private static readonly DateOnly Paid = MonthStart.AddDays(4);
    private static readonly DateOnly Sold = MonthStart.AddDays(25);
    private static readonly ReportEntry Original = new(19, null, 4, "Deposit", MonthStart.AddMonths(-1), "1", 541.67m, 650m, false);

    private static ReportPayment Payment(long id, decimal amount, long? source = 4,
        PaymentEntryKind kind = PaymentEntryKind.Correction, DateOnly? date = null) =>
        new(id, 19, kind, date ?? Paid, DateTime.UnixEpoch.AddMinutes(id), Guid.NewGuid(), amount, source, "Каса");

    private static ReportPayment[] Movements() =>
    [
        Payment(4, 650, null, PaymentEntryKind.Receipt, MonthStart.AddDays(-2)),
        Payment(5, -100), Payment(6, -100, 4, PaymentEntryKind.Refund), Payment(7, 100, 6),
        Payment(8, -100), Payment(9, -100), Payment(10, 100, null, PaymentEntryKind.Receipt)
    ];

    private static Document Receipt(DateOnly day) => new()
    {
        DocumentTypeN = DocumentType.Receipt, Direction = DocumentDirection.Outgoing,
        N = 7, Number = "7", OrderN = 19, PartnerN = 31, StoreN = 11, DocumentDate = day,
        PartnerSnapshot = """{"Site":{"SiteName":"Клиент на дребно"}}""",
        IssuerSnapshot = """{"Site":{"SiteName":"Магазин"}}""",
        NetAmount = 791.24m, VatAmount = 158.25m, TotalAmount = 949.49m, PaidAtIssue = 450,
        Items =
        [
            new() { N = 1, ProductN = 8, Quantity = -1, UnitPrice = 949.49m, UnitPriceIncludesVat = true, VatRate = 20 }
        ]
    };

    private static ReportAccount Account(DateOnly? sale = null, ReportEntry[]? history = null,
        DateOnly? period = null, bool split = false) =>
        new(period ?? MonthStart, new(19, 31, null, false, OrderStatus.Confirmed, false, 949.49m, false, split),
            new("retail", "Клиент"), sale.HasValue ? [new(7, 19, "7", sale.Value, DateTime.MaxValue, Guid.NewGuid(), 31)] : [],
            [], [], [], history ?? [Original], [Original.Period], []);

    private static SalesReportData Draft(SalesReportDocument[] rows, bool resolved) =>
        new(44, "Алгара", "123", null, "София", Month(MonthStart), Sold, rows)
        {
            DepositReviews = [new(19, resolved ? 1 : 0, resolved, 3, 30000, "fingerprint")]
        };

    [Fact]
    public void OnlyDirectReductionsOfPreviouslyReportedReceiptsNeedReviewAndBlockTheEntireMonth()
    {
        var account = Account(Sold);
        var payments = Movements();
        Assert.Equal(new long[] { 5, 8, 9 }, account.ReviewPayments(payments).Select(p => p.N));
        var rows = account.Build([Receipt(Sold)], payments).ToArray();
        Assert.Equal("p10", Assert.Single(rows, r => r.Reason == null).Key);
        Assert.Null(Select(Draft(rows, false), [], ["p10"]));
        Assert.Empty(Account(history: []).ReviewPayments(payments));
        Assert.Empty(Account(Paid.AddDays(-1)).ReviewPayments(payments));
        Assert.Empty(Account().ReviewPayments([.. payments.Take(1), payments[2], payments[3]]));
    }

    [Theory]
    [InlineData(0, 123949)]
    [InlineData(1, 113949)]
    [InlineData(2, 113949)]
    [InlineData(3, 103949)]
    [InlineData(4, 113949)]
    [InlineData(5, 103949)]
    [InlineData(6, 103949)]
    [InlineData(7, 93949)]
    public void Order19RecognizesRefundsOnceAndDeductsOnlyTheRemainingDeposit(int mask, long monthTotal)
    {
        var account = Account(Sold);
        var payments = Movements();
        var disputed = account.ReviewPayments(payments);
        var refunds = disputed.Where((_, i) => (mask & 1 << i) != 0).Select(p => p.N).ToHashSet();
        var choice = new DepositResolution(disputed.Select(p => p.N).Except(refunds).ToHashSet(),
            refunds, refunds.Count == 0 ? null : Sold);
        var rows = account.Build([Receipt(Sold)], payments, choice).ToArray();
        Assert.True(SalesQueries.CoversCorrections(disputed, rows, choice));
        Assert.All(rows, r => Assert.Null(r.Reason));
        var included = rows.Select(r => r.Key).ToArray();
        Assert.NotNull(Select(Draft(rows, true), [], included));
        Assert.Null(Select(Draft(rows, true), ["p5"], included.Except(["p5"]).ToArray()));
        Assert.Equal(monthTotal, 64000 + rows.Sum(r => r.Gross));
        Assert.Equal(79124 - AdvanceNet(35000 + 10000 * refunds.Count), rows.Sum(r => r.Net));
        Assert.Equal(rows.Sum(r => r.Gross), rows.Sum(r => r.Net + r.Vat));
        Assert.Equal(-35000, Assert.Single(rows, r => r.Key == "a4").Gross);
        Assert.Equal(-10000, Assert.Single(rows, r => r.Key == "a10").Gross);
        Assert.Equal(0, rows.Where(r => r.Key is "p6" or "p7").Sum(r => r.Gross));
        Assert.Equal(3 - refunds.Count, rows.Count(r => r.Type == "prior" && r.Gross == 0 && r.Paid == -10000));
        Assert.Equal(refunds.Count, rows.Count(r => r.Type == "refund" && r.Day == Sold));
    }

    [Fact]
    public void HistoryUsesStoredCentsAndReleasesDebtOnlyOnceEvenWithALaterHandover()
    {
        var payments = Movements();
        var decision = new DepositResolution([5, 9], [8], Sold);
        var rows = Account().Build([], payments, decision).ToArray();
        var request = new SalesReportRequest(Guid.NewGuid(), 44, MonthStart, Sold, "v1", [], rows.Select(r => r.Key).ToArray());
        var report = Create(Draft(rows, true), request, rows, new("Алгара", null, "123", null, null, "София"), "2", "id", "Име", DateTime.UnixEpoch);
        Assert.Equal(0m, report.Invoice.TotalAmount);
        Assert.Equal(2, report.Sources.Count(s => s.Kind == "PriorCorrection"));
        Assert.Equal(100m, Assert.Single(report.Sources, s => s.Kind == "RefundUndo").TotalAmount);
        var entries = report.Sources.Select(s =>
            new ReportEntry(19, null, s.PaymentN, s.Kind, MonthStart, "2", s.NetAmount, s.TotalAmount, false));
        var next = Sold.AddMonths(1);
        var account = Account(next, [Original, .. entries], First(next));
        Assert.Empty(account.ReviewPayments(payments));
        var issued = account.Build([Receipt(next)], payments).ToArray();
        Assert.All(issued, r => Assert.Null(r.Reason));
        Assert.Equal(49949, issued.Sum(r => r.Gross));
        Assert.Equal(79124 - AdvanceNet(35000) - AdvanceNet(10000), issued.Sum(r => r.Net));
        var sources = report.Sources;
        foreach (var source in sources)
        {
            source.Report = report;
            source.Payment = new() { Amount = payments.Single(p => p.N == source.PaymentN).Amount };
        }
        sources.Add(new() { Report = report, OrderN = 19, PaymentN = 4, Kind = "Deposit", TotalAmount = 650 });
        Assert.Equal(19, Assert.Single(SalesQueries.UnsettledDepositOrders(sources.AsQueryable())));
        sources.AddRange(issued.Where(d => d.Type == "deduct").Select(d => new SalesReportSource
        {
            Report = report, OrderN = 19, PaymentN = long.Parse(d.PaymentN!), Kind = "Deduction", TotalAmount = d.Gross / 100m
        }));
        Assert.Empty(SalesQueries.UnsettledDepositOrders(sources.AsQueryable()));
    }

    [Fact]
    public void FullRestorationMakesTheWholeOriginalAmountAvailableBeforeALaterError()
    {
        var payments = new[] { Movements()[0], Payment(6, -650, 4, PaymentEntryKind.Refund), Payment(7, 650, 6), Payment(8, -650) };
        var decision = new DepositResolution([8], [], null);
        var rows = Account().Build([], payments, decision).ToArray();
        Assert.All(rows, r => Assert.Null(r.Reason));
        Assert.Equal(0, rows.Sum(r => r.Gross));
        Assert.Equal(0, rows.Sum(r => r.Net));
        payments[2] = Payment(7, 649.99m, 6);
        Assert.All(Account().Build([], payments, decision), r => Assert.NotNull(r.Reason));
    }

    [Fact]
    public void PartialRestorationOnlyOffsetsTheCorrectedPartOfARefund()
    {
        var payments = new[] { Movements()[0], Payment(6, -100, 4, PaymentEntryKind.Refund), Payment(7, 40, 6) };
        var rows = Account(Sold).Build([Receipt(Sold)], payments).ToArray();
        Assert.All(rows, r => Assert.Null(r.Reason));
        Assert.Equal(-59000, Assert.Single(rows, d => d.Key == "a4").Gross);
        Assert.Equal(-6000, rows.Where(d => d.Type == "refund").Sum(d => d.Gross));
        Assert.Equal(79124 - Original.Net * 100, rows.Sum(d => d.Net));
    }

    [Fact]
    public void UnrelatedHoldsAndMissingRowsCannotBeMarkedAsResolved()
    {
        var payments = Movements();
        var account = Account(split: true);
        var decision = new DepositResolution([5, 8, 9], [], null);
        var disputed = account.ReviewPayments(payments);
        Assert.False(SalesQueries.CoversCorrections(disputed, account.Build([], payments, decision).ToArray(), decision));
        Assert.False(SalesQueries.CoversCorrections(disputed, [], decision));
    }

    [Fact]
    public void ReviewMustExplainAllChoicesAndMatchDatesAndAmountsBeforePosting()
    {
        DepositPaymentRow[] payments =
        [
            new("5", Paid, "correction", -10000, 55000, "4", null, null, null, true),
            new("7", Paid, "correction", 10000, 55000, "6", null, null, null, false),
            new("8", Paid, "correction", -10000, 45000, "4", null, null, null, true)
        ];
        var request = new DepositReviewRequest(Guid.NewGuid(), 44, 19, MonthStart, Sold, "v1", false,
            [new("5", "error"), new("8", "refund")], "Уредено", "Проверено", Sold, 100);
        Assert.Null(ReviewError(request, payments, Sold));
        DepositReviewRequest[] invalid =
        [
            request with { Choices = [new("5", "error")] },
            request with { Choices = [new("8", "error"), new("8", "refund")] },
            request with { Choices = [new("7", "error"), new("8", "refund")] },
            request with { Choices = [new("5", "invalid"), new("8", "refund")] },
            request with { Note = " " }, request with { Note = new string('a', 601) },
            request with { Settlement = null }, request with { Settlement = new string('a', 501) },
            request with { RefundDate = null }, request with { RefundDate = MonthStart.AddDays(-1) },
            request with { RefundDate = Sold.AddDays(1) }, request with { RefundAmount = 100.01m },
            request with { Reopen = true }
        ];
        Assert.All(invalid, r => Assert.NotNull(ReviewError(r, payments, Sold)));
        Assert.Null(ReviewError(request with { Reopen = true, Choices = [], Note = null, Settlement = null,
            RefundDate = null, RefundAmount = 0 }, payments, Sold));
    }
}
