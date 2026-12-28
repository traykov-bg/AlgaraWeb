using Algara.Identity.Authorization;
using Algara.Web.Services.CatalogTransfer;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Services;

public sealed class InventoryExcelServiceTests
{
    private static readonly InventoryExcelPosition Red = new("A", "A-R", "Стол · Червен", 5, 2, 1, 21, "v1");
    private static readonly InventoryExcelPosition Blue = new("A", "A-B", "Стол · Син", 6, 0, 1, 22, "v2");
    private static readonly InventoryExcelPosition Plain = new("B", "B", "Маса", 3, 0, 2, null, "v3");
    private static readonly InventoryExcelPosition Empty = new("C", "C", "Плот", 0, 0, 3, null, "v4");
    private static readonly InventoryExcelPosition New = new("D", "D", "Крак", 0, 0, 4, null, null);
    private static readonly InventoryExcelSnapshot Stock =
        InventoryExcelService.Snapshot(11, 12, "Магазин", [Red, Blue, Plain, Empty, New]);

    [Fact]
    public void GalleryChangesAreForDisplayOnlyAndDoNotInvalidateACount()
    {
        var withImage = InventoryExcelService.Snapshot(11, 12, "Магазин",
            [Red with { ImageUrl = "/test.jpg" }, Blue, Plain, Empty, New]);
        Assert.Equal(Stock.Version, withImage.Version);
        var review = InventoryExcelService.Review(withImage, [new(4, "A", "A-R", "4")], new Dictionary<int, string>(), false);
        Assert.Equal("/test.jpg", Assert.Single(review.Lines).ImageUrl);
        Assert.True(review.CanPost);
    }

    private static InventoryExcelReview Review(params InventoryExcelEntry[] entries) =>
        InventoryExcelService.Review(Stock, entries, new Dictionary<int, string>(), false);

    [Fact]
    public void OneCountContainsPhysicalQuantitiesIncludingReservationsAndKeepsMatchesButSkipsBlanks()
    {
        var review = Review(new(4, "A", "A-R", "2"), new(5, "A", "A-B", "7"),
            new(6, "B", "B", "3"), new(7, "C", "C", "0"), new(8, "D", "D", " "));
        Assert.True(review.CanPost);
        Assert.Equal(new int?[] { -3, 1, 0, 0, null }, review.Lines.Select(x => x.Difference));
        Assert.Equal(new[] { 2, 7, 3, 0 }, review.Inputs.Select(x => x.Quantity));
        Assert.Equal(new[] { "v1", "v2", "v3", "v4" }, review.Inputs.Select(x => x.Version));
        Assert.Equal(new int?[] { 21, 22, null, null }, review.Inputs.Select(x => x.VariantN));
        Assert.All(review.Inputs, x => Assert.Null(x.UnitPrice));
        Assert.Null(WarehousePostingService.ValidateInventoryRows(review.Inputs));
    }

    [Fact]
    public void ZeroCountsTheWholeShortageAndBlankDoesNotEnterTheDocument()
    {
        var result = Review(new(4, "A", "A-R", ""), new(7, "B", "B", "0"));
        Assert.Null(result.Lines[0].Counted);
        Assert.Equal(-3, result.Lines[1].Difference);
        var input = Assert.Single(result.Inputs);
        Assert.Equal(0, input.Quantity);
        Assert.Equal(Plain.ProductN, input.ProductN);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("5")]
    public void NothingToPostGroupsDoNotProduceAnyInputs(string count)
    {
        var review = Review(new InventoryExcelEntry(4, "A", "A-R", count));
        Assert.Null(Assert.Single(review.Lines).Error);
        Assert.False(review.CanPost);
        Assert.Empty(review.Inputs);
        Assert.False(Review().CanPost);
    }

    [Theory]
    [InlineData("A", "A-R", "1")]
    [InlineData("A", "A-R", "0")]
    [InlineData("A", "A-R", "-1")]
    [InlineData("A", "A-R", "1.5")]
    [InlineData("A", "A-R", "5,0")]
    [InlineData("A", "A-R", "6e1")]
    [InlineData("A", "A-R", "1000001")]
    [InlineData("A", "A-R", "9999999999999999")]
    [InlineData("A", "A", "4")]
    [InlineData("A", "X", "")]
    [InlineData("Y", "A-R", "4")]
    [InlineData("B", "A-R", "5")]
    public void InvalidOrUnmappedRowStopsAllChanges(string code, string sku, string count)
    {
        var result = Review(new(4, "B", "B", "8"), new(10, code, sku, count));
        Assert.Null(result.Lines[0].Error);
        Assert.NotNull(result.Lines[1].Error);
        Assert.Equal(10, result.Lines[1].Row);
        Assert.False(result.CanPost);
        Assert.Empty(result.Inputs);
    }

