using Algara.Data.Models;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Services;

public sealed class StandaloneInvoiceTests
{
    private static readonly DateOnly Day = new(2026, 12, 26);
    private static readonly SaleProduct[] Catalog =
    [
        new(7, 11, "Маса · дъб", "T-11", 200m, 0, false),
        new(7, 12, "Маса · орех", "T-12", 230m, 8, false),
        new(8, null, "Монтаж", "M-1", 78m, 0, true)
    ];

    private static StandaloneLine Table(decimal price = 190m, int quantity = 2,
        decimal discount = 10m, int variant = 11) =>
        new() { ProductN = 7, VariantN = variant, Quantity = quantity, UnitPrice = price, Discount = discount };

    private static StandaloneLine Service(string name, decimal amount) =>
        new() { Name = name, UnitPrice = amount, Quantity = 1 };

    private static StandalonePreview Draft(params StandaloneLine[] rows)
    {
        if (rows.Length == 0) rows = [Table(), new() { ProductN = 8, Quantity = 1, UnitPrice = 78m }];
        var (totals, error) = StandaloneInvoiceRules.Calculate(rows, Catalog);
        Assert.Null(error);
        Assert.NotNull(totals);
        return new StandalonePreview
        {
            CompanyN = 4, Issuer = new("Доставчик", "EIK", "111222333", "BG111222333", "Варна", "ул. Изгрев 1"),
            BillingPartnerN = 9, RecipientN = 12, Recipient = new("Клиент", "EIK", "123456789", null, "Пловдив", "ул. Пример 7"),
            RecipientSnapshot = """{"SiteName":"Обект Изток"}""", InvoiceDate = Day, EventDate = Day.AddDays(-1),
            MethodN = 2, PaymentMethod = "Банков превод", DueOn = Day.AddDays(14), LastNumber = 104, Totals = totals
        };
    }

    private static Invoice Issue(StandalonePreview draft)
    {
        Assert.Null(InvoiceIssuance.BlockReason(draft));
        var invoice = InvoiceIssuance.Create(draft, Guid.NewGuid(), "0000000105", "actor", "Ива", DateTime.UnixEpoch);
        invoice.N = 17;
        for (var i = 0; i < invoice.Items.Count; i++) invoice.Items[i].N = 101 + i;
        return invoice;
    }

    [Fact]
    public void MixedInvoiceUsesTheQuotedPriceAndVariantRegardlessOfCurrentStock()
    {
        var draft = Draft();
        Assert.Equal(0, draft.OrderN);
        Assert.Equal(2, draft.Goods);
        Assert.Equal((350m, 70m, 420m), (draft.Totals.Net, draft.Totals.Vat, draft.Totals.Total));
        Assert.Equal([342m, 78m], draft.Totals.Lines.Select(l => l.Total));
        var invoice = Issue(draft);
        Assert.Equal(InvoiceNumber.Issued, invoice.InvoiceNumberN);
        Assert.Equal(InvoiceType.Sale, invoice.InvoiceTypeN);
        Assert.Equal(9, invoice.PartnerN);
        var standalone = Assert.IsType<StandaloneInvoice>(invoice.Standalone);
        Assert.Equal(12, standalone.RecipientN);
        Assert.Equal(draft.RecipientSnapshot, standalone.RecipientSnapshot);
        Assert.Empty(standalone.Payments);
        Assert.Null(standalone.Receipt);
        Assert.Empty(invoice.Receipts);
        Assert.All(invoice.Items, row => Assert.Equal(InvoiceLineType.Sale, row.LineType));
        Assert.Null(invoice.Details);
        Assert.Equal(draft.EventDate, invoice.TaxDate);
        var issued = Assert.Single(invoice.History);
        Assert.Equal("StandaloneIssued", issued.Action);
        Assert.Contains(InvoiceIssuance.Fingerprint(draft), issued.Details);
        Assert.All(invoice.Items, i =>
        {
            Assert.Null(i.DocumentItemN);
            Assert.Null(i.ReceiptDocumentN);
            Assert.Same(standalone, i.StandaloneInvoice);
        });
        var table = invoice.Items[0];
        Assert.Equal("T-11", table.Sku);
        Assert.Equal(11, table.VariantN);
        Assert.Equal(190m, table.GrossUnitPrice);
        Assert.Equal(158.333333m, table.UnitPrice);
        Assert.Equal(8, invoice.Items[1].ProductN);
        Assert.True(invoice.Items[1].IsService);
    }

