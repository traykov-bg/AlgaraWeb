using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Services;

public sealed class ProformaRulesTests
{
    private static readonly DateOnly Day = new(2026, 12, 26);

    private static InvoiceDraftTotals Total(decimal amount) => InvoiceDraftTotals.Calculate(
        [new DocumentItem { ProductN = 9, Name = "Диван", Unit = "бр.", Quantity = 1, UnitPrice = amount,
            VatRate = 20, UnitPriceIncludesVat = true }], []);

    private static ProformaPreview Example() => new()
    {
        CompanyN = 10, RecipientN = 12, BillingPartnerN = 11, SourceOrderN = 584, OrderVersion = "1",
        Issuer = new("Издател", "ЕИК", "123", "BG123", "Пловдив", "А"),
        Recipient = new("Получател", "ЕИК", "456", null, "София", "Б"),
        RecipientSnapshot = """{"Site":{"SiteName":"Склад"}}""", Kind = "Full", LastNumber = 25,
        MethodN = 1, PaymentMethod = "В брой", InvoiceDate = Day, DueOn = Day.AddDays(14),
        Totals = Total(1200m), OrderTotal = 1200m, PaidAtIssue = 360m
    };

    [Theory]
    [InlineData(0, "Full", 1200, 1200)]
    [InlineData(0, "Deposit", 360, 360)]
    [InlineData(0, "Balance", 1200, 1200)]
    [InlineData(180, "Deposit", 180, 180)]
    [InlineData(360, "Full", 1200, 840)]
    [InlineData(360, "Balance", 840, 840)]
    public void GrossAndAmountRequestedAreDistinct(decimal paid, string kind, decimal total, decimal requested)
    {
        var source = new ProformaSource(584, "Получател", default, 1200, paid, 360);
        var (lines, error) = ProformaRules.Calculate(source, Total(1200), kind);
        Assert.Null(error);
        Assert.NotNull(lines);
        var preview = Example() with { PaidAtIssue = paid, Kind = kind, Totals = lines };
        Assert.Null(ProformaRules.Check(preview));
        Assert.Equal(total, lines.Total);
        Assert.Equal(requested, preview.Requested);
        Assert.Equal(total, lines.Net + lines.Vat);
        var line = Assert.Single(lines.Lines);
        if (kind == "Full") Assert.Equal(9, line.Item.ProductN);
        else
        {
            Assert.True(line.Item.IsService);
            Assert.Contains("№584", line.Item.Name);
        }
    }

    [Theory]
    [InlineData("Full", 1200, 360)]
    [InlineData("Deposit", 0, 0)]
    [InlineData("Deposit", 360, 360)]
    [InlineData("Balance", 1201, 0)]
    [InlineData("Full", -1, 360)]
    [InlineData("Other", 0, 0)]
    public void InvalidRequestsCannotBeIssued(string kind, decimal paid, decimal deposit)
    {
        var order = new ProformaSource(584, "Получател", default, 1200, paid, deposit);
        Assert.Null(ProformaRules.Calculate(order, Total(1200), kind).Totals);
    }

    [Fact]
    public void PartialDepositUsesOnlyUnpaidCentsAndThenDefaultsToBalance()
    {
        var order = new ProformaSource(586, "Клиент", default, 420, 125.99m, 126);
        Assert.Equal("Deposit", ProformaRules.DefaultKind(order));
        var (totals, error) = ProformaRules.Calculate(order, Total(420), "Deposit");
        Assert.Null(error);
        Assert.Equal(0.01m, totals!.Total);
        Assert.Equal(totals.Total, totals.Net + totals.Vat);
        Assert.Equal("Balance", ProformaRules.DefaultKind(order with { Paid = 126 }));
        Assert.Equal("Full", ProformaRules.DefaultKind(order with { Paid = 0, Deposit = 0 }));
        Assert.Null(ProformaRules.Calculate(order, Total(419.99m), "Full").Totals);
    }

    [Fact]
    public void EachReviewedTermAndOrderVersionAreProtected()
    {
        var p = Example();
        var original = InvoiceIssuance.Fingerprint(p);
        foreach (var changed in new[]
        {
            p with { SourceOrderN = 585 }, p with { PaidAtIssue = 361 }, p with { OrderVersion = "2" },
            p with { OrderTotal = 1201 }, p with { Kind = "Balance" }, p with { Remarks = "Валидност" },
            p with { DueOn = Day }, p with { RecipientSnapshot = "{}" }, p with { Totals = Total(1201) }
        })
            Assert.NotEqual(original, InvoiceIssuance.Fingerprint(changed));
        Assert.Equal(original, InvoiceIssuance.Fingerprint(p with { CurrentPaid = 1000, ConvertedOrderN = 590 }));
    }

