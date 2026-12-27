using Algara.Data.Models;
using Algara.Web.Services.Warehouse;

namespace Algara.UnitTests.Services;

public sealed class InvoiceDraftTotalsTests
{
    private static DocumentItem Sale(int n, decimal price, int quantity = 1, decimal discount = 0, decimal vat = 20) =>
        new() { N = n, ProductN = 9, UnitPrice = price, Quantity = -quantity, Discount = discount,
            VatRate = vat, UnitPriceIncludesVat = true };

    private static DocumentItem Credit(int n, decimal unit, bool valueOnly = false, int quantity = 1) =>
        new() { SourceDocumentItemN = n, UnitPrice = unit, Quantity = quantity, ValueOnly = valueOnly,
            VatRate = 20m, UnitPriceIncludesVat = true };

    [Fact]
    public void ReturnKeepsTheOriginalDiscountAndAgreedRoundedUnitPrice()
    {
        var original = Sale(3, 190.05m, 3, 10m);
        var result = InvoiceDraftTotals.Calculate([original], [Credit(3, 171.05m)]);
        var line = Assert.Single(result.Lines);
        Assert.Same(original, line.Item);
        Assert.Equal(-3, original.Quantity);
        Assert.Equal(2, line.Quantity);
        Assert.False(line.Adjusted);
        Assert.Equal(10m, line.Discount);
        Assert.Equal(158.375m, line.UnitNet);
        Assert.Equal((285.08m, 57.02m, 342.10m), (result.Net, result.Vat, result.Total));
    }

    [Fact]
    public void ReductionAndReturnAreAppliedOnceToTheirOwnLineDespiteMatchingProductIds()
    {
        var result = InvoiceDraftTotals.Calculate([Sale(7, 120m, 3, 10), Sale(8, 120m)],
            [Credit(7, 24m, true), Credit(7, 100m), Credit(99, 120m)]);
        var adjusted = result.Lines[0];
        Assert.True(adjusted.Adjusted);
        Assert.Equal((2, 83.333333m, 0m, 200m), (adjusted.Quantity, adjusted.UnitNet, adjusted.Discount, adjusted.Total));
        Assert.False(result.Lines[1].Adjusted);
        Assert.Equal(120m, result.Lines[1].Total);
        Assert.Equal((266.67m, 53.33m, 320m), (result.Net, result.Vat, result.Total));
    }

    [Fact]
    public void GrossAfterReductionIsNotReconstructedFromTheRoundedDisplayPrice()
    {
        var result = InvoiceDraftTotals.Calculate([Sale(9, 100m, 7)], [Credit(9, .01m, true)]);
        Assert.Equal(7, Assert.Single(result.Lines).Quantity);
        Assert.Equal((583.33m, 116.66m, 699.99m), (result.Net, result.Vat, result.Total));
    }

    [Fact]
    public void EqualRemaindersUseSourceKeyAndZeroRateKeepsItsWholeAmount()
    {
        var result = InvoiceDraftTotals.Calculate([Sale(7, .03m), Sale(4, 3m, vat: 0), Sale(1, .03m)], []);
        Assert.Equal(new[] { 1, 4, 7 }, result.Lines.Select(l => l.Item.N));
        Assert.Equal(new[] { .03m, 3m, .02m }, result.Lines.Select(l => l.Net));
        Assert.Equal((3.05m, .01m, 3.06m), (result.Net, result.Vat, result.Total));
        Assert.Equal(result.Vat, result.Lines.Sum(l => l.Vat));
        Assert.All(result.Lines, l => Assert.Equal(l.Total, l.Net + l.Vat));
    }

    [Fact]
    public void LargestRemainderWinsBeforeSourceKey()
    {
        var result = InvoiceDraftTotals.Calculate([Sale(1, .03m), Sale(2, .02m), Sale(3, .01m)], []);
        Assert.Equal(new[] { .02m, .02m, .01m }, result.Lines.Select(l => l.Net));
        Assert.Equal(.05m, result.Net);
    }

    [Fact]
    public void FreeGoodsAndServicesRemainButReturnedQuantitiesDisappear()
    {
        var service = Sale(2, 0);
        service.IsService = true;
        service.Quantity = 1;
        var result = InvoiceDraftTotals.Calculate([Sale(1, 80m, discount: 100), service, Sale(3, 60m, 2), Sale(4, 30m)],
            [Credit(3, 60m, quantity: 2)]);
        Assert.Equal(new[] { 1, 2, 4 }, result.Lines.Select(l => l.Item.N));
        Assert.Equal(30m, result.Total);
        Assert.Equal(100m, result.Lines[0].Discount);
        Assert.Equal(0m, result.Lines[1].UnitNet);
    }

    [Fact]
    public void FullCreditsLeaveNoAmountToInvoice()
    {
        var service = Sale(2, 60m);
        service.IsService = true;
        service.Quantity = 1;
        var result = InvoiceDraftTotals.Calculate([Sale(1, 80m), service, Sale(3, 40m)],
            [Credit(1, 80m), Credit(2, 60m, true), Credit(3, 40m, true)]);
        Assert.Equal((0m, 0m, 0m), (result.Net, result.Vat, result.Total));
        Assert.All(result.Lines, l => Assert.Equal(0m, l.Total));
    }

    [Fact]
    public void UnsupportedRateIsRejectedLikeOtherWarehouseDocuments()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => InvoiceDraftTotals.Calculate([Sale(1, 200m, vat: 9m)], []));
    }
}