    [Fact]
    public void ManualServicesKeepOnlyTheirOwnDescriptionAndNeverSupplyStock()
    {
        var invoice = Issue(Draft(Service("  Измерване на място  ", 18.30m), Service("Доставка", 0m)));
        Assert.All(invoice.Items, i =>
        {
            Assert.True(i.IsService);
            Assert.Null(i.ProductN);
            Assert.Null(i.VariantN);
            Assert.Null(i.Sku);
        });
        var issued = StandaloneInvoiceRules.Read(invoice);
        Assert.Equal("Измерване на място", issued.Totals.Lines[0].Item.Name);
        Assert.Equal(15.25m, issued.Totals.Net);
        Assert.Equal(3.05m, issued.Totals.Vat);
        Assert.Equal(0, issued.Goods);
        Assert.Equal(18.30m, issued.Due);
        Assert.Null(issued.Handover);
    }

    [Fact]
    public void ReceiptIncludesAllGoodsOnceAndLeavesPaymentsOnTheInvoice()
    {
        var draft = Draft();
        var invoice = Issue(draft);
        invoice.Standalone!.Payments.Add(new() { N = 5, Amount = 120m, PaidOn = Day });
        var issued = StandaloneInvoiceRules.Read(invoice);
        Assert.Equal(300m, issued.Due);
        var later = Day.AddMonths(1);
        var receipt = StandaloneInvoiceRules.Handover(issued, 35, "{}", later);
        Assert.Equal(invoice.N, receipt.StandaloneInvoiceN);
        Assert.Equal(35, receipt.StoreN);
        Assert.Equal(later, receipt.DocumentDate);
        Assert.Equal(later, receipt.PostedOn);
        Assert.Equal(DocumentType.Receipt, receipt.DocumentTypeN);
        Assert.Equal(DocumentDirection.Outgoing, receipt.Direction);
        Assert.Equal(draft.RecipientN, receipt.PartnerN);
        Assert.Equal(draft.RecipientSnapshot, receipt.PartnerSnapshot);
        Assert.Equal(draft.MethodN, receipt.PayType);
        Assert.Null(receipt.OrderN);
        Assert.Equal((285m, 57m, 342m), (receipt.NetAmount, receipt.VatAmount, receipt.TotalAmount));
        var item = Assert.Single(receipt.Items);
        Assert.Equal(101, item.SourceInvoiceItemN);
        Assert.Equal(-2, item.Quantity);
        Assert.Equal(2, item.Units);
        Assert.False(item.IsService);
        Assert.Equal(190m, item.UnitPrice);
        Assert.Equal(10m, item.Discount);
        Assert.Equal(171m, item.SaleUnitPrice);
        Assert.Equal(300m, issued.Due);
        Assert.Single(issued.Payments);
        invoice.Standalone.Receipt = receipt;
        receipt.N = 37;
        receipt.Number = "325";
        invoice.Standalone.Payments.Add(new() { N = 6, Amount = 300m, PaidOn = later });
        var paid = StandaloneInvoiceRules.Read(invoice);
        Assert.Equal(0m, paid.Due);
        Assert.Equal(420m, paid.Paid);
        Assert.Equal(new WarehouseOption(37, "325"), paid.Handover);
        Assert.Equal(420m, paid.Totals.Total);
        Assert.NotNull(InvoiceIssuance.BlockReason(paid));
    }