    [Fact]
    public void ValidityNumberingAndOriginAreChecked()
    {
        var p = Example();
        Assert.Null(ProformaRules.Check(p with { DueOn = Day, LastNumber = 10000000000 }));
        Assert.NotNull(ProformaRules.Check(p with { LastNumber = long.MaxValue }));
        Assert.NotNull(ProformaRules.Check(p with { DueOn = Day.AddDays(-1) }));
        Assert.NotNull(ProformaRules.Check(p with { DueOn = null }));
        Assert.NotNull(ProformaRules.Check(p with { Remarks = new string('а', 251) }));
        Assert.NotNull(ProformaRules.Check(p with { Remarks = "a\0b" }));
        Assert.NotNull(ProformaRules.Check(p with { SourceOrderN = null }));
        Assert.NotNull(ProformaRules.Check(p with { SourceOrderN = null, PaidAtIssue = 0, Kind = "Deposit" }));
    }

    [Fact]
    public void InvoiceKeyPropagatesToSeparateSeriesAndOriginalIsIndependentOfLaterPayment()
    {
        var p = Example();
        var invoice = InvoiceIssuance.Create(p, Guid.NewGuid(), "0000000026", "a", "Автор", default);
        Assert.Equal(InvoiceType.Proforma, invoice.InvoiceTypeN);
        Assert.Equal(InvoiceNumber.Proforma, invoice.InvoiceNumberN);
        Assert.Empty(invoice.Receipts);
        Assert.Null(invoice.Details);
        Assert.All(invoice.Items, row => Assert.Equal(InvoiceLineType.Sale, row.LineType));
        Assert.Null(invoice.Standalone);
        Assert.Equal("ProformaIssued", Assert.Single(invoice.History).Action);
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var key = db.Invoices.Add(invoice).Property(i => i.N);
        Assert.True(key.IsTemporary);
        var source = Assert.IsType<Proforma>(invoice.Proforma);
        Assert.Same(invoice, source.Invoice);
        Assert.Equal(key.CurrentValue, db.Entry(source).Property(s => s.InvoiceN).CurrentValue);
        Assert.True(db.Entry(source).Property(s => s.ConvertedOrderN).Metadata.IsConcurrencyToken);
        var line = Assert.Single(invoice.Items);
        Assert.Null(line.DocumentItemN);
        Assert.Null(line.StandaloneInvoice);
        Assert.Equal(key.CurrentValue, db.Entry(line).Property(i => i.ProformaN).CurrentValue);
        var read = ProformaRules.Read(invoice, Day.AddDays(20), 460m, 740m);
        Assert.True(read.Expired);
        Assert.Equal("Склад", read.SiteName);
        Assert.Equal(584, read.LinkedOrderN);
        Assert.Equal(1200m, read.Totals.Total);
        Assert.Equal(360m, read.PaidAtIssue);
        Assert.Equal(840m, read.Requested);
        Assert.Equal(740m, read.CurrentBalance);
    }

    [Fact]
    public void StandaloneFreeTextServiceRemainsLinkedOnlyToItsProforma()
    {
        var (lines, _) = StandaloneInvoiceRules.Calculate(
            [new() { Name = "Монтаж", Quantity = 2, UnitPrice = 19.95m, Discount = 10m }], []);
        var preview = Example() with { PaidAtIssue = 0m, SourceOrderN = null, OrderTotal = 35.92m, Totals = lines! };
        Assert.Null(ProformaRules.Check(preview));
        var invoice = InvoiceIssuance.Create(preview, Guid.NewGuid(), "0000000001", "actor", "Име", default);
        var item = Assert.Single(invoice.Items);
        Assert.True(item.IsService);
        Assert.Null(item.ProductN);
        Assert.Null(item.DocumentItemN);
        Assert.Null(item.StandaloneInvoice);
        Assert.Same(invoice.Proforma, item.Proforma);
        Assert.Equal(19.95m, item.GrossUnitPrice);
        Assert.Equal(35.92m, item.TotalAmount);
    }
}
