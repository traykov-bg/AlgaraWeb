using Algara.Data.Models;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Services;

public sealed class HistoricalInvoiceDateTests
{
    private static readonly DateOnly Handover = new(2026, 11, 7);
    private static readonly DateOnly ReceiptDate = new(2026, 12, 28);

    private static InvoicePreview Draft(int n = 1) => new()
    {
        CompanyN = 9, Issuer = new("Издател", "ЕИК", "123", "BG123", "Пловдив", "ул. Люлякова 3"),
        RecipientN = 8, BillingPartnerN = 8, Recipient = new("Получател", "ЕИК", "456", null, "София", "ул. Рила 3"),
        MethodN = 1, PaymentMethod = "В брой", Methods = [new(1, "В брой")],
        InvoiceDate = ReceiptDate, LastNumber = 100, Store = "Магазин", CreditNumbers = [],
        Receipt = new(n, n, $"{n}", ReceiptDate.AddDays(1 - n), 0),
        Totals = InvoiceDraftTotals.Calculate([new DocumentItem
        {
            N = n, ProductN = 50, Name = "Маса", Unit = "бр.", Quantity = -1,
            UnitPrice = 650m, UnitPriceIncludesVat = true, VatRate = 20
        }], [])
    };

    private static Invoice Save(InvoicePreview draft) =>
        InvoiceIssuance.Create(draft, Guid.NewGuid(), "0000000101", "staff", "Ива", DateTime.UnixEpoch);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OriginalOrNewInvoiceReprintsTheVerifiedTaxDateAndActualLateReceiptDate(bool external)
    {
        var tax = Handover.AddDays(1);
        var issued = external ? Handover.AddDays(5) : ReceiptDate.AddDays(1);
        var draft = Draft() with { HistoricalTaxDate = tax, InvoiceDate = issued };
        Assert.Null(InvoiceIssuance.BlockReason(draft, registeringExternal: external));
        var invoice = Save(draft);
        var link = Assert.Single(invoice.Receipts);
        Assert.Null(link.DocumentDate);
        Assert.Null(Assert.Single(invoice.Items).ReceiptDocumentN);
        link.Document = new Document { N = link.DocumentN, HandoverOn = Handover, DocumentDate = ReceiptDate };

        var copy = InvoiceIssuance.Read(invoice);
        Assert.False(copy.Combined);
        Assert.Equal(issued, copy.InvoiceDate);
        Assert.Equal(tax, copy.TaxDate);
        Assert.Equal(ReceiptDate, copy.Receipt.DocumentDate);
        Assert.Equal(650m, copy.Totals.Total);
    }

    [Fact]
    public void TaxDateIsPartOfThePreviewAndCannotFollowIssue()
    {
        var draft = Draft() with { HistoricalTaxDate = Handover };
        Assert.NotEqual(InvoiceIssuance.Fingerprint(draft),
            InvoiceIssuance.Fingerprint(draft with { HistoricalTaxDate = Handover.AddDays(1) }));
        Assert.NotNull(InvoiceIssuance.BlockReason(draft with { HistoricalTaxDate = ReceiptDate.AddDays(1) }));
    }

    [Fact]
    public void CombinedInvoicesStillPrintTheFrozenDateOfEachPart()
    {
        var (draft, error) = CombinedInvoice.Prepare(8, new([1, 2], []), 1,
            [new(Draft(1), "А", 0m, null), new(Draft(2), "Б", 0m, null)]);
        Assert.Null(error);
        var invoice = Save(Assert.IsType<InvoicePreview>(draft));
        foreach (var link in invoice.Receipts)
            link.Document = new Document { N = link.DocumentN, HandoverOn = Handover, DocumentDate = ReceiptDate };

        var copy = InvoiceIssuance.Read(invoice);
        Assert.True(copy.Combined);
        Assert.Null(copy.HistoricalTaxDate);
        Assert.Equal(ReceiptDate, copy.TaxDate);
        Assert.Equal([ReceiptDate.AddDays(-1), ReceiptDate], copy.Parts.Select(p => p.Receipt.DocumentDate));
    }
}