    [Fact]
    public void DuplicateCodeOrSheetRowCannotBypassValidationByBeingBlankOrChangingCase()
    {
        var repeats = Review(new(4, "A", " A-r ", "8"), new(5, "a", "A-R", ""));
        var sameRow = Review(new(8, "A", "A-R", "4"), new(8, "B", "B", "0"));
        foreach (var review in new[] { repeats, sameRow })
        {
            Assert.False(review.CanPost);
            Assert.All(review.Lines, line => Assert.NotNull(line.Error));
        }
    }

    [Fact]
    public void EmptyAndNewPositionsNeedExplicitNetCostByExcelRowAndCannotSeeOtherValuations()
    {
        InventoryExcelEntry[] entries = [new(18, "C", "C", "3"), new(25, "D", "D", "1000000"), new(27, "B", "B", "9")];
        var costs = new Dictionary<int, string> { [18] = "12,345678", [25] = "0.01", [27] = "80.00" };
        var blocked = InventoryExcelService.Review(Stock, entries, costs, false);
        Assert.False(blocked.CanPost);
        Assert.All(blocked.Lines, x => Assert.Empty(x.Cost));
        Assert.All(blocked.Lines.Take(2), x => Assert.NotNull(x.Error));
        var review = InventoryExcelService.Review(Stock, entries, costs, true);
        Assert.True(review.CanPost);
        Assert.Equal(new[] { true, true, false }, review.Lines.Select(l => l.NeedsCost));
        Assert.Equal(new decimal?[] { 12.345678m, .01m, 80m }, review.Inputs.Select(x => x.UnitPrice));
        Assert.Equal("v4", review.Inputs[0].Version);
        Assert.Null(review.Inputs[1].Version);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("0.009")]
    [InlineData("-21")]
    [InlineData("1,0000001")]
    [InlineData("999999.991")]
    [InlineData("5,12.34")]
    [InlineData("10.")]
    public void InvalidCostNeverPostsNewStock(string price)
    {
        var result = InventoryExcelService.Review(Stock, [new(5, "D", "D", "3")],
            new Dictionary<int, string> { [5] = price }, true);
        Assert.True(Assert.Single(result.Lines).NeedsCost);
        Assert.NotNull(result.Lines[0].Error);
        Assert.False(result.CanPost);
    }

    [Fact]
    public void FullSheetVersionIgnoresQueryOrderButChangesWithScopeCodesOrBalances()
    {
        var same = InventoryExcelService.Snapshot(11, 12, "Магазин", Stock.Rows.Reverse());
        Assert.Equal(Stock.Version, same.Version);
        Assert.Equal(new[] { "A-B", "A-R", "B", "C", "D" }, same.Rows.Select(x => x.Sku));
        Assert.NotEqual(Stock.Version, InventoryExcelService.Snapshot(11, 13, "Магазин", same.Rows).Version);
        Assert.NotEqual(Stock.Version, InventoryExcelService.Snapshot(22, 12, "Магазин", same.Rows).Version);
        Assert.NotEqual(Stock.Version, InventoryExcelService.Snapshot(11, 12, "Магазин", same.Rows.Skip(1)).Version);
        foreach (var changed in new[]
                 {
                     Red with { Quantity = 7 }, Red with { Reserved = 1 }, Red with { StockVersion = "later" },
                     Red with { Sku = "OTHER" }, Red with { Name = "Стол · Бордо" }, Red with { VariantN = 51 }
                 })
        {
            var rows = Stock.Rows.Select(x => x == Red ? changed : x);
            Assert.NotEqual(Stock.Version, InventoryExcelService.Snapshot(11, 12, "Магазин", rows).Version);
        }
    }

    private static WarehouseInput Form() => new()
    {
        StoreN = Stock.StoreN, CompanyN = Stock.CompanyN, SubmissionId = Guid.NewGuid(), Operation = "inventory",
        Note = "Преброяване", Lines = Review(new(4, "A", "A-R", "4"), new(5, "A", "A-B", "6")).Inputs
    };

