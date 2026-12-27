using Algara.Data.Models;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Services;

public sealed class SaleRulesTests
{
    private static DocumentItem Original(int n = 7) => new()
    {
        Document = new Document { DocumentTypeN = DocumentType.Receipt, Direction = DocumentDirection.Outgoing },
        N = n, ProductN = 101, VariantN = 8, Quantity = -3, Sku = "R-1", UnitPrice = 190.05m,
        Discount = 10, VatRate = 20, UnitPriceIncludesVat = true, OrderItemN = 42
    };

    [Theory]
    [InlineData(false, -3)]
    [InlineData(true, 3)]
    public void InvoiceUsesCommercialUnitsForBothOutgoingGoodsAndServices(bool service, int signedQuantity)
    {
        var line = new DocumentItem
        {
            ProductN = 10, Quantity = signedQuantity, IsService = service, UnitPrice = 120m, VatRate = 20m
        };
        Assert.Equal(3, line.Units);
        Assert.Equal(360m, line.SaleLineTotal);
        var invoice = Assert.Single(InvoiceDraftTotals.Calculate([line], []).Lines);
        Assert.Equal((3, 360m), (invoice.Quantity, invoice.Total));
    }

    [Fact]
    public void SaleRoundsDiscountToAgreedUnitPriceButSupplierKeepsDocumentRounding()
    {
        var item = Original();
        Assert.Equal(171.05m, item.SaleUnitPrice);
        Assert.Equal(513.15m, item.SaleLineTotal);
        var amount = WarehouseValuation.Calculate([item]);
        Assert.Equal(513.15m, amount.Total);
        Assert.Equal(427.63m, amount.Net);
        Assert.Equal(85.52m, amount.Vat);
        item.Document.Direction = DocumentDirection.Incoming;
        item.Quantity = item.Units;
        Assert.Equal(513.14m, WarehouseValuation.Calculate([item]).Total);
    }

    [Fact]
    public void ReturnRoundsGrossToCentsBeforeCalculatingVatOnProratedPrice()
    {
        var item = Original();
        item.Discount = 0;
        item.UnitPrice = 100m;
        item.Quantity = -7;
        var line = SaleRules.CreditLine(item, new CreditOption(item.N, item.Name, 7, 699.99m, false),
            new SaleInput { Quantity = 7 })!;
        line.Document = new Document { DocumentTypeN = DocumentType.Credit, Direction = DocumentDirection.Outgoing };
        var amount = WarehouseValuation.Calculate([line]);
        Assert.Equal(699.99m, amount.Total);
        Assert.Equal(583.33m, amount.Net);
        Assert.Equal(116.66m, amount.Vat);
    }

    [Fact]
    public void PriceCutAndReturnsShareOnlyTheOriginalLineValue()
    {
        var sale = Original();
        var other = Original(8);
        var lines = new List<DocumentItem>();
        CreditOption Left() => SaleRules.Remaining([sale, other], lines).Single(x => x.N == sale.N);
        var reduction = SaleRules.CreditLine(sale, Left(), new SaleInput { ValueOnly = true, CreditAmount = 10.01m })!;
        Assert.True(reduction.ValueOnly);
        lines.Add(reduction);
        Assert.Equal(3, Left().Quantity);
        Assert.Equal(503.14m, Left().Amount);
        foreach (var qty in new[] { 1, 2 })
        {
            var returned = SaleRules.CreditLine(sale, Left(), new SaleInput { Quantity = qty })!;
            Assert.Equal(sale.N, returned.SourceDocumentItemN);
            Assert.Equal(sale.OrderItemN, returned.OrderItemN);
            Assert.Equal(sale.VariantN, returned.VariantN);
            Assert.Equal(sale.Sku, returned.Sku);
            Assert.False(returned.ValueOnly);
            lines.Add(returned);
        }
        Assert.Equal(sale.SaleLineTotal, lines.Sum(i => i.SaleLineTotal));
        var remaining = Assert.Single(SaleRules.Remaining([sale, other], lines));
        Assert.Equal(other.N, remaining.N);
        Assert.Equal(other.SaleLineTotal, remaining.Amount);
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(4, 0, false)]
    [InlineData(-1, 0, false)]
    [InlineData(1, 514, true)]
    [InlineData(1, 0, true)]
    [InlineData(1, -3, true)]
    public void RejectsExcessOrNonpositiveCredits(int quantity, int amount, bool valueOnly)
    {
        var sale = Original();
        Assert.Null(SaleRules.CreditLine(sale, SaleRules.Remaining([sale], []).Single(),
            new SaleInput { ValueOnly = valueOnly, Quantity = quantity, CreditAmount = amount }));
    }

    [Fact]
    public void ServiceAllowsOnlyPriceReductionAndFullyCreditedGoodsCanStillReturnOnce()
    {
        var line = Original();
        line.IsService = true;
        line.Quantity = line.Units;
        var option = SaleRules.Remaining([line], []).Single();
        Assert.Null(SaleRules.CreditLine(line, option, new SaleInput { Quantity = 1 }));
        var reduction = SaleRules.CreditLine(line, option, new SaleInput { ValueOnly = true, CreditAmount = option.Amount })!;
        Assert.Empty(SaleRules.Remaining([line], [reduction]));
        line.IsService = false;
        line.Quantity = -line.Units;
        option = Assert.Single(SaleRules.Remaining([line], [reduction]));
        var back = SaleRules.CreditLine(line, option, new SaleInput { Quantity = 3 })!;
        Assert.Equal(0m, back.SaleLineTotal);
        Assert.Empty(SaleRules.Remaining([line], [reduction, back]));
    }

    [Theory]
    [InlineData(3, 1, 1, 2, 3, true)]
    [InlineData(3, 1, 0, 2, 3, false)]
    [InlineData(3, 1, 0, 1, 2, false)]
    [InlineData(3, 3, 1, 0, 1, true)]
    [InlineData(3, 1, 2, 9, 2, false)]
    [InlineData(3, 0, 0, 9, 4, false)]
    public void NeverSpendsOtherReservationsOrFloatingHolds(int physical, int held, int own, int free, int quantity, bool allowed)
        => Assert.Equal(allowed, SaleRules.CanSell(physical, held, own, free, quantity));

    [Fact]
    public void SuccessivePhysicalReturnsRestoreExactRecordedCost()
    {
        const decimal cost = 101.123456m;
        var a = SaleRules.Share(cost, 3, 1, 6);
        var b = SaleRules.Share(cost - a, 2, 1, 6);
        var c = SaleRules.Share(cost - a - b, 1, 1, 6);
        Assert.Equal(cost, a + b + c);
    }

    [Fact]
    public void PaidDepositIsCappedAndNeverAddedToPayment()
    {
        var order = new Order { TotalAmount = 1200, DepositRequired = true, DepositPercent = 30 };
        Assert.Equal(360m, SaleRules.DepositPaid(order, 500m));
        Assert.Equal(35m, SaleRules.DepositPaid(order, 35m));
        order.DepositExempt = true;
        Assert.Equal(0m, SaleRules.DepositPaid(order, 500m));
    }
}
