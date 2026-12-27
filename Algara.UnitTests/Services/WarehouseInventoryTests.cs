using Algara.Data.Models;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Services;

public sealed class WarehouseInventoryTests
{
    private static StoreStock Position() => new()
    {
        N = 8, StoreN = 2, ProductN = 17, VariantN = 99, Quantity = 5, ReservedQuantity = 2,
        StockValue = 350m, RowVersion = [1, 2, 3, 4, 5, 6, 7, 8]
    };

    private static WarehouseLineInput Count(int quantity) => new()
    {
        ProductN = 17, VariantN = 99, Quantity = quantity, Version = Convert.ToBase64String(Position().RowVersion)
    };

    [Fact]
    public void MixedCountHasOneOutgoingDocumentAndSignedDifferences()
    {
        var document = new Document
        {
            DocumentTypeN = DocumentType.Inventory, Direction = DocumentDirection.Outgoing,
            Items =
            [
                new() { ProductN = 9, Quantity = 2, UnitPrice = 30m, StockValue = 60m },
                new() { ProductN = 8, Quantity = -1, UnitPrice = 75m, StockValue = -75m }
            ]
        };
        var amounts = WarehouseValuation.Calculate(document.Items);
        Assert.Equal(135m, amounts.Total);
        Assert.Equal(new[] { 60m, 75m }, amounts.NetByLine);
        Assert.Equal(1, document.Items.Sum(i => i.Quantity));
        Assert.Equal(-15m, document.Items.Sum(i => i.StockValue));
        Assert.False(new WarehouseDocumentPage { Document = document }.IsDelivery);
    }

    [Theory]
    [InlineData(DocumentDirection.Incoming, true)]
    [InlineData(DocumentDirection.Outgoing, false)]
    public void OnlyIncomingReceiptsShowSupplierActions(DocumentDirection direction, bool delivery)
    {
        var document = new Document { DocumentTypeN = DocumentType.Receipt, Direction = direction };
        var page = new WarehouseDocumentPage { Document = document };
        Assert.Equal(delivery, page.IsDelivery);
        document.DocumentTypeN = DocumentType.Credit;
        Assert.False(page.IsDelivery);
        var filter = new WarehouseFilter { Tab = "moves", Direction = direction };
        filter.Normalize(new(2026, 12, 27));
        Assert.Equal(((int)direction).ToString(), filter.Routes(true)["direction"]);
        filter.Tab = "stock";
        filter.Normalize(new(2026, 12, 27));
        Assert.DoesNotContain("direction", filter.Routes().Keys);
    }

    [Fact]
    public void CountAcceptsMoreThanOneSqlBatchAndDistinguishesVariants()
    {
        var lines = Enumerable.Range(1, 1200).Select(n => new WarehouseLineInput { ProductN = n, Quantity = n }).ToList();
        lines.Add(Count(1));
        lines.Add(new WarehouseLineInput { ProductN = 17, VariantN = 100, Quantity = 1 });
        Assert.Null(WarehousePostingService.ValidateInventoryRows(lines));
        lines.Add(Count(2));
        Assert.NotNull(WarehousePostingService.ValidateInventoryRows(lines));
    }

    [Fact]
    public void CountRejectsRepeatedPlainProductRegardlessOfCountOrPrice()
    {
        Assert.NotNull(WarehousePostingService.ValidateInventoryRows([
            new() { ProductN = 2, Quantity = 0 },
            new() { ProductN = 2, Quantity = 1, UnitPrice = 42m }
        ]));
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(10_000, true)]
    [InlineData(1_000_000, true)]
    [InlineData(1_000_001, false)]
    public void AcceptsOnlyPhysicalCountsInSupportedRange(int quantity, bool valid)
        => Assert.Equal(valid, WarehousePostingService.ValidateInventoryRows([Count(quantity)]) == null);

    [Fact]
    public void CountsRejectUnrelatedSalesOrOrderFields()
    {
        Assert.NotNull(WarehousePostingService.ValidateInventoryRows([]));
        var lines = new WarehouseLineInput[]
        {
            new() { ProductN = 1, Discount = 10 },
            new() { ProductN = 1, OrderItemN = 5 },
            new() { ProductN = 1, UnitPriceIncludesVat = true },
            new() { ProductN = 1, UnitPrice = -1m },
            new() { ProductN = 1, VariantN = 0 },
            new() { ProductN = 0 }
        };
        Assert.All(lines, line => Assert.NotNull(WarehousePostingService.ValidateInventoryRows([line])));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(5, true)]
    [InlineData(8, true)]
    public void PhysicalCountCannotConsumeReservedUnits(int counted, bool valid)
        => Assert.Equal(valid, WarehousePostingService.ValidateInventoryPosition(2, Count(counted), Position(), 2) == null);

    [Fact]
    public void UnchangedRowStillChecksBalanceAndExactStoreProductVariantVersion()
    {
        var line = Count(5);
        var stock = Position();
        Assert.Null(WarehousePostingService.ValidateInventoryPosition(2, line, stock, 2));
        Assert.NotNull(WarehousePostingService.ValidateInventoryPosition(2, line, stock, 1));
        Assert.NotNull(WarehousePostingService.ValidateInventoryPosition(3, line, stock, 2));
        line.VariantN = null;
        Assert.NotNull(WarehousePostingService.ValidateInventoryPosition(2, line, stock, 2));
        line.VariantN = 99;
        line.ProductN++;
        Assert.NotNull(WarehousePostingService.ValidateInventoryPosition(2, line, stock, 2));
        line.ProductN--;
        line.Version = null;
        Assert.NotNull(WarehousePostingService.ValidateInventoryPosition(2, line, stock, 2));
        line.Version = "stale";
        Assert.NotNull(WarehousePostingService.ValidateInventoryPosition(2, line, stock, 2));
    }

    [Fact]
    public void ARowLoadedInOneStoreCannotBecomeAnOpeningCountAtAnother()
    {
        var line = Count(3);
        line.UnitPrice = 42m;
        Assert.NotNull(WarehousePostingService.ValidateInventoryPosition(3, line, null, 0));
        line.Version = null;
        Assert.Null(WarehousePostingService.ValidateInventoryPosition(3, line, null, 0));
    }

    [Fact]
    public void IncreasingAnEmptyPositionNeedsACostWhileZeroCountIsUnchanged()
    {
        var line = Count(0);
        var empty = Position();
        empty.Quantity = empty.ReservedQuantity = 0;
        empty.StockValue = 0m;
        Assert.Null(WarehousePostingService.ValidateInventoryPosition(2, line, empty, 0));
        line.Quantity = 5;
        Assert.NotNull(WarehousePostingService.ValidateInventoryPosition(2, line, empty, 0));
        line.UnitPrice = 50m;
        Assert.Null(WarehousePostingService.ValidateInventoryPosition(2, line, empty, 0));
        line.Version = null;
        line.UnitPrice = null;
        Assert.NotNull(WarehousePostingService.ValidateInventoryPosition(2, line, null, 0));
        line.Quantity = 0;
        Assert.Null(WarehousePostingService.ValidateInventoryPosition(2, line, null, 0));
    }
}
