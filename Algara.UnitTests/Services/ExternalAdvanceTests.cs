using Algara.Data.Models;
using Algara.Web.Services;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Http;
using SkiaSharp;

namespace Algara.UnitTests.Services;

public sealed class ExternalAdvanceTests
{
    private static readonly DateOnly PaidOn = new(2026, 12, 14);
    private static readonly DateOnly HandedOver = new(2026, 12, 21);
    private const string Number = "0000000098";

    private static ExternalAdvancePage Page(long last = 105) => new(new AdvancePreview
    {
        CompanyN = 9, Issuer = new("Издател", "ЕИК", "123", "BG123", "Пловдив", "ул. Оборище 1"),
        RecipientN = 10, BillingPartnerN = 8, Recipient = new("Получател", "ЕИК", "456", null, "София", "ул. Рила 3"),
        MethodN = 2, PaymentMethod = "Банка", InvoiceDate = HandedOver.AddDays(3), LastNumber = last,
        Payment = new(175, 584, PaidOn, 360m), Name = "Аванс по поръчка №584",
        Totals = InvoiceDraftTotals.ForAdvance(360m)
    }, 22, "325", HandedOver, 1200m, 240m, 1);

    [Theory]
    [InlineData("0000000098", 0, "360", true)]
    [InlineData("0000000105", 7, "360,00", true)]
    [InlineData("0000000001", 1, "360.00", true)]
    [InlineData("0000000098", -1, "360.00", false)]
    [InlineData("0000000098", 8, "360.00", false)]
    [InlineData("0000000098", 1, "360.001", false)]
    [InlineData("0000000098", 1, "359,99", false)]
    [InlineData("0000000098", 1, "361.00", false)]
    [InlineData("0000000098", 1, "3,600.00", false)]
    [InlineData("0000000098", 1, null, false)]
    [InlineData("0000000000", 1, "360", false)]
    [InlineData("0000000106", 1, "360", true)]
    [InlineData("9999999999", 1, "360", true)]
    [InlineData("98", 1, "360", false)]
    [InlineData("00000000 8", 1, "360", false)]
    [InlineData("000000009８", 1, "360", false)]
    public void RequiresOriginalNumberDatesAndFullAmount(string number, int offset, string? amount, bool valid)
    {
        var request = ExternalAdvanceRules.Request(Page(), Guid.NewGuid());
        var error = ExternalAdvanceRules.Validate(request, number, PaidOn.AddDays(offset), amount);
        Assert.Equal(valid, error == null);
    }

    [Fact]
    public void RegistrationDoesNotAllocateANewNumberEvenAtEndOfSeries()
    {
        var page = Page(InvoiceNumber.MaxIssuedNumber);
        Assert.NotNull(InvoiceIssuance.BlockReason(page.Draft));
        Assert.Null(ExternalAdvanceRules.BlockReason(page));
        Assert.Null(ExternalAdvanceRules.BlockReason(Page(0)));
        Assert.NotNull(ExternalAdvanceRules.BlockReason(page with { LatestDate = PaidOn.AddDays(-1) }));
    }

    [Fact]
    public void RegistrationAdvancesTheSharedCounterOnlyForHigherOriginals()
    {
        Assert.Equal(3L, ExternalAdvanceRules.LastNumberAfterRegistration(2, "0000000003"));
        Assert.Equal(10L, ExternalAdvanceRules.LastNumberAfterRegistration(2, "0000000010"));
        Assert.Equal(10L, ExternalAdvanceRules.LastNumberAfterRegistration(10, "0000000003"));
        Assert.Equal(10L, ExternalAdvanceRules.LastNumberAfterRegistration(10, "0000000010"));
        Assert.Equal(InvoiceNumber.MaxIssuedNumber, ExternalAdvanceRules.LastNumberAfterRegistration(0, "9999999999"));
    }

    [Fact]
    public void RegistrationAcceptsTheNextNumberAndDoesNotDependOnUnrelatedInternalIssues()
    {
        var id = Guid.NewGuid();
        var request = ExternalAdvanceRules.Request(Page(2), id);
        Assert.Null(ExternalAdvanceRules.Validate(request, "0000000003", PaidOn, "360"));
        Assert.Equal(ExternalAdvanceRules.Request(Page(0), id), request);
        Assert.Equal(ExternalAdvanceRules.Request(Page(4), id), request);
    }