    [Fact]
    public void LockedCheckRequiresCurrentWarehouseExactPositionAndUnchangedMatch()
    {
        var form = Form();
        bool Accepts() => WarehousePostingService.MatchesExcelSnapshot(form, Stock.Version, Stock);
        Assert.True(Accepts());
        Assert.False(WarehousePostingService.MatchesExcelSnapshot(form, Stock.Version, null));
        Assert.False(WarehousePostingService.MatchesExcelSnapshot(form, "changed", Stock));
        form.StoreN++;
        Assert.False(Accepts());
        form.StoreN--;
        form.CompanyN++;
        Assert.False(Accepts());
        form.CompanyN--;
        form.Lines[1].Version = "old";
        Assert.False(Accepts());
        form.Lines[1].Version = Blue.StockVersion;
        form.Lines[1].VariantN = 888;
        Assert.False(Accepts());
        form.Lines[1].VariantN = Blue.VariantN;
        form.Lines[0].UnitPrice = 120m;
        Assert.False(Accepts());
    }

    [Fact]
    public void SameReplayKeepsIdentityButDifferentSourceVersionReasonsAndCountsDoNot()
    {
        var form = Form();
        var key = WarehousePostingService.StockRequest(form, Stock.Version);
        Assert.Equal(key, WarehousePostingService.StockRequest(form, Stock.Version));
        Assert.NotEqual(key, WarehousePostingService.StockRequest(form, null));
        Assert.NotEqual(key, WarehousePostingService.StockRequest(form, "other"));
        form.Note = "Друга причина";
        Assert.NotEqual(key, WarehousePostingService.StockRequest(form, Stock.Version));
        form.Note = "Преброяване";
        form.Lines[0].Quantity++;
        Assert.NotEqual(key, WarehousePostingService.StockRequest(form, Stock.Version));
    }

    [Fact]
    public void TransactionRequiresInventoryAndImportAndOnlyPermitsPricesWithCostRight()
    {
        var form = Form();
        var rights = WarehousePostingService.InventoryExcelPermissions(form);
        Assert.Contains(PermissionCatalog.Warehouse.View, rights);
        Assert.Contains(PermissionCatalog.Warehouse.Inventory, rights);
        Assert.Contains(PermissionCatalog.Products.Import, rights);
        Assert.DoesNotContain(PermissionCatalog.Prices.Cost, rights);
        var line = new WarehouseLineInput { ProductN = New.ProductN, Quantity = 3 };
        form.Lines.Add(line);
        Assert.False(WarehousePostingService.MatchesExcelSnapshot(form, Stock.Version, Stock));
        line.UnitPrice = 9m;
        Assert.True(WarehousePostingService.MatchesExcelSnapshot(form, Stock.Version, Stock));
        Assert.Contains(PermissionCatalog.Prices.Cost, WarehousePostingService.InventoryExcelPermissions(form));
    }

    [Fact]
    public void OnlyManualCountsAreAllowedBeforeActivationAndActivationInvalidatesTheReview()
    {
        var before = InventoryExcelService.Snapshot(Stock.CompanyN, Stock.StoreN, Stock.StoreName, Stock.Rows, active: false);
        Assert.False(before.Active);
        Assert.True(Stock.Active);
        Assert.NotEqual(Stock.Version, before.Version);
        InventoryExcelEntry[] entries = [new(1, "A", "A-R", "4")];
        var manual = InventoryExcelService.Review(before, entries, new Dictionary<int, string>(), false, fromExcel: false);
        Assert.True(manual.CanPost);
        Assert.False(InventoryExcelService.Review(before, entries, new Dictionary<int, string>(), false).CanPost);

        var form = Form();
        form.Lines = manual.Inputs;
        Assert.True(WarehousePostingService.MatchesExcelSnapshot(form, before.Version, before, fromExcel: false));
        Assert.False(WarehousePostingService.MatchesExcelSnapshot(form, before.Version, before));
        Assert.False(WarehousePostingService.MatchesExcelSnapshot(form, before.Version, Stock, fromExcel: false));
        var rights = WarehousePostingService.InventoryExcelPermissions(form, fromExcel: false);
        Assert.Equal(WarehousePostingService.StockPermissions(form), rights);
        Assert.Contains(PermissionCatalog.Warehouse.Inventory, rights);
        Assert.Contains(PermissionCatalog.Warehouse.View, rights);
        Assert.DoesNotContain(PermissionCatalog.Products.Import, rights);
        Assert.DoesNotContain(PermissionCatalog.Prices.Cost, rights);
    }

