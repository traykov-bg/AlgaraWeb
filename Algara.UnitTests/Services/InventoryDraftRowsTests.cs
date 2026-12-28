using Algara.Web.Services.CatalogTransfer;
using Algara.Web.Services.Warehouse;

namespace Algara.UnitTests.Services;

public sealed class InventoryDraftRowsTests
{
    private static readonly InventoryExcelSnapshot Store = new(1, 5, "Склад", "v",
        [new("A", "A-R", "Червен", 4, 1, 1, 3, "v1", Moved: true),
         new("A", "A-B", "Син", 0, 0, 1, 4, null),
         new("B", "B", "Архив", 0, 0, 2, null, "v2", Moved: true, InCatalogue: false)]);
    private static readonly InventoryExcelEntry Counted = new(10000, "A", "A-R", "6");

    [Fact]
    public void MovementListIncludesArchivedZeroAndKeepsManualCountsOnRepeatedLoads()
    {
        var all = InventoryDraftRows.Select(Store, [Counted], "moved", out _)!;
        Assert.Equal(Counted, all[0]);
        Assert.Equal(new InventoryExcelEntry(10001, "B", "B", ""), all[1]);
        var repeated = InventoryDraftRows.Select(Store, all, "moved", out _)!;
        Assert.Equal(all.ToArray(), repeated.ToArray());
        var combined = InventoryDraftRows.Select(Store, repeated, "1:4", out _)!;
        Assert.Equal(new InventoryExcelEntry(10002, "A", "A-B", ""), combined[2]);
        Assert.Equal(2, InventoryDraftRows.Select(Store, combined, "remove:10000", out _)!.Count);
        Assert.Null(InventoryDraftRows.Select(Store, [], "2:0", out _));
        Assert.Null(InventoryDraftRows.Select(Store, [], "1:5", out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData("6")]
    public void BlankOrMatchingFilePreservesCountAndMovesPriceToTheWorkbookRow(string count)
    {
        var merged = InventoryDraftRows.Merge([Counted], new Dictionary<int, string> { [10000] = "12,30" },
            [new(4, "A", "A-R", count)]);
        Assert.Equal(Counted with { Row = 4 }, Assert.Single(merged.Rows));
        Assert.Equal("12,30", Assert.Single(merged.Costs).Value);
        Assert.True(merged.Costs.ContainsKey(4));
    }

    [Fact]
    public void TwoDifferentCountsRequireExplicitResolutionEvenWhenOneIsZero()
    {
        var merged = InventoryDraftRows.Merge([Counted], null, [new(4, "A", "A-R", "0")]);
        Assert.Equal(["0", "6"], merged.Rows.Select(r => r.Count));
        var review = InventoryExcelService.Review(Store, merged.Rows, merged.Costs, false);
        Assert.False(review.CanPost);
        Assert.All(review.Lines, line => Assert.True(line.Duplicate));
    }

    [Fact]
    public void ConflictingImportKeepsTheManualPriceUntilTheOperatorChooses()
    {
        var merged = InventoryDraftRows.Merge([Counted], new Dictionary<int, string> { [10000] = "7,35" },
            [new(4, "A", "A-R", "9")]);
        var review = InventoryExcelService.Review(Store, merged.Rows, merged.Costs, true);
        Assert.False(review.CanPost);
        Assert.Equal("7,35", review.Lines.Single(l => l.Row == 10000).Cost);
        var kept = InventoryDraftRows.Select(Store, merged.Rows, "remove:4", out _)!;
        var final = InventoryExcelService.Review(Store, kept, merged.Costs, true);
        Assert.Equal(7.35m, Assert.Single(final.Inputs).UnitPrice);
    }

    [Fact]
    public void MultipleFilesRetainPreviousEntriesAndNeverOverwritePricesByRowNumber()
    {
        var merged = InventoryDraftRows.Merge([Counted with { Row = 4 }],
            new Dictionary<int, string> { [4] = "15" }, [new(4, "A", "A-B", "2")]);
        Assert.Equal(2, merged.Rows.Count);
        Assert.Equal(Counted, merged.Rows[1]);
        Assert.Equal("15", merged.Costs[Counted.Row]);
        Assert.False(merged.Costs.ContainsKey(4));
    }
}
