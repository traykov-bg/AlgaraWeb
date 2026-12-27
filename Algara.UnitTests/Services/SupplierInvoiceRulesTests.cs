using Algara.Data.Models;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Services;

public sealed class SupplierInvoiceRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 27);
    private static SupplierInvoicePage Draft(int type = InvoiceType.Sale) => new()
    {
        Today = Today, LastNumber = 17,
        Input = new SupplierInvoiceInput
        {
            CompanyN = 1, SupplierN = 2, TypeN = type, SubmissionId = Guid.NewGuid(), Date = Today,
            Number = " 0000000123 ", Gross = 180, Rows = [new() { N = 5, Quantity = 2 }],
            SourceN = type == InvoiceType.Sale ? null : 42, Reason = "Договорена отстъпка"
        },
        Sources = [new(5, "Стол", 52, "52", "Магазин", 4, 4, 300, 60, 20, 300, 60)]
    };

    private static Dictionary<int, DocumentItem> Items() => new()
    {
        [5] = new DocumentItem { N = 5, Quantity = 4, StockValue = 300, UnitPrice = 75, VatRate = 20, ProductN = 7, Name = "Стол" }
    };

    [Fact]
    public void PartialDeliveryKeepsTheOriginalPriceAndZeroSkipsTheRow()
    {
        var page = Draft();
        page.Sources.Add(page.Sources[0] with { N = 6 });
        page.Input.Rows.Add(new() { N = 6, Quantity = 0 });
        var goods = Items();
        Assert.Null(SupplierInvoiceRules.Fill(page, goods, new Dictionary<int, InvoiceItem>()));
        var item = Assert.Single(page.Invoice.Items);
        Assert.Equal((5, 2, 75m, 150m, 30m, 180m), (item.DocumentItemN!.Value, item.Quantity, item.UnitPrice,
            item.NetAmount, item.VatAmount, item.TotalAmount));
        Assert.Equal(4, goods[5].Quantity);
        Assert.Equal(300, goods[5].StockValue);
        Assert.Equal("0000000123", page.Invoice.Number);
        Assert.True(page.Invoice.IsSupplierNumber);
        Assert.Equal(InvoiceNumber.Received, page.Invoice.InvoiceNumberN);
        Assert.Equal(DocumentDirection.Incoming, page.Invoice.Direction);
        Assert.Empty(page.Invoice.Receipts);
        Assert.Null(page.Invoice.DueOn);
        Assert.Same(page.Invoice.Supplier, item.SupplierInvoice);
        Assert.False(page.Invoice.Supplier!.IsExpense);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(null)]
    public void RejectsInvalidQuantitiesAndEmptySelection(int? qty)
    {
        var page = Draft();
        page.Input.Rows[0].Quantity = qty;
        Assert.NotNull(SupplierInvoiceRules.Fill(page, Items(), new Dictionary<int, InvoiceItem>()));
    }

    [Fact]
    public void OriginalTotalAndRemainingQuantityAreAuthoritative()
    {
        var page = Draft();
        page.Input.Gross = 180.01m;
        Assert.NotNull(SupplierInvoiceRules.Fill(page, Items(), new Dictionary<int, InvoiceItem>()));
        page = Draft();
        page.Sources[0] = page.Sources[0] with { Remaining = 1 };
        Assert.NotNull(SupplierInvoiceRules.Fill(page, Items(), new Dictionary<int, InvoiceItem>()));
        page = Draft();
        page.Input.Rows.Add(new() { N = 5, Quantity = 1 });
        Assert.NotNull(SupplierInvoiceRules.Check(page.Input, Today));
    }

    [Theory]
    [InlineData(InvoiceType.Credit, -30)]
    [InlineData(InvoiceType.Debit, 30)]
    public void FinancialNotesPointOnlyToTheBilledLinesAndSignTheirValues(int kind, int expected)
    {
        var page = Draft(kind);
        page.Input.Rows = [new() { N = 5, Net = 15 }, new() { N = 6, Net = 10 }];
        page.Sources.Add(page.Sources[0] with { N = 6 });
        page.Input.Gross = 30;
        var source = new Dictionary<int, InvoiceItem>
        {
            [5] = new() { N = 5, Name = "Стол", ProductN = 7, VatRate = 20 },
            [6] = new() { N = 6, Name = "Маса", ProductN = 8, VatRate = 20 }
        };
        Assert.Null(SupplierInvoiceRules.Fill(page, Items(), source));
        Assert.Equal(expected, page.Invoice.TotalAmount);
        Assert.Equal(42, page.Invoice.Supplier!.SourceInvoiceN);
        Assert.Equal(new int?[] { 5, 6 }, page.Invoice.Items.Select(i => i.SourceInvoiceItemN));
        Assert.All(page.Invoice.Items, r =>
        {
            Assert.Null(r.DocumentItemN);
            Assert.Equal(1, r.Quantity);
            Assert.Equal(Math.Sign(expected), Math.Sign(r.UnitPrice));
        });
    }

    [Fact]
    public void OvercreditAndEarlierDatesAreRejected()
    {
        var page = Draft(InvoiceType.Credit);
        page.Input.Rows[0].Net = 300.01m;
        page.Input.Gross = 360.01m;
        var original = new Dictionary<int, InvoiceItem> { [5] = new() { N = 5, VatRate = 20 } };
        Assert.NotNull(SupplierInvoiceRules.Fill(page, Items(), original));
        page = Draft(InvoiceType.Credit);
        page.Input.Rows[0].Net = 150;
        page.Original = new(42, 1, "7", false, Today, "Фирма", 360, false, null);
        page.Input.Date = Today.AddDays(-1);
        Assert.NotNull(SupplierInvoiceRules.Fill(page, Items(), original));
    }

    [Fact]
    public void ExpensesUseTheirOwnDueDateAndSeriesOnlyWhenTheSupplierNumberIsMissing()
    {
        var page = Draft();
        page.Input.Expense = true;
        page.Input.Rows = [new() { Name = "Транспорт", Net = 50 }, new() { Name = "Такса", Rate = 0, Net = 8 }];
        page.Input.Number = " ";
        page.Input.Gross = 68;
        Assert.NotNull(SupplierInvoiceRules.Check(page.Input, Today));
        page.Input.DueOn = Today.AddDays(10);
        Assert.Null(SupplierInvoiceRules.Fill(page, Items(), new Dictionary<int, InvoiceItem>()));
        Assert.True(page.Invoice.Supplier!.IsExpense);
        Assert.False(page.Invoice.IsSupplierNumber);
        Assert.Equal("18", page.Invoice.Number);
        Assert.Equal(17, page.LastNumber);
        Assert.Equal(68, page.Invoice.TotalAmount);
        Assert.Equal(10, page.Invoice.VatAmount);
        Assert.All(page.Invoice.Items, row => Assert.True(row.IsService && row.DocumentItemN == null));
    }

    [Fact]
    public void PreviewDetectsChangesToPaymentAllocationAndAvailableQuantity()
    {
        var page = Draft();
        Assert.Null(SupplierInvoiceRules.Fill(page, Items(), new Dictionary<int, InvoiceItem>()));
        page.Balances.Add(new(52, "Доставка", 360, 0, 100, 0, 2));
        var key = SupplierInvoiceRules.Fingerprint(page);
        Assert.Equal(260, page.Balances[0].Due);
        page.Balances[0] = page.Balances[0] with { Paid = 101 };
        Assert.NotEqual(key, SupplierInvoiceRules.Fingerprint(page));
        page.Balances[0] = page.Balances[0] with { Paid = 100 };
        Assert.Equal(key, SupplierInvoiceRules.Fingerprint(page));
        page.Sources[0] = page.Sources[0] with { Remaining = 3 };
        Assert.NotEqual(key, SupplierInvoiceRules.Fingerprint(page));
    }

    [Fact]
    public void SharesOfAnInclusivePriceReconcileToTheOriginalCents()
    {
        var row = Draft().Sources[0] with { Remaining = 2, Net = 0.05m, Vat = 0.01m };
        var first = SupplierInvoiceRules.Portion(row, 1);
        var second = SupplierInvoiceRules.Portion(row with { Remaining = 1, Net = row.Net - first.Net, Vat = row.Vat - first.Vat }, 1);
        Assert.Equal(.03m, first.Net + first.Vat);
        Assert.Equal(.03m, second.Net + second.Vat);
        Assert.Equal(.01m, first.Vat + second.Vat);
    }

    [Fact]
    public void CreditsConsumeExactlyTheRemainingVatEvenAtTheRoundingBoundary()
    {
        var row = Draft().Sources[0] with { Net = .07m, Vat = .01m };
        foreach (var net in new[] { .03m, .03m, .01m })
        {
            var change = SupplierInvoiceRules.Adjustment(row, InvoiceType.Credit, net);
            Assert.True(change.Vat <= 0);
            row = row with { Net = row.Net + change.Net, Vat = row.Vat + change.Vat };
        }
        Assert.Equal((0m, 0m), (row.Net, row.Vat));
    }

    [Fact]
    public void MixedDiscountsAndGrossInputConservePostedNetAndGrossForEveryDelivery()
    {
        var random = new Random(74);
        for (var j = 0; j < 500; j++)
        {
            var doc = new Document();
            for (var n = 1; n <= 8; n++)
                doc.Items.Add(new DocumentItem
                {
                    N = n, VatRate = 20, Quantity = random.Next(1, 10), UnitPrice = random.Next(1, 1000) / 100m,
                    UnitPriceIncludesVat = n % 2 == 0, Discount = random.Next(0, 10000) / 100m
                });
            var amounts = WarehouseValuation.Calculate(doc.Items);
            doc.NetAmount = amounts.Net;
            doc.TotalAmount = amounts.Total;
            for (var i = 0; i < doc.Items.Count; i++) doc.Items[i].StockValue = amounts.NetByLine[i];
            var gross = SupplierInvoiceRules.GrossByItem(doc);
            Assert.NotNull(gross);
            Assert.Equal(amounts.Total, gross.Values.Sum());
            Assert.All(doc.Items, line => Assert.True(gross[line.N] >= line.StockValue));
        }
    }
}