    [Fact]
    public void HandoverUsesDebitedPriceOnlyForTheAffectedGoodsRowAndKeepsTheOriginalInvoice()
    {
        var invoice = Issue(Draft(Table(), Service("Доставка", 12), Table(200, 1, 0)));
        invoice.Standalone!.Payments.Add(new() { Amount = 554m, PaidOn = Day });
        // Two discounted tables at 171 each rise to 201. Another 30 is for a service.
        invoice.Standalone.DebitedAmount = 90m;
        var issued = StandaloneInvoiceRules.Read(invoice);
        Assert.Equal(554m, issued.Totals.Total);
        Assert.Equal(644m, issued.AdjustedTotal);
        Assert.Equal(90m, issued.Due);
        var receipt = StandaloneInvoiceRules.Handover(issued, 35, "{}", Day, new Dictionary<int, decimal> { [101] = 60m });
        Assert.Equal([101, 103], receipt.Items.Select(i => i.SourceInvoiceItemN));
        Assert.Equal([201m, 200m], receipt.Items.Select(i => i.SaleUnitPrice));
        Assert.Equal(602m, receipt.TotalAmount);
        Assert.Equal(42m, issued.AdjustedTotal - receipt.TotalAmount);
        Assert.Equal(171m, issued.Totals.Lines[0].Item.SaleUnitPrice);
        Assert.Equal(10m, issued.Totals.Lines[0].Item.Discount);
        invoice.Standalone.Receipt = receipt;
        invoice.Standalone.DebitedAmount += 10m;
        Assert.Equal(100m, StandaloneInvoiceRules.Read(invoice).Due);
        Assert.Equal(602m, receipt.TotalAmount);
        Assert.Equal(554m, invoice.TotalAmount);
    }

    [Fact]
    public void ReprintAndHandoverPreserveDistinctFrozenLinesWithTheSameSku()
    {
        var draft = Draft(Table(190, 1), Service("Доставка", 12), Table(200, 2, 0), Table(210, 1, 0, 12));
        var invoice = Issue(draft);
        invoice.Items.Reverse();
        draft.Totals.Lines[0].Item.Name = "Сменено име";
        draft.Totals.Lines[0].Item.UnitPrice = 5;
        var copy = StandaloneInvoiceRules.Read(invoice);
        Assert.Equal(draft.TaxDate, copy.TaxDate);
        Assert.Equal(draft.InvoiceDate, copy.InvoiceDate);
        Assert.Equal(draft.DueOn, copy.DueOn);
        Assert.Equal(draft.Recipient, copy.Recipient);
        Assert.Equal(draft.Issuer, copy.Issuer);
        Assert.Equal("Ива", copy.IssuedBy);
        Assert.Equal("0000000105", copy.Number);
        Assert.Equal("Маса · дъб", copy.Totals.Lines[0].Item.Name);
        Assert.Equal(4, copy.Goods);
        Assert.Equal(793m, copy.Totals.Total);
        var receipt = StandaloneInvoiceRules.Handover(copy, 35, "{}", Day);
        Assert.Equal([101, 103, 104], receipt.Items.Select(i => i.SourceInvoiceItemN));
        Assert.Equal([11, 11, 12], receipt.Items.Select(i => i.VariantN));
        Assert.Equal([171m, 400m, 210m], receipt.Items.Select(i => i.SaleLineTotal));
        Assert.Equal(781m, receipt.TotalAmount);
    }

    [Fact]
    public void UnitDiscountRoundsBeforeQuantityAndTheTaxBasisBalancesToTheCent()
    {
        var issued = StandaloneInvoiceRules.Read(Issue(Draft(
            Table(19.95m, 3), Service("Доставка", 12.01m), Service("Монтаж", 8.03m))));
        var totals = issued.Totals;
        Assert.Equal(17.96m, totals.Lines[0].Item.SaleUnitPrice);
        Assert.Equal([53.88m, 12.01m, 8.03m], totals.Lines.Select(l => l.Total));
        Assert.Equal([44.90m, 10.01m, 6.69m], totals.Lines.Select(l => l.Net));
        Assert.Equal((61.60m, 12.32m, 73.92m), (totals.Net, totals.Vat, totals.Total));
        var receipt = StandaloneInvoiceRules.Handover(issued, 35, "{}", Day);
        Assert.Equal(53.88m, receipt.TotalAmount);
        Assert.Equal(44.90m, receipt.NetAmount);
    }

    [Fact]
    public void RepeatedCentLinesUseOneDocumentBasisWithStableRemainderAllocation()
    {
        var draft = Draft(Enumerable.Range(1, 4).Select(n => Service($"Услуга {n}", .01m)).ToArray());
        var totals = StandaloneInvoiceRules.Read(Issue(draft)).Totals;
        Assert.Equal([.01m, .01m, .01m, 0m], totals.Lines.Select(l => l.Net));
        Assert.Equal((.03m, .01m, .04m), (totals.Net, totals.Vat, totals.Total));
    }