    [Fact]
    public void RegistrationRetainsTheOriginalAndSeparatesPaymentInvoiceAndRegistrationDates()
    {
        var now = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
        var page = Page();
        var file = new PreparedPrivateDocument([1, 2, 3], ".pdf");
        var invoice = ExternalAdvanceRules.Create(page, Guid.NewGuid(), Number, PaidOn.AddDays(1), file, "id", "Ива", now);
        Assert.Equal((Number, InvoiceNumber.Issued, InvoiceType.Advance), (invoice.Number, invoice.InvoiceNumberN, invoice.InvoiceTypeN));
        Assert.Equal((PaidOn, PaidOn.AddDays(1), now), (invoice.TaxDate, invoice.InvoiceDate, invoice.CreatedAtUtc));
        Assert.Equal((300m, 60m, 360m), (invoice.NetAmount, invoice.VatAmount, invoice.TotalAmount));
        var details = Assert.IsType<InvoiceDetail>(invoice.Details);
        Assert.Equal(InvoiceType.Advance, details.InvoiceTypeN);
        Assert.Equal((175L, 584, 8), (details.PaymentN!.Value, details.OrderN!.Value, invoice.PartnerN));
        Assert.Equal("Аванс-0000000098.pdf", details.AdvanceFile!.FileName);
        Assert.Equal(file.Contents, details.AdvanceFile.Contents);
        Assert.Null(details.CreditFile);
        Assert.Equal("RegisteredExternal", Assert.Single(invoice.History).Action);
        var line = Assert.Single(invoice.Items);
        Assert.Equal(InvoiceLineType.Advance, line.LineType);
        Assert.True(line.IsService);
        Assert.Equal(1, line.Quantity);
        Assert.Equal(page.Draft.Name, line.Name);
        Assert.Equal(300m, line.UnitPrice);
        Assert.Equal((300m, 60m, 360m), (line.NetAmount, line.VatAmount, line.TotalAmount));
        Assert.Null(line.SourceInvoiceItemN);
        Assert.Empty(invoice.Receipts);
        Assert.Equal(page.Draft.Payment, InvoiceIssuance.ReadAdvance(invoice).Payment);
    }

    [Fact]
    public void HandoverOrChangeInOtherAdvancesRequiresFreshReview()
    {
        var id = Guid.NewGuid();
        var page = Page();
        var request = ExternalAdvanceRules.Request(page, id);
        Assert.Equal(request, ExternalAdvanceRules.Request(Page(), id));
        Assert.NotEqual(request, ExternalAdvanceRules.Request(page with { ReceiptN = null }, id));
        Assert.NotEqual(request, ExternalAdvanceRules.Request(page with { OtherAdvances = 0m }, id));
        Assert.NotEqual(request, ExternalAdvanceRules.Request(page with { SaleTotal = 1100m }, id));
    }

    private static IFormFile Upload(byte[] bytes, string name, string mime) =>
        new FormFile(new MemoryStream(bytes), 0, bytes.Length, "original", name)
        {
            Headers = new HeaderDictionary(), ContentType = mime
        };

    [Theory]
    [InlineData(SKEncodedImageFormat.Jpeg, ".jpeg", "image/jpeg")]
    [InlineData(SKEncodedImageFormat.Png, ".png", "image/png")]
    [InlineData(SKEncodedImageFormat.Webp, ".webp", "image/webp")]
    public async Task OriginalImageIsValidatedWithoutReencoding(SKEncodedImageFormat format, string ext, string mime)
    {
        using var bitmap = new SKBitmap(12, 5);
        bitmap.Erase(SKColors.Coral);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 78);
        var bytes = data.ToArray();
        var result = await PrivateDocumentUploads.PrepareOriginalAsync(Upload(bytes, "photo" + ext, mime), default);
        Assert.Equal(bytes, result.Contents);
        Assert.Equal(mime, PrivateDocumentUploads.ContentType(result.Extension));
        await Assert.ThrowsAsync<ProductImageValidationException>(() =>
            PrivateDocumentUploads.PrepareOriginalAsync(Upload(bytes, "photo.pdf", "application/pdf"), default));
    }

    [Fact]
    public async Task RefusesEmptyInvalidMislabeledAndOversizedOriginals()
    {
        foreach (var file in new[]
        {
            Upload([], "empty.pdf", "application/pdf"),
            Upload([1, 2, 3], "not.png", "image/png"),
            Upload([1, 2, 3], "not.png", "application/pdf"),
            Upload([1, 2, 3], "not.exe", "application/octet-stream"),
            Upload(new byte[PrivateDocumentUploads.MaxBytes + 1], "big.pdf", "application/pdf")
        })
            await Assert.ThrowsAsync<ProductImageValidationException>(() =>
                PrivateDocumentUploads.PrepareOriginalAsync(file, default));
    }
}
