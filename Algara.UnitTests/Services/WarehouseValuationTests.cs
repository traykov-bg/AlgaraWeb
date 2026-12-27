using Algara.Data.Models;
using Algara.Web.Services.Warehouse;

namespace Algara.UnitTests.Services;

public sealed class WarehouseValuationTests
{
    private static DocumentItem Line(decimal price, int quantity = 1, bool gross = false, decimal discount = 0m, decimal vat = 20m)
        => new()
        {
            Quantity = quantity, UnitPrice = price, UnitPriceIncludesVat = gross,
            Discount = discount, VatRate = vat
        };

    [Fact]
    public void EquivalentSupplierFormsProduceOneNetCostAndOnePayable()
    {
        foreach (var line in new[] { Line(75m, 4), Line(90m, 4, gross: true) })
        {
            var amounts = WarehouseValuation.Calculate([line]);
            Assert.Equal(300m, amounts.Net);
            Assert.Equal(60m, amounts.Vat);
            Assert.Equal(360m, amounts.Total);
            Assert.Equal(300m, Assert.Single(amounts.NetByLine));
            Assert.Equal(70m, (2 * 60m + amounts.Net) / (2 + 4));
        }
    }

    [Fact]
    public void GrossInputIsConvertedAfterQuantityWithoutRoundingTheEnteredUnit()
    {
        var amounts = WarehouseValuation.Calculate([Line(10m, 3, gross: true)]);
        Assert.Equal(25m, amounts.Net);
        Assert.Equal(5m, amounts.Vat);
        Assert.Equal(30m, amounts.Total);
    }

    [Fact]
    public void MixedEntryModesAndDiscountsRetainOriginalBasis()
    {
        var amounts = WarehouseValuation.Calculate([Line(10m, 3, true, 10m), Line(75m, 4, false, 25m)]);
        Assert.Equal(247.50m, amounts.Net);
        Assert.Equal(49.50m, amounts.Vat);
        Assert.Equal(297m, amounts.Total);
        Assert.Equal(new[] { 22.50m, 225m }, amounts.NetByLine);
    }

    [Fact]
    public void DistributesCentsByLargestRemainderThenOriginalLineOrder()
    {
        var amounts = WarehouseValuation.Calculate([Line(0.05m, gross: true), Line(0.01m, gross: true),
            Line(0.01m, gross: true), Line(0.01m, gross: true)]);
        Assert.Equal(0.07m, amounts.Net);
        Assert.Equal(0.08m, amounts.Total);
        Assert.Equal(new[] { 0.04m, 0.01m, 0.01m, 0.01m }, amounts.NetByLine);
        var tied = WarehouseValuation.Calculate([Line(10m, gross: true), Line(10m, gross: true), Line(10m, gross: true)]);
        Assert.Equal(new[] { 8.34m, 8.33m, 8.33m }, tied.NetByLine);
    }

    [Fact]
    public void HalfCentRoundsAwayFromZeroAtDocumentLevelOnly()
    {
        var discounted = WarehouseValuation.Calculate([Line(0.01m, discount: 50m)]);
        Assert.Equal(0.01m, discounted.Net);
        Assert.Equal(0.01m, discounted.Total);
        var pair = WarehouseValuation.Calculate([Line(0.01m, discount: 50m), Line(0.01m, discount: 50m)]);
        Assert.Equal(0.01m, pair.Net);
        Assert.Equal(0.01m, pair.Total);
        Assert.Equal(new[] { 0.01m, 0m }, pair.NetByLine);
        var below = WarehouseValuation.Calculate([Line(0.01m, discount: 50.01m)]);
        Assert.Equal(0m, below.Net);
        Assert.Equal(0.01m, below.Total);
    }

    [Fact]
    public void MixedSixDecimalPricesAlwaysAllocateTheFullNetValue()
    {
        var lines = Enumerable.Range(1, 100).Select(i =>
            Line(9998.999999m * i, 9999, i % 2 == 0, i / 100m)).ToArray();
        var amounts = WarehouseValuation.Calculate(lines);
        Assert.Equal(amounts.NetByLine.Sum(), amounts.Net);
        Assert.Equal(amounts.Total, amounts.Net + amounts.Vat);
        Assert.All(amounts.NetByLine, value => Assert.Equal(value, decimal.Round(value, 2)));
    }