    [Fact]
    public void FingerprintBindsTheEventDateSiteTermsAndExactRowsButNotTheNextNumber()
    {
        var draft = Draft();
        var key = InvoiceIssuance.Fingerprint(draft);
        Assert.Equal(key, InvoiceIssuance.Fingerprint(draft with { LastNumber = 105 }));
        StandalonePreview[] changes =
        [
            draft with { EventDate = Day },
            draft with { DueOn = null },
            draft with { MethodN = 3 },
            draft with { RecipientN = 13 },
            draft with { RecipientSnapshot = """{"SiteName":"Обект Запад"}""" },
            Draft(Table(variant: 12), new() { ProductN = 8, Quantity = 1, UnitPrice = 78m }),
            Draft(Table(171, 2, 0), new() { ProductN = 8, Quantity = 1, UnitPrice = 78m }),
            Draft(Table(), Service("Монтаж", 78m)),
            Draft(Service("Монтаж", 78m), Table())
        ];
        Assert.All(changes, change =>
        {
            Assert.Equal(draft.Totals.Total, change.Totals.Total);
            Assert.NotEqual(key, InvoiceIssuance.Fingerprint(change));
        });
    }

    [Fact]
    public void BlockReasonRejectsMissingPartiesMethodDatesSeriesAndInconsistentTotals()
    {
        var draft = Draft();
        StandalonePreview[] invalid =
        [
            draft with { Recipient = null },
            draft with { BillingPartnerN = draft.CompanyN },
            draft with { Recipient = draft.Recipient! with { RegistrationNumber = " " } },
            draft with { MethodN = null },
            draft with { EventDate = Day.AddDays(1) },
            draft with { EventDate = default },
            draft with { DueOn = Day.AddDays(-1) },
            draft with { LastNumber = null },
            draft with { LastNumber = InvoiceNumber.MaxIssuedNumber },
            draft with { Totals = draft.Totals with { Total = 420.01m } },
            draft with { Totals = new([], 0, 0, 0) }
        ];
        Assert.All(invalid, d => Assert.NotNull(InvoiceIssuance.BlockReason(d)));
        Assert.Null(InvoiceIssuance.BlockReason(draft with { LastNumber = 0, DueOn = null }));
    }

    [Fact]
    public void ProductAndVariantMustExistTogetherAndTheCatalogControlsTheirDescriptions()
    {
        StandaloneLine[] invalid =
        [
            new() { ProductN = 7, Quantity = 1, UnitPrice = 20 },
            Table(variant: 77),
            new() { ProductN = 123, VariantN = 12, Quantity = 1, UnitPrice = 20 },
            new() { ProductN = 8, VariantN = 11, Quantity = 1, UnitPrice = 20 },
            new() { ProductN = 7, VariantN = 11, Name = "Подмяна", Quantity = 1, UnitPrice = 20 },
            new() { VariantN = 11, Name = "Без артикул", Quantity = 1, UnitPrice = 20 },
            Service(" ", 10), Service("Доставка\nи монтаж", 20), Service(new string('x', 151), 10)
        ];
        Assert.All(invalid, row => Reject([Table(), row]));
    }

    [Fact]
    public void LineBoundsAndTotalAmountAreCheckedBeforeNumbering()
    {
        Reject([]);
        Reject(Enumerable.Range(1, 101).Select(_ => Table()).ToArray());
        Reject([Service("Проба", 0m)]);
        Reject([Table(999999.99m, 9999)]);
        StandaloneLine[] invalid =
        [
            Table(quantity: 0), Table(quantity: -1), Table(quantity: 10000),
            Table(-1), Table(1_000_000m), Table(1.001m), Table(0),
            Table(discount: -.01m), Table(discount: 1.001m), Table(discount: 100.01m),
            Table(discount: 100m), Table(.01m, 1, 90m),
            new() { Name = "Монтаж", Quantity = 1, UnitPrice = null }
        ];
        Assert.All(invalid, row => Reject([Table(), row]));
        Assert.Equal(100, Draft(Enumerable.Range(1, 100).Select(_ => Table()).ToArray()).Totals.Lines.Count);
    }

    private static void Reject(StandaloneLine[] lines)
    {
        var (totals, error) = StandaloneInvoiceRules.Calculate(lines, Catalog);
        Assert.Null(totals);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }
}
