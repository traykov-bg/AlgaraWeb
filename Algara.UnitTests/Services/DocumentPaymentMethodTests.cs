using Algara.Data.Models;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Services;

public sealed class DocumentPaymentMethodTests
{
    private static InvoicePreview Draft(int? method, string? name) => new()
    {
        CompanyN = 5, Issuer = new("Издател ООД", "EIK", "111222333", "BG111222333", "Варна", "ул. Бряг 8"),
        RecipientN = 17, BillingPartnerN = 17, Recipient = new("Фирма", "EIK", "222333444", null, "София", "ул. Река 5"),
        Receipt = new(8, 77, "3", new(2026, 12, 21), 0), Store = "Магазин", CreditNumbers = [],
        InvoiceDate = new(2026, 12, 22), LastNumber = 100, MethodN = method, PaymentMethod = name,
        Totals = InvoiceDraftTotals.Calculate([new DocumentItem
        {
            N = 5, ProductN = 12, Quantity = 1, UnitPrice = 120, VatRate = 20, UnitPriceIncludesVat = true
        }], [])
    };

    [Theory]
    [InlineData(null, "Карта")]
    [InlineData(0, "Карта")]
    [InlineData(2, null)]
    [InlineData(2, " ")]
    public void ExpectedMethodIsRequiredEvenIfOtherDetailsAreComplete(int? method, string? name) =>
        Assert.Contains("плащане", InvoiceIssuance.BlockReason(Draft(method, name)));

    [Fact]
    public void ExpectedPaymentTypeAndLabelAreBoundToThePreviewAndFrozenOnIssue()
    {
        var draft = Draft(2, "Банков превод");
        Assert.Null(InvoiceIssuance.BlockReason(draft));
        Assert.NotEqual(InvoiceIssuance.Fingerprint(draft), InvoiceIssuance.Fingerprint(Draft(5, "Банков превод")));
        var invoice = InvoiceIssuance.Create(draft, Guid.NewGuid(), "0000000101", "staff", "Ива", DateTime.UnixEpoch);
        Assert.Equal(2, invoice.PayType);
        Assert.Equal("Банков превод", invoice.PaymentMethod);
        var saved = InvoiceIssuance.Read(invoice);
        Assert.Equal(draft.MethodN, saved.MethodN);
        Assert.Equal(draft.PaymentMethod, saved.PaymentMethod);
    }
}
