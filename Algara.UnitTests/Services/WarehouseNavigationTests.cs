using Algara.Web.ViewModels.Admin;
using System.Text.Json;

namespace Algara.UnitTests.Services;

public sealed class WarehouseNavigationTests
{
    [Theory]
    [InlineData("stock", "opening")]
    [InlineData("moves", "inventory")]
    [InlineData("outgoing", "scrap")]
    [InlineData("debts", "delivery")]
    [InlineData("deliveries", "transfer")]
    [InlineData("reconcile", "production")]
    public void OperationDoesNotReplaceCurrentList(string tab, string operation)
    {
        var filter = new WarehouseFilter
        {
            Tab = tab, Operation = operation, StoreN = 2, PageSize = 50, Page = 4,
            From = new DateOnly(2026, 12, 1), Q = "  търсене  ", SelectedStoreN = 3
        };
        filter.Normalize(new(2026, 12, 21));
        var values = filter.Routes();
        Assert.Equal(tab, values["tab"]);
        Assert.Equal("4", values["page"]);
        Assert.Equal("50", values["pageSize"]);
        Assert.Equal("2026-12-01", values["from"]);
        Assert.Equal("търсене", values["q"]);
        Assert.Equal("2", values["storeN"]);
        Assert.DoesNotContain("operation", values.Keys);
        Assert.DoesNotContain("selectedStoreN", values.Keys);
    }

    [Fact]
    public void ReconciliationUsesItsOwnControllerAndPageSizeOnReturn()
    {
        var filter = new WarehouseFilter { Tab = "reconcile", PageSize = 10, OrderN = 13, ProductN = 6, VariantN = 8 };
        filter.Normalize(new(2026, 12, 21));
        var values = filter.Routes(true);
        Assert.Equal("AdminWarehouseReconciliation", filter.ListController);
        Assert.Equal("10", values["size"]);
        Assert.DoesNotContain("tab", values.Keys);
        Assert.DoesNotContain("pageSize", values.Keys);
        Assert.Equal("13", values["orderN"]);
        Assert.Equal("6", values["productN"]);
        Assert.Equal("8", values["variantN"]);
    }

    [Fact]
    public void ProductIsAFilterOnMovementsAndAPreselectionOnStock()
    {
        var filter = new WarehouseFilter { ProductN = 12, VariantN = 15 };
        Assert.DoesNotContain("productN", filter.Routes().Keys);
        Assert.DoesNotContain("variantN", filter.Routes().Keys);
        filter.Tab = "moves";
        Assert.Equal("12", filter.Routes()["productN"]);
        Assert.Equal("15", filter.Routes()["variantN"]);
    }

    [Fact]
    public void MissingCountCannotBeInterpretedAsZeroStock()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<WarehouseLineInput>(
            """{"productN":42}""", JsonSerializerOptions.Web));
        var line = JsonSerializer.Deserialize<WarehouseLineInput>(
            """{"productN":42,"quantity":0}""", JsonSerializerOptions.Web);
        Assert.Equal(0, line!.Quantity);
    }
}