    [Fact]
    public void ProductionAndTransferAmountsHaveNoVat()
    {
        var amount = WarehouseValuation.Calculate([Line(460m, vat: 0m)]);
        Assert.Equal(0m, amount.Vat);
        Assert.Equal(460m, amount.Net);
        Assert.Equal(amount.Net, amount.Total);
        Assert.Equal(420m, (2 * 400m + amount.Net) / 3);
    }

    [Fact]
    public void TransferHasTwoSignedStockAmountsAndOneCommercialPrice()
    {
        var sender = new StoreStock { Quantity = 5, StockValue = 2000m };
        var withdrawal = WarehouseValuation.Withdraw(sender, 2, 460m);
        var sent = Line(withdrawal.UnitPrice, -2, vat: 0);
        var received = Line(withdrawal.UnitPrice, 2, vat: 0);
        sent.StockValue = -withdrawal.CarryingValue;
        received.StockValue = withdrawal.TransferValue;
        Assert.Equal(920m, WarehouseValuation.Calculate([sent]).Net);
        Assert.Equal(920m, WarehouseValuation.Calculate([received]).Net);
        Assert.Equal(0, sent.Quantity + received.Quantity);
        Assert.Equal(120m, sent.StockValue + received.StockValue);
        Assert.Equal(1200m, sender.StockValue + sent.StockValue);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(int.MinValue)]
    public void RejectsQuantitiesWithoutPositiveMagnitude(int quantity) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => WarehouseValuation.Calculate([Line(1m, quantity)]));

    [Fact]
    public void ReservedUnitsParticipateInCostButRevaluationOnlyTouchesTransferredQuantity()
    {
        var stock = new StoreStock { Quantity = 5, ReservedQuantity = 3, StockValue = 2000m };
        var movement = WarehouseValuation.Withdraw(stock, 2, 460m);
        Assert.Equal(800m, movement.CarryingValue);
        Assert.Equal(920m, movement.TransferValue);
        Assert.Equal(120m, movement.Revaluation);
        Assert.Equal(1200m, stock.StockValue + movement.Revaluation - movement.TransferValue);
        Assert.Equal(2000m, stock.StockValue);
    }

    [Fact]
    public void RevaluationCanReduceTheTransferValue()
    {
        var stock = new StoreStock { Quantity = 2, StockValue = 920m };
        var movement = WarehouseValuation.Withdraw(stock, 1, 400m);
        Assert.Equal(-60m, movement.Revaluation);
        Assert.Equal(460m, stock.StockValue + movement.Revaluation - movement.TransferValue);
    }

    [Fact]
    public void FullWithdrawalTakesResidualValueEvenIfAverageIsRecurring()
    {
        var stock = new StoreStock { Quantity = 3, StockValue = 100m };
        var partial = WarehouseValuation.Withdraw(stock, 1, null);
        Assert.Equal(33.333333m, partial.UnitPrice);
        Assert.Equal(0m, partial.Revaluation);
        stock.Quantity--;
        stock.StockValue -= partial.TransferValue;
        var last = WarehouseValuation.Withdraw(stock, 2, null);
        Assert.Equal(66.666667m, last.TransferValue);
        Assert.Equal(100m, last.TransferValue + partial.TransferValue);
        Assert.Equal(0m, last.Revaluation);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(4)]
    public void CannotWithdrawOutsidePhysicalQuantity(int quantity)
    {
        var stock = new StoreStock { Quantity = 3, ReservedQuantity = 1, StockValue = 100m };
        Assert.Throws<ArgumentOutOfRangeException>(() => WarehouseValuation.Withdraw(stock, quantity, null));
    }

    [Fact]
    public void RejectsUnsupportedVatRatesAndInvalidInputPrecision()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => WarehouseValuation.Calculate([Line(1m, vat: 5m)]));
        Assert.False(WarehousePostingService.ValidUnitPrice(0m, true));
        Assert.False(WarehousePostingService.ValidUnitPrice(0.1234567m, false));
        Assert.True(WarehousePostingService.ValidUnitPrice(0.123456m, false));
        Assert.False(WarehousePostingService.ValidUnitPrice(1000000m, false));
        Assert.True(WarehousePostingService.ValidUnitPrice(1199999.99m, true));
        Assert.False(WarehousePostingService.ValidUnitPrice(1200000m, true));
    }
}
