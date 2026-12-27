using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;
using static Algara.Web.Services.Warehouse.SalesReportRules;

namespace Algara.UnitTests.Services;

public sealed class SalesReportRulesTests
{
    private static readonly DateOnly Period = new(2026, 12, 1);
    private static SalesReportDocument Row(string key, string kind, long gross, params string[] requires)
    {
        var net = AdvanceNet(gross);
        return new()
        {
            Key = key, Type = kind, Order = 590, No = key[1..], Day = Period, Buyer = "Клиент",
            Store = "Магазин", Kind = "retail", Requires = requires, Gross = gross, Net = net, Vat = gross - net,
            DocumentN = key.StartsWith('d') ? int.Parse(key[1..]) : null,
            PaymentN = key.StartsWith('d') ? null : key[1..]
        };
    }

    private static SalesReportData Draft(params SalesReportDocument[] rows) =>
        new(44, "Магазин", "123", null, "София", Month(Period), Last(Period), rows);

    private static SalesReport Close(SalesReportData data, string[] omitted, string[] included)
    {
        data = data with { Version = Fingerprint(data) };
        var request = new SalesReportRequest(Guid.NewGuid(), data.CompanyN, Period, new(2027, 1, 3),
            data.Version, omitted, included);
        var chosen = Select(data, omitted, included);
        Assert.NotNull(chosen);
        return Create(data, request, chosen, new(data.Company, null, data.Registration, null, null, data.Address),
            "11", "id1", "Служител", new DateTime(2027, 1, 3, 10, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void DocumentTaxRoundingIsNotRecalculatedFromTheMonthlyTotal()
    {
        var draft = Draft(Row("d314", "sale", 25600), Row("d315", "sale", 154000),
            Row("d318", "sale", 77000), Row("d319", "sale", 114400));
        var whole = Close(draft, [], ["d319", "d318", "d315", "d314"]);
        Assert.Equal((3091.66m, 618.34m, 3710m),
            (whole.Invoice.NetAmount, whole.Invoice.VatAmount, whole.Invoice.TotalAmount));
        var partial = Close(draft, ["d319"], ["d314", "d315", "d318"]);
        Assert.Equal((2138.33m, 427.67m, 2566m),
            (partial.Invoice.NetAmount, partial.Invoice.VatAmount, partial.Invoice.TotalAmount));
        Assert.DoesNotContain(partial.Sources, x => x.DocumentN == 319);
        Assert.Equal(["d319"], Read(partial.Snapshot).Omitted);
    }

    [Fact]
    public void StoredCopyContainsSignedSourcesExceptionsAndActualDateOnlyFromServer()
    {
        var sale = Row("d329", "sale", 120000);
        var deduction = Row("a185", "deduct", -36000, sale.Key) with { FromNumber = "10", OriginN = 329 };
        var firm = Row("d300", "sale", 14600) with { Reason = "Без фактура", Review = true };
        var data = Draft(sale, deduction, firm);
        var saved = Close(data, [], [sale.Key, deduction.Key]);
        data.Documents[0] = sale with { Gross = 123 };
        var snapshot = Read(saved.Snapshot);
        Assert.Equal(120000, snapshot.Documents[0].Gross);
        Assert.Equal("10", snapshot.Documents[1].FromNumber);
        Assert.True(snapshot.Documents[2].Review);
        Assert.Equal([sale.Key, deduction.Key], snapshot.Included);
        Assert.Equal(Period, saved.Period);
        Assert.Equal(Last(Period), saved.Invoice.TaxDate);
        Assert.Equal(new DateOnly(2027, 1, 3), saved.Invoice.InvoiceDate);
        Assert.Equal("Служител", snapshot.Author);
        Assert.Equal("11", snapshot.Number);
        Assert.Equal(InvoiceNumber.SalesReport, saved.Invoice.InvoiceNumberN);
        Assert.Equal(InvoiceType.SalesReport, saved.Invoice.InvoiceTypeN);
        Assert.Equal(840m, saved.Invoice.TotalAmount);
        Assert.Equal(700m, saved.Invoice.NetAmount);
        Assert.Equal("Closed", saved.Invoice.Status);
        Assert.Single(saved.Invoice.History);
        Assert.Empty(saved.Invoice.Receipts);
        Assert.Empty(saved.Invoice.Items);
        Assert.Equal(-360m, saved.Sources.Single(x => x.PaymentN == 185 && x.Kind == "Deduction").TotalAmount);
        Assert.Equal(329, saved.Sources.Single(x => x.Kind == "Sale").DocumentN);
    }

    [Fact]
    public void ExplicitSelectionCannotAddBlockedOrMissingInputsOrForgeAutomaticRows()
    {
        var data = Draft(Row("d1", "sale", 100), Row("d2", "sale", 100) with { Reason = "Фактура" },
            Row("p2", "deposit", 40), Row("a2", "deduct", -40, "p2", "d1"));
        Assert.Null(Select(data, [], ["d1", "d2", "p2", "a2"]));
        Assert.Null(Select(data, ["d2"], ["d1", "p2", "a2"]));
        Assert.Null(Select(data, [], ["d1", "p2"]));
        Assert.Null(Select(data, ["a2"], ["d1", "p2"]));
        Assert.Null(Select(data, ["d1"], ["p2", "a2"]));
        Assert.Null(Select(data, ["d1", "d1"], ["p2"]));
        Assert.Null(Select(data, [], ["d1", "d1", "p2"]));
        Assert.Null(Select(data, [], ["d1", "p2", "a3"]));
        Assert.Null(Select(data, ["d1", "p2"], []));
        Assert.NotNull(Select(data, ["p2"], ["d1"]));
        Assert.NotNull(Select(data, ["d1"], ["p2"]));
        Assert.Equal(100, Select(data, [], ["d1", "p2", "a2"])!.Sum(s => s.Gross));
    }

    [Fact]
    public void CreditsCannotOutliveTheirSameMonthSaleButPreviousPeriodReturnsCanStandAlone()
    {
        var data = Draft(Row("d41", "sale", 12000), Row("d42", "credit", -6000, "d41"),
            Row("d43", "return", -13500));
        Assert.Null(Select(data, ["d41"], ["d42", "d43"]));
        Assert.Equal(-135m, Close(data, ["d41"], ["d43"]).Invoice.TotalAmount);
        Assert.Equal(-15m, Close(data, ["d42"], ["d41", "d43"]).Invoice.TotalAmount);
        Assert.Equal(0m, Close(Draft(Row("d1", "sale", 50), Row("d2", "return", -50, "d1")),
            [], ["d1", "d2"]).Invoice.TotalAmount);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, -2)]
    public void CreditAmountsAndQuantitiesAreSignedIndependently(bool priceOnly, int qty)
    {
        var doc = new Document { DocumentTypeN = DocumentType.Credit, Direction = DocumentDirection.Outgoing };
        doc.Items.Add(new()
        {
            N = 99, Document = doc, ProductN = 82, SourceDocumentItemN = 77, VariantN = 4,
            UnitPrice = priceOnly ? 60 : 30, Quantity = priceOnly ? 1 : 2, ValueOnly = priceOnly,
            UnitPriceIncludesVat = true, VatRate = 20
        });
        var line = Assert.Single(Lines(doc));
        Assert.Equal(qty, line.Qty);
        Assert.Equal((-5000L, -1000L, -6000L), (line.Net, line.Vat, line.Gross));
        Assert.Equal(77, line.SourceItemN);
        Assert.Equal(4, line.VariantN);
    }

    [Fact]
    public void MixedRatesServicesDiscountsAndRoundingReconcileAtLineLevel()
    {
        var doc = new Document { DocumentTypeN = DocumentType.Receipt, Direction = DocumentDirection.Outgoing };
        doc.Items.AddRange([
            new() { Document = doc, N = 3, UnitPrice = 10, Discount = 10, Quantity = 1, UnitPriceIncludesVat = true, IsService = true, VatRate = 0 },
            new() { Document = doc, N = 2, UnitPrice = .03m, Quantity = -1, UnitPriceIncludesVat = true, VatRate = 20 },
            new() { Document = doc, N = 1, UnitPrice = .03m, Quantity = -1, UnitPriceIncludesVat = true, VatRate = 20 }
        ]);
        var lines = Lines(doc);
        Assert.Equal([1, 2, 3], lines.Select(l => l.ItemN));
        Assert.All(lines, line => Assert.Equal(1, line.Qty));
        Assert.Equal([3L, 2L, 900L], lines.Select(l => l.Net));
        Assert.Equal(1, lines.Sum(l => l.Vat));
        Assert.Equal(906, lines.Sum(l => l.Gross));
        Assert.True(lines[2].Service);
        Assert.Equal(0, lines[2].Rate);
    }

    [Fact]
    public void AllSourcesAndExclusionsParticipateInReviewEvenWhenAmountsAreEqual()
    {
        var row = Row("d1", "sale", 1200);
        var held = Row("d2", "sale", 1200) with { Review = true, Reason = "За проверка" };
        var stamp = Fingerprint(Draft(row, held));
        Assert.NotEqual(stamp, Fingerprint(Draft(row with { DocumentN = 7 }, held)));
        Assert.NotEqual(stamp, Fingerprint(Draft(row, held with { Reason = "Фактура" })));
        Assert.NotEqual(stamp, Fingerprint(Draft(row, held) with { CompanyN = 77 }));
        Assert.NotEqual(stamp, Fingerprint(Draft(row, held) with { Through = Period }));
        Assert.Equal(stamp, Fingerprint(Draft(row, held)));
    }

    [Fact]
    public void EFRejectsMutationOfClosedReportSourcesBeforeContactingSql()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var report = new SalesReport { InvoiceN = 5, CompanyN = 44 };
        db.SalesReports.Attach(report);
        report.Snapshot = "{}";
        Assert.Contains("immutable", Assert.Throws<InvalidOperationException>(() => db.SaveChanges()).Message);
        db.ChangeTracker.Clear();
        db.SalesReportSources.Remove(new SalesReportSource { N = 3, InvoiceN = 5 });
        Assert.Contains("immutable", Assert.Throws<InvalidOperationException>(() => db.SaveChanges()).Message);
    }
}
