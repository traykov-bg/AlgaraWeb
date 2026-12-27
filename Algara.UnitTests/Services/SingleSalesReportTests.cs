using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;
using static Algara.Web.Services.Warehouse.SalesReportRules;

namespace Algara.UnitTests.Services;

public sealed class SingleSalesReportTests
{
    private static readonly DateOnly Day = new(2026, 12, 22);
    private static readonly Partner Company = new() { N = 44, SiteName = "Алгара" };

    private static Document Handover() => new()
    {
        DocumentTypeN = DocumentType.Receipt, Direction = DocumentDirection.Outgoing,
        N = 701, Number = "329", OrderN = 590, PartnerN = 31, StoreN = 11, DocumentDate = Day,
        PartnerSnapshot = """{"Site":{"SiteName":"Клиент на дребно"}}""",
        IssuerSnapshot = """{"Site":{"SiteName":"Магазин"}}""",
        NetAmount = 1000, VatAmount = 200, TotalAmount = 1200, PaidAtIssue = 360,
        Items =
        [
            new() { N = 459, ProductN = 8, Quantity = -1, UnitPrice = 600, UnitPriceIncludesVat = true, VatRate = 20 },
            new() { N = 460, ProductN = 8, Quantity = -1, UnitPrice = 600, UnitPriceIncludesVat = true, VatRate = 20 }
        ]
    };

    private static SalesReportData Draft(Document document, bool priorDeposit)
    {
        var sale = new SalesReportDocument
        {
            Key = "d0", Type = "sale", Order = priorDeposit ? 590 : 0, StoreN = 11, Store = "Магазин",
            PartnerN = 31, Buyer = "Клиент на дребно", Kind = "retail", Day = Day, No = "",
            Net = 100000, Gross = 120000, Vat = 20000, Paid = 36000,
            Lines = Lines(document).Select(i => i with { ItemN = 0 }).ToArray()
        };
        var deduction = new SalesReportDocument
        {
            Key = "a185", Type = "deduct", No = "185", Order = 590, PaymentN = "185", StoreN = 11, Store = sale.Store,
            PartnerN = 31, Buyer = sale.Buyer, Kind = sale.Kind, Day = Day,
            OriginalDay = new(2026, 11, 3), FromNumber = "8", Gross = -36000, Net = -30000, Vat = -6000,
            OriginN = 0, Origin = "", Requires = ["d0"]
        };
        var draft = new SalesReportData(44, "Алгара", "123", null, "София", Month(Day), Day,
            priorDeposit ? [sale, deduction] : [sale]);
        return draft with { Version = Fingerprint(draft) };
    }

    private static SalesReport Issue(SalesReportData draft, Document document) =>
        CreateSingle(draft, document, Company, Guid.NewGuid(), "9", "user", "Служител",
            new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc));

    [Theory]
    [InlineData(true, 840)]
    [InlineData(false, 1200)]
    public void OneSaleBindsGeneratedKeysAndOnlyDeductsReportedDeposits(bool prior, int expected)
    {
        var receipt = Handover();
        var draft = Draft(receipt, prior);
        var report = Issue(draft, receipt);
        var frozen = Read(report.Snapshot);
        Assert.True(report.IsSingle);
        Assert.Equal(First(Day), report.Period);
        Assert.Equal(Day, report.Invoice.InvoiceDate);
        Assert.Equal(Day, report.Invoice.TaxDate);
        Assert.Equal(InvoiceNumber.SalesReport, report.Invoice.InvoiceNumberN);
        Assert.Equal(InvoiceType.SalesReport, report.Invoice.InvoiceTypeN);
        Assert.Equal(31, report.Invoice.PartnerN);
        Assert.Equal(expected, report.Invoice.TotalAmount);
        Assert.Equal(expected, report.Invoice.NetAmount + report.Invoice.VatAmount);
        Assert.Empty(report.Invoice.Receipts);
        Assert.Equal("9", frozen.Number);
        Assert.Equal("Служител", frozen.Author);
        Assert.Equal("d0", draft.Documents[0].Key);
        Assert.Equal("d701", frozen.Included[0]);
        Assert.Equal("329", frozen.Documents[0].No);
        Assert.Equal(590, frozen.Documents[0].Order);
        Assert.Equal([459, 460], frozen.Documents[0].Lines.Select(l => l.ItemN));
        Assert.All(frozen.Documents[0].Lines, line => Assert.Equal(1, line.Qty));
        Assert.Equal(701, report.Sources.Single(s => s.Kind == "Sale").DocumentN);
        if (!prior)
        {
            Assert.Single(report.Sources);
            return;
        }
        var deduction = frozen.Documents[1];
        Assert.Equal(701, deduction.OriginN);
        Assert.Equal("329", deduction.Origin);
        Assert.Equal("8", deduction.FromNumber);
        Assert.Equal(["d701"], deduction.Requires);
        var linked = report.Sources.Single(s => s.Kind == "Deduction");
        Assert.Equal(185L, linked.PaymentN);
        Assert.Null(linked.DocumentN);
        Assert.Equal((-300m, -60m, -360m), (linked.NetAmount, linked.VatAmount, linked.TotalAmount));
    }

    [Fact]
    public void AChangedRecipientOrWrongReceiptCannotBeBoundToTheReport()
    {
        var receipt = Handover();
        var draft = Draft(receipt, true);
        receipt.PartnerN = 99;
        Assert.Throws<InvalidOperationException>(() => Issue(draft, receipt));
        receipt.PartnerN = 31;
        receipt.OrderN = 591;
        Assert.Throws<InvalidOperationException>(() => Issue(draft, receipt));
        receipt.OrderN = 590;
        receipt.Items[0].N = 0;
        Assert.Throws<InvalidOperationException>(() => Issue(draft, receipt));
    }
}
