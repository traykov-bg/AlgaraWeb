using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using static Algara.Data.Models.PaymentEntryKind;

namespace Algara.UnitTests.Services;

public sealed class PaymentRegisterSettlementTests
{
    private static Document Paper(int n, string number, int? source = null) => new()
    {
        N = n, Number = number, OrderN = 1026, Direction = DocumentDirection.Outgoing,
        DocumentTypeN = source == null ? DocumentType.Receipt : DocumentType.Credit, SourceDocumentN = source,
        StoreN = 8, Store = new Store { Partner = new Partner { CompanyPartnerN = 3, SiteName = "Shop" } },
        CreatedAtUtc = new DateTime(2026, 12, source == null ? 21 : 24)
    };

    private static OrderPayment Entry(long n, decimal amount, PaymentEntryKind kind, long? original = null, int? paper = null) => new()
    {
        N = n, OrderN = 1026, Order = new Order { N = 1026 }, Amount = amount, Kind = kind,
        ReversesN = original, SettlementDocumentN = paper, RecordedAtUtc = new DateTime(2026, 12, 27)
    };

    private static IQueryable<PaymentRegisterRow> Rows(OrderPayment[] payments, bool sales = true, int company = 3)
    {
        Document[] documents = [Paper(2, "1"), Paper(7, "5", 2), Paper(10, "7", 2)];
        return PaymentRegisterQuery.CustomerRows(payments.AsQueryable(), documents.AsQueryable(),
            Array.Empty<OrderPaymentDocument>().AsQueryable(), company, sales);
    }

    [Fact]
    public void SaleAndRefundFilterByTheirOwnDocumentWithoutMultiplyingPayments()
    {
        var rows = Rows([Entry(12, 768.98m, Receipt), Entry(20, -320.01m, Correction, 12),
            Entry(21, 320.01m, Correction, 20), Entry(22, -320m, Refund, 12, 7)]);
        Assert.Equal(4, rows.Count());
        var total = new PaymentRegisterTotals(PaymentRegisterQuery.Subtotals(rows).ToList());
        Assert.Equal(448.98m, total.Customer);
        Assert.Equal(768.98m, PaymentRegisterQuery.Filter(rows, new() { DocumentN = 2 }).Sum(p => p.Amount));
        var refund = Assert.Single(PaymentRegisterQuery.Filter(rows, new() { DocumentN = 7 }));
        Assert.Equal(22L, refund.N);
        Assert.True(refund.CreditReceipt);
        Assert.Equal("5", refund.Number);
        Assert.Empty(PaymentRegisterQuery.Filter(rows, new() { DocumentN = 10 }));
    }

    [Fact]
    public void AmbiguousRefundAndItsCorrectionsStayVisibleOnlyAgainstOrder()
    {
        var rows = Rows([Entry(22, -320m, Refund, 12), Entry(23, 100m, Correction, 22), Entry(24, -100m, Correction, 23)]);
        Assert.All(rows, row =>
        {
            Assert.True(row.UnlinkedRefund);
            Assert.Null(row.DocumentN);
            Assert.Null(row.Number);
        });
        Assert.Equal(-320m, rows.Sum(p => p.Amount));
    }

    [Fact]
    public void EarlierRefundAndReplacedReceiptRetainCurrentSaleWhileCreditCorrectionFollowsRefund()
    {
        var before = Entry(8, -50m, Refund, 6);
        before.RecordedAtUtc = new DateTime(2026, 12, 20);
        var rows = Rows([Entry(6, 650, Receipt, paper: 1), before, Entry(22, -60m, Refund, 6, 7),
            Entry(23, 50m, Correction, 22, 7)]).ToArray();
        Assert.Equal(new int?[] { 2, 2, 7, 7 }, rows.Select(r => r.DocumentN));
        Assert.All(rows.Skip(2), row => Assert.True(row.CreditReceipt));
    }

    [Fact]
    public void DocumentScopeHidesBothCreditAndReviewDetailsWithoutAffectingAuthorizedAmounts()
    {
        OrderPayment[] payments = [Entry(12, 768.98m, Receipt), Entry(22, -250m, Refund, 12, 7), Entry(23, -70m, Refund, 12)];
        Assert.Empty(Rows(payments, company: 4));
        var rows = Rows(payments, sales: false);
        Assert.Equal(448.98m, rows.Sum(r => r.Amount));
        Assert.All(rows, row =>
        {
            Assert.Null(row.DocumentN);
            Assert.Null(row.Number);
            Assert.Null(row.Store);
            Assert.False(row.CreditReceipt);
            Assert.False(row.UnlinkedRefund);
        });
    }
}