    [Fact]
    public void StoreHistoryIncludesArchivedSoldOutArticlesButNotArchivedArticlesFromElsewhere()
    {
        var historical = Empty with { Moved = true, InCatalogue = false, ImageUrl = "/archived.png" };
        var active = Red with { Moved = true };
        var elsewhere = Blue with { Moved = false, InCatalogue = false };
        var snapshot = InventoryExcelService.Snapshot(11, 12, "Магазин", [active, elsewhere, historical, New]);
        Assert.Equal(new[] { active, historical }, snapshot.Rows.Where(x => x.Moved));
        Assert.Equal(new[] { active, New }, snapshot.Rows.Where(x => x.InCatalogue));
        var review = InventoryExcelService.Review(snapshot, [new(1, "C", "C", "1"), new(2, "D", "D", "2")],
            new Dictionary<int, string> { [1] = "25", [2] = "50" }, true, fromExcel: false);
        Assert.True(review.CanPost);
        Assert.Equal("/archived.png", review.Lines[0].ImageUrl);
        Assert.Equal(Empty.StockVersion, review.Inputs[0].Version);
        Assert.Null(review.Inputs[1].Version);
        Assert.NotEqual(snapshot.Version, InventoryExcelService.Snapshot(11, 12, "Магазин", [Red, historical, New]).Version);
        Assert.NotEqual(snapshot.Version, InventoryExcelService.Snapshot(11, 12, "Магазин",
            [active, historical with { InCatalogue = true }, New]).Version);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExistingStockSurplusCanUseAverageOrAnExplicitAuthorizedNetCost(bool fromExcel)
    {
        InventoryExcelReview Surplus(string price, bool canPrice) =>
            InventoryExcelService.Review(Stock, [new(4, "A", "A-R", "7")],
                new Dictionary<int, string> { [4] = price }, canPrice, fromExcel);
        var average = Surplus(" ", false);
        Assert.False(Assert.Single(average.Lines).NeedsCost);
        Assert.Null(Assert.Single(average.Inputs).UnitPrice);
        var priced = Surplus(" 22,57 ", true);
        Assert.Equal("22,57", Assert.Single(priced.Lines).Cost);
        Assert.False(priced.Lines[0].NeedsCost);
        Assert.Equal(22.57m, Assert.Single(priced.Inputs).UnitPrice);
        var invalid = Surplus("1,1234567", true);
        Assert.False(invalid.CanPost);
        Assert.NotNull(Assert.Single(invalid.Lines).Error);
        var denied = Surplus("25", false);
        Assert.False(denied.CanPost);
        Assert.Empty(Assert.Single(denied.Lines).Cost);

        var form = Form();
        form.Lines = priced.Inputs;
        Assert.Contains(PermissionCatalog.Prices.Cost, WarehousePostingService.InventoryExcelPermissions(form, fromExcel));
        Assert.True(WarehousePostingService.MatchesExcelSnapshot(form, Stock.Version, Stock, fromExcel));
        form.Lines[0].Quantity = Red.Quantity;
        Assert.False(WarehousePostingService.MatchesExcelSnapshot(form, Stock.Version, Stock, fromExcel));
        form.Lines[0].Quantity--;
        Assert.False(WarehousePostingService.MatchesExcelSnapshot(form, Stock.Version, Stock, fromExcel));
    }

    [Fact]
    public void ACombinedCountCanExceedOneWorkbooksLimitsAndReplaysRemainSourceSpecific()
    {
        var count = Math.Max(InventoryWorkbook.MaxRows, CatalogWorkbook.MaxProducts) + 1;
        var rows = Enumerable.Range(1, count).Select(i => Plain with { ProductN = i, Code = $"B{i}", Sku = $"B{i}" });
        var snapshot = InventoryExcelService.Snapshot(11, 12, "Магазин", rows);
        var entries = snapshot.Rows.Select(r => new InventoryExcelEntry(r.ProductN, r.Code, r.Sku, "4")).ToArray();
        var form = Form();
        form.Lines = InventoryExcelService.Review(snapshot, entries, new Dictionary<int, string>(), false).Inputs;
        Assert.Equal(count, form.Lines.Count);
        Assert.Null(WarehousePostingService.ValidateInventoryRows(form.Lines));
        Assert.True(WarehousePostingService.MatchesExcelSnapshot(form, snapshot.Version, snapshot, fromExcel: false));
        Assert.True(WarehousePostingService.MatchesExcelSnapshot(form, snapshot.Version, snapshot));
        var manual = WarehousePostingService.StockRequest(form, snapshot.Version, fromExcel: false);
        Assert.Equal(manual, WarehousePostingService.StockRequest(form, snapshot.Version, fromExcel: false));
        Assert.NotEqual(manual, WarehousePostingService.StockRequest(form, snapshot.Version));
        Assert.NotEqual(manual, WarehousePostingService.StockRequest(form, null));
    }
}
