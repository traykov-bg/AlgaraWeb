using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Services;

public sealed class ExternalAdvanceSourceTests
{
    private const int Company = 4;
    private const long PaymentId = 5_000_000_175L;
    private static readonly DateOnly Today = new(2026, 12, 24);
    private static readonly DateTime Handover = new(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc);

    private static OrderPayment Payment(long id = PaymentId, OrderStatus status = OrderStatus.Confirmed, int orderN = 584) =>
        new()
        {
            N = id, OrderN = orderN, Order = new Order { N = orderN, Status = status },
            Kind = PaymentEntryKind.Receipt, Amount = 360m, PaidOn = Today.AddDays(-10),
            RecordedAtUtc = Handover.AddDays(-6), SubmissionId = Guid.NewGuid()
        };

    private static Document Receipt(int n = 325, int company = Company) => new()
    {
        N = n, OrderN = 584, SubmissionId = Guid.NewGuid(), DocumentTypeN = DocumentType.Receipt,
        Direction = DocumentDirection.Outgoing, Store = new Store { Partner = new Partner { CompanyPartnerN = company } },
        DocumentDate = DateOnly.FromDateTime(Handover), CreatedAtUtc = Handover
    };

    private static IQueryable<OrderPayment> Candidates(OrderPayment[] payments, Document[]? receipts = null,
        InvoiceDetail[]? advances = null, InvoiceReceipt[]? invoiced = null) =>
        SalesQueries.PaymentsForExternalAdvance(payments.AsQueryable(), (receipts ?? []).AsQueryable(),
            (advances ?? []).AsQueryable(), (invoiced ?? []).AsQueryable(), Company, Today);

    [Fact]
    public void CancelledAdvanceAndSaleLinksDoNotBlockTheOriginalPayment()
    {
        var payment = Payment();
        var advance = new InvoiceDetail { PaymentN = payment.N, OrderN = payment.OrderN, IsCancelled = true };
        Assert.Same(payment, Assert.Single(Candidates([payment], advances: [advance])));
        var receipt = Receipt();
        payment.Order.Status = OrderStatus.Delivered;
        var link = new InvoiceReceipt { DocumentN = receipt.N, OrderN = payment.OrderN, IsCancelled = true };
        Assert.Same(payment, Assert.Single(Candidates([payment], [receipt], [advance], [link])));
        link.IsCancelled = false;
        Assert.Empty(Candidates([payment], [receipt], [advance], [link]));
    }

    [Fact]
    public void OnlyActualReceiptsOnOpenOrdersQualifyWithoutASale()
    {
        var pending = Payment(1, OrderStatus.Pending);
        var confirmed = Payment(2);
        var future = Payment(3);
        future.PaidOn = Today.AddDays(1);
        var transfer = Payment(4);
        transfer.Kind = PaymentEntryKind.Allocation;
        var correction = Payment(5);
        correction.Kind = PaymentEntryKind.Correction;
        var direct = Payment(6);
        direct.Order.CreationChannel = "DirectSale";
        var invalid = Payment(7);
        invalid.Amount = 0m;
        var rows = Candidates([pending, confirmed, future, transfer, correction, direct, invalid,
            Payment(8, OrderStatus.Cancelled), Payment(9, OrderStatus.Shipped), Payment(10, OrderStatus.Delivered)]);
        Assert.Equal(new long[] { 1, 2 }, rows.Select(p => p.N));
        Assert.Empty(Candidates([pending, confirmed], [Receipt()]));
        var delivery = Receipt();
        delivery.Direction = DocumentDirection.Incoming;
        Assert.Same(confirmed, Assert.Single(Candidates([confirmed], [delivery])));
    }

    [Theory]
    [InlineData(OrderStatus.Confirmed)]
    [InlineData(OrderStatus.Delivered)]
    public void ReopenedDirectSaleHasAnAdvanceBeforeAndAfterNewHandover(OrderStatus status)
    {
        var payment = Payment(status: status);
        payment.Order.CreationChannel = "DirectSale";
        var old = Receipt();
        old.SubmissionId = payment.SubmissionId;
        old.IsCancelled = true;
        old.History.Add(new() { Action = "HandoverCancelled" });
        var next = Receipt(326);
        Document[] documents = status == OrderStatus.Confirmed ? [old] : [old, next];
        Assert.Same(payment, Assert.Single(Candidates([payment], documents)));
        Assert.Equal("DirectSale", payment.Order.CreationChannel);

        old.History.Single().Action = "ReceiptCancelled";
        Assert.Empty(Candidates([payment], documents));
        old.History.Single().Action = "HandoverCancelled";
        old.Store.Partner.CompanyPartnerN = 99;
        Assert.Empty(Candidates([payment], documents));
        old.Store.Partner.CompanyPartnerN = Company;
        old.Direction = DocumentDirection.Incoming;
        Assert.Empty(Candidates([payment], documents));
        old.Direction = DocumentDirection.Outgoing;
        old.OrderN = payment.OrderN + 1;
        Assert.Empty(Candidates([payment], documents));
    }

