using Algara.Data.Models;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Services;

public sealed class SupplierReturnRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 27);

    private static SupplierReturnPage Return(int unbilled = 2, int billed = 1, int limit = 4)
    {
        var page = new SupplierReturnPage
        {
            Today = Today, Paid = 360, Due = 0, Unbilled = 2,
            Delivery = new Document
            {
                N = 52, Number = "52", TotalAmount = 360,
                Items = [new DocumentItem { N = 6, ProductN = 415, VariantN = 8, Quantity = 4,
                    Name = "Стол", Unit = "бр.", UnitPrice = 75, StockValue = 300, VatRate = 20 }]
            },
            Receipt = new Document { Number = "53", SourceDocumentN = 52,
                Direction = DocumentDirection.Incoming, DocumentTypeN = DocumentType.Credit },
            Input = new SupplierReturnInput
            {
                CompanyN = 1, DeliveryN = 52, Reason = "  Счупена опора  ", SubmissionId = Guid.NewGuid(),
                Rows = [new() { DeliveryItemN = 6, Quantity = unbilled },
                    new() { DeliveryItemN = 6, InvoiceItemN = 93, Quantity = billed }]
            }
        };
        var source = new SupplierInvoiceSource(6, "Стол", 52, "52", "Магазин", 4, 2, 150, 30, 20, 300, 60);
        page.Options.Add(new(6, null, null, source, 19, 6, 2, limit, 420, [1]));
        page.Options.Add(new(6, 93, "0000000124", source with { N = 93, Quantity = 2,
            PreviousNet = 150, PreviousVat = 30 }, 19, 6, 2, limit, 420, [1]));
        return page;
    }

    [Fact]
    public void MixedReturnUsesCommercialAmountsForDebtAndCurrentAverageForStock()
    {
        var page = Return();
        Assert.Null(SupplierReturnRules.Fill(page));
        var receipt = page.Receipt;
        Assert.Equal("Счупена опора", receipt.Note);
        Assert.Equal((225m, 45m, 270m), (receipt.NetAmount, receipt.VatAmount, receipt.TotalAmount));
        Assert.Equal((360m, -270m, 90m), (receipt.PaidAtIssue, receipt.DueAtIssue, page.ForNote));
        Assert.Equal(new[] { -2, -1 }, receipt.Items.Select(i => i.Quantity));
        Assert.Equal(new decimal?[] { -140, -70 }, receipt.Items.Select(i => i.StockValue));
        Assert.Equal(new int?[] { null, 93 }, receipt.Items.Select(i => i.SupplierReturn!.InvoiceItemN));
        Assert.All(receipt.Items, item =>
        {
            Assert.Equal(6, item.SourceDocumentItemN);
            Assert.Null(item.SourceInvoiceItemN);
            Assert.Equal(415, item.ProductN);
            Assert.Equal(8, item.VariantN);
            Assert.Equal(70m, item.CostPrice);
            Assert.Equal(90m, item.UnitPrice);
            Assert.True(item.UnitPriceIncludesVat);
        });
        var original = Assert.Single(page.Delivery.Items);
        Assert.Equal(4, original.Quantity);
        Assert.Equal(300m, original.StockValue);
    }

    [Fact]
    public void UnbilledReturnLeavesAPayableAndDoesNotNeedACreditNote()
    {
        var page = Return(billed: 0);
        page.Paid = 100;
        page.Due = 260;
        Assert.Null(SupplierReturnRules.Fill(page));
        Assert.Null(Assert.Single(page.Receipt.Items).SupplierReturn!.InvoiceItemN);
        Assert.Equal((180m, 80m, 0m), (page.Receipt.TotalAmount, page.Receipt.DueAtIssue, page.ForNote));
    }

    [Fact]
    public void PriceCorrectionChangesOnlyTheAmountCreditedForBilledUnits()
    {
        var page = Return();
        var billed = page.Options[1];
        page.Options[1] = billed with { Source = billed.Source with { Net = 135, Vat = 27 } };
        page.Due = -18;
        Assert.Null(SupplierReturnRules.Fill(page));
        Assert.Equal(81m, page.ForNote);
        Assert.Equal(261m, page.Receipt.TotalAmount);
        Assert.Equal(-279m, page.Receipt.DueAtIssue);
        Assert.Equal(-210m, page.Receipt.Items.Sum(i => i.StockValue));
    }

    [Fact]
    public void LastWithdrawalAbsorbsTheStockFractionAndReprintKeepsTheCommercialCent()
    {
        var page = Return(1, 2, 3);
        for (var i = 0; i < 2; i++)
            page.Options[i] = page.Options[i] with { Available = 3, Reserved = 0, StockValue = 10 };
        page.Options[0] = page.Options[0] with
        {
            Source = page.Options[0].Source with { Remaining = 1, Net = 8.34m, Vat = 1.66m, Returned = 1 }
        };
        Assert.Null(SupplierReturnRules.Fill(page));
        Assert.Equal(new decimal?[] { -3.333333m, -6.666667m }, page.Receipt.Items.Select(i => i.StockValue));
        var amounts = WarehouseValuation.Calculate(page.Receipt.Items);
        Assert.Equal(new[] { 8.34m, 150m }, amounts.NetByLine);
        Assert.Equal((158.34m, 31.66m, 190m), (amounts.Net, amounts.Vat, amounts.Total));
    }

    [Theory]
    [InlineData(2, 1, 2)]
    [InlineData(1, 1, 1)]
    [InlineData(1, 0, 0)]
    [InlineData(3, 0, 4)]
    [InlineData(0, 3, 4)]
    [InlineData(-1, 1, 4)]
    [InlineData(0, 0, 4)]
    public void EachSourceAndTheSharedStockLimitMustBothAllowTheSelection(int unbilled, int billed, int limit)
    {
        var page = Return(unbilled, billed, limit);
        Assert.NotNull(SupplierReturnRules.Fill(page));
        Assert.Empty(page.Receipt.Items);
        Assert.Equal(0m, page.Receipt.TotalAmount);
    }

    [Theory]
    [InlineData("invoice")]
    [InlineData("delivery")]
    [InlineData("item")]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("reason")]
    [InlineData("submission")]
    public void ReturnRejectsChangedSourcesOrMissingConfirmationData(string change)
    {
        var page = Return();
        var input = page.Input;
        switch (change)
        {
            case "invoice": input.Rows[1].InvoiceItemN = 94; break;
            case "delivery": input.DeliveryN++; break;
            case "item": input.Rows[1].DeliveryItemN++; break;
            case "missing": input.Rows.RemoveAt(0); break;
            case "duplicate": input.Rows[1] = input.Rows[0]; break;
            case "reason": input.Reason = " "; break;
            case "submission": input.SubmissionId = Guid.Empty; break;
        }
        Assert.NotNull(SupplierReturnRules.Fill(page));
        Assert.Empty(page.Receipt.Items);
    }

    [Fact]
    public void ConfirmationIncludesBalancesStockVersionAndCommercialAmounts()
    {
        var page = Return();
        Assert.Null(SupplierReturnRules.Fill(page));
        var before = SupplierReturnRules.Fingerprint(page);
        page.Due -= 1m;
        Assert.NotEqual(before, SupplierReturnRules.Fingerprint(page));
        page.Due += 1m;
        page.Options[1].Version[0]++;
        Assert.NotEqual(before, SupplierReturnRules.Fingerprint(page));
        page.Options[1].Version[0]--;
        Assert.Equal(before, SupplierReturnRules.Fingerprint(page));
        page.Receipt.Items[1].SupplierReturn!.VatAmount += 0.01m;
        Assert.NotEqual(before, SupplierReturnRules.Fingerprint(page));
    }

    private static SupplierInvoicePage Credit() => new()
    {
        Today = Today, ReturnNumber = "53", Original = new(42, InvoiceType.Sale, "0000000124", true,
            Today.AddDays(-1), "Орех Мебел", 190, false, null),
        Input = new SupplierInvoiceInput
        {
            SubmissionId = Guid.NewGuid(), CompanyN = 1, SupplierN = 2, TypeN = InvoiceType.Credit,
            SourceN = 42, ReturnN = 53, Date = Today, Gross = 100m, Reason = "Върната стока",
            Rows = [new() { N = 93, Net = 75m }, new() { N = 94, Net = 8.34m }]
        },
        Sources =
        [
            new(93, "Стол", 52, "52", "Магазин", 2, 1, 75, 15, 20, 150, 30) { Returned = 1 },
            new(94, "Подложка", 52, "52", "Магазин", 1, 1, 8.34m, 1.66m, 20, 8.34m, 1.66m) { Returned = 1 }
        ]
    };

    private static string? FillCredit(SupplierInvoicePage page) => SupplierInvoiceRules.Fill(page,
        new Dictionary<int, DocumentItem>(), new Dictionary<int, InvoiceItem>
        {
            [93] = new() { N = 93, InvoiceN = 42, Name = "Стол", ProductN = 415, VatRate = 20 },
            [94] = new() { N = 94, InvoiceN = 42, Name = "Подложка", ProductN = 416, VatRate = 20 }
        });

    [Fact]
    public void LinkedCreditConfirmsOnlyTheBilledRowsAtTheirExactAmounts()
    {
        var page = Credit();
        Assert.Null(FillCredit(page));
        var note = page.Invoice;
        Assert.Equal(42, note.Supplier!.SourceInvoiceN);
        Assert.Equal(53, note.Supplier.ReturnDocumentN);
        Assert.Equal((-83.34m, -16.66m, -100m), (note.NetAmount, note.VatAmount, note.TotalAmount));
        Assert.Equal(new int?[] { 93, 94 }, note.Items.Select(i => i.SourceInvoiceItemN));
        Assert.All(note.Items, i =>
        {
            Assert.Null(i.DocumentItemN);
            Assert.Equal(InvoiceLineType.Credit, i.LineType);
            Assert.Equal(1, i.Quantity);
        });
    }

    [Theory]
    [InlineData("amount")]
    [InlineData("gross")]
    [InlineData("missing")]
    [InlineData("foreign")]
    [InlineData("duplicate")]
    [InlineData("debit")]
    [InlineData("expense")]
    [InlineData("receipt")]
    public void LinkedCreditRejectsPartialOrForgedSources(string change)
    {
        var page = Credit();
        switch (change)
        {
            case "amount": page.Input.Rows[0].Net -= .01m; break;
            case "gross": page.Input.Gross = 99.99m; break;
            case "missing": page.Input.Rows.RemoveAt(1); page.Input.Gross = 90m; break;
            case "foreign": page.Input.Rows[1].N = 95; break;
            case "duplicate": page.Input.Rows[1].N = 93; break;
            case "debit": page.Input.TypeN = InvoiceType.Debit; break;
            case "expense": page.Original = page.Original! with { Expense = true }; break;
            case "receipt": page.ReturnNumber = null; break;
        }
        Assert.NotNull(FillCredit(page));
    }

    [Theory]
    [InlineData(InvoiceType.Credit)]
    [InlineData(InvoiceType.Debit)]
    public void PriceNotesCannotAdjustAFullyReturnedLine(int type)
    {
        var page = Credit();
        page.Input.ReturnN = null;
        page.ReturnNumber = null;
        page.Input.TypeN = type;
        page.Input.Gross = type == InvoiceType.Credit ? 10m : 10.01m;
        page.Input.Rows.RemoveAt(0);
        Assert.Null(FillCredit(page));
        page.Invoice = new();
        page.Sources[1] = page.Sources[1] with { Remaining = 0, Net = 0, Vat = 0 };
        Assert.NotNull(FillCredit(page));
    }
}