    [Theory]
    [InlineData(OrderStatus.Shipped)]
    [InlineData(OrderStatus.Delivered)]
    public void HandoverRequiresBothThePaymentDateAndTheRecordingTimeAndExcludesTheSaleItself(OrderStatus status)
    {
        var receipt = Receipt();
        var earlier = Payment(1, status);
        var sameTime = Payment(2, status);
        sameTime.PaidOn = receipt.DocumentDate;
        sameTime.RecordedAtUtc = Handover;
        var late = Payment(3, status);
        late.RecordedAtUtc = Handover.AddSeconds(1);
        var laterDate = Payment(4, status);
        laterDate.PaidOn = receipt.DocumentDate.AddDays(1);
        var atSale = Payment(5, status);
        atSale.SubmissionId = receipt.SubmissionId;
        var rows = Candidates([earlier, sameTime, late, laterDate, atSale], [receipt]);
        Assert.Equal(new long[] { 1, 2 }, rows.Select(p => p.N));
    }

    [Fact]
    public void ForeignDuplicateAndAlreadyInvoicedSalesDoNotOfferRegistration()
    {
        var payment = Payment(status: OrderStatus.Delivered);
        var receipt = Receipt();
        Assert.Empty(Candidates([payment], [Receipt(company: 99)]));
        Assert.Empty(Candidates([payment], [receipt, Receipt(326)]));
        Assert.Empty(Candidates([payment], [receipt], invoiced: [new() { DocumentN = receipt.N, OrderN = payment.OrderN }]));
        var credit = Receipt(327);
        credit.DocumentTypeN = DocumentType.Credit;
        Assert.Same(payment, Assert.Single(Candidates([payment], [receipt, credit])));
    }

    [Fact]
    public void ASecondPaymentCanOnlyBeLinkedForTheSameIssuerAndNeverReusesTheFirst()
    {
        var linked = Payment();
        var second = Payment(PaymentId + 1);
        var prior = new InvoiceDetail
        {
            OrderN = linked.OrderN, PaymentN = linked.N, InvoiceTypeN = InvoiceType.Advance,
            Invoice = new Invoice { CompanyN = Company, InvoiceTypeN = InvoiceType.Advance }
        };
        Assert.Same(second, Assert.Single(Candidates([linked, second], advances: [prior])));
        prior.Invoice.CompanyN = 99;
        Assert.Empty(Candidates([linked, second], advances: [prior]));
    }

    [Fact]
    public void SearchByLargePaymentNumberOrderNameOrPhoneNeverRestoresAnExcludedPayment()
    {
        var valid = Payment();
        valid.Order.ContactName = "Иван Петров";
        valid.Order.ContactPhone = "0899123456";
        var rows = Candidates([valid, Payment(2, orderN: 580), Payment(777, OrderStatus.Cancelled)]);
        foreach (var value in new[] { "5000000175", "584", "Петров", "99123" })
            Assert.Same(valid, Assert.Single(SalesQueries.FilterAdvancePayments(rows, value)));
        Assert.Empty(SalesQueries.FilterAdvancePayments(rows, "777"));
    }

    [Fact]
    public void LedgerAllowsOnlyRegistrationAfterHandoverAndRequiresReviewForChangesOrExcess()
    {
        var before = AdvancePaymentLink.ForCandidate(true, true, false, 360m, 360m);
        Assert.True(before.CanIssue && before.CanRegisterExternal);
        var after = AdvancePaymentLink.ForCandidate(false, true, false, 360m, 360m);
        Assert.False(after.CanIssue);
        Assert.True(after.CanRegisterExternal);
        var changed = AdvancePaymentLink.ForCandidate(true, true, true, 360m, 360m);
        var excess = AdvancePaymentLink.ForCandidate(true, true, false, 360m, 359.99m);
        Assert.All(new[] { changed, excess }, link =>
        {
            Assert.True(link.NeedsReview);
            Assert.False(link.CanIssue);
            Assert.False(link.CanRegisterExternal);
        });
    }

    [Fact]
    public void SqlServerCanTranslateThePickerAndCorrelatedLedgerLookupWithoutAConnection()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var candidates = SalesQueries.PaymentsForExternalAdvance(db.OrderPayments, db.Documents,
            db.InvoiceAdvances, db.InvoiceReceipts, Company, Today);
        var page = SalesQueries.FilterAdvancePayments(candidates, "Петров").OrderByDescending(p => p.PaidOn)
            .ThenByDescending(p => p.N).Skip(10).Take(10).Select(p => p.Order.ContactName);
        Assert.NotEmpty(page.ToQueryString());
        var ledger = db.OrderPayments.Where(p => p.N == PaymentId).Select(p => new
        {
            CanRegister = candidates.Any(c => c.N == p.N),
            External = db.InvoiceAdvances.Any(a => a.PaymentN == p.N && a.AdvanceFile != null)
        });
        var sql = ledger.ToQueryString();
        Assert.Contains("[InvoiceDetails]", sql);
        Assert.Contains("[ExternalAdvanceFiles]", sql);
        Assert.Contains("[DocumentHistory]", sql);
        Assert.Contains("HandoverCancelled", sql);
    }

    [Fact]
    public void TheOriginalFileBelongsOnlyToItsAdvanceEvenOnTheSameOrder()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var external = new InvoiceDetail { InvoiceN = 101, InvoiceTypeN = InvoiceType.Advance, PaymentN = PaymentId, OrderN = 584 };
        var local = new InvoiceDetail { InvoiceN = 102, InvoiceTypeN = InvoiceType.Advance, PaymentN = PaymentId + 1, OrderN = 584 };
        var file = new ExternalAdvanceFile { InvoiceN = 101 };
        db.AttachRange(external, local, file);
        Assert.Same(file, external.AdvanceFile);
        Assert.Same(external, file.Details);
        Assert.Null(local.AdvanceFile);
    }
}
