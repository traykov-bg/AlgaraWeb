using System.Reflection;
using Algara.Web.Controllers;
using Algara.Data.Models;
using Algara.Web.Services.CatalogTransfer;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Controllers;

public sealed class CatalogTransferDiffTests
{
    [Fact]
    public void ReadablePreviewKeepsLiteralNumberSignsInCatalogNames()
    {
        var lookup = new CatalogLookups([], [], [new CatalogColor { N = 4, Name = "Синьо №1", FabricN = 9 }],
            [new Fabric { N = 9, Name = "дамаска №2" }]);
        var change = new CatalogTransferChange("Варианти, ред 2", "Стол", "Варианти / цвят №4 / Доплащане (€)", "10", "15");
        var method = typeof(AdminController).GetMethod("CatalogReadableChange", BindingFlags.Static | BindingFlags.NonPublic)!;
        var actual = Assert.IsType<CatalogTransferChange>(method.Invoke(null, [change, lookup]));
        Assert.Equal("Варианти / дамаска №2 / Синьо №1 / Доплащане (€)", actual.Field);
    }

    [Fact]
    public void NewVariantSortedBeforeExistingVariantsDoesNotReportExistingRowsAsReplaced()
    {
        const string before = """{"Variants":[{"N":20,"CatalogColorN":4,"Sku":"BLUE","Surcharge":0},{"N":21,"CatalogColorN":5,"Sku":"RED","Surcharge":10}]}""";
        const string after = """{"Variants":[{"N":0,"CatalogColorN":6,"Sku":"GREEN","Surcharge":15},{"N":20,"CatalogColorN":4,"Sku":"BLUE","Surcharge":0},{"N":21,"CatalogColorN":5,"Sku":"RED","Surcharge":10}]}""";
        var changes = Diff(before, after);
        Assert.NotEmpty(changes);
        Assert.All(changes, c => Assert.Contains("цвят №6", c.Field));
        Assert.All(changes, c => Assert.Equal("—", c.Before));
        Assert.Contains(changes, c => c.After == "GREEN");
        Assert.DoesNotContain(changes, c => c.Before is "BLUE" or "RED" || c.After is "BLUE" or "RED");
    }

    [Fact]
    public void ReorderingExistingVariantAndFabricRowsProducesNoChanges()
    {
        const string before = """{"Variants":[{"N":20,"CatalogColorN":4,"Sku":"BLUE"},{"N":21,"CatalogColorN":5,"Sku":"RED"}],"Fabrics":[{"FabricN":3,"Surcharge":0},{"FabricN":9,"Surcharge":30}]}""";
        const string after = """{"Variants":[{"N":21,"CatalogColorN":5,"Sku":"RED"},{"N":20,"CatalogColorN":4,"Sku":"BLUE"}],"Fabrics":[{"FabricN":9,"Surcharge":30},{"FabricN":3,"Surcharge":0}]}""";
        Assert.Empty(Diff(before, after));
    }

    [Fact]
    public void EditedSurchargeAfterReorderIdentifiesActualFabricAndOldValue()
    {
        const string before = """{"Fabrics":[{"FabricN":3,"Surcharge":0},{"FabricN":9,"Surcharge":30}]}""";
        const string after = """{"Fabrics":[{"FabricN":9,"Surcharge":35},{"FabricN":3,"Surcharge":0}]}""";
        var change = Assert.Single(Diff(before, after));
        Assert.Contains("дамаска №9", change.Field);
        Assert.Equal("30", change.Before);
        Assert.Equal("35", change.After);
    }

    private static List<CatalogTransferChange> Diff(string before, string after)
    {
        var changes = new List<CatalogTransferChange>();
        var method = typeof(AdminController).GetMethod("CatalogDiff", BindingFlags.Static | BindingFlags.NonPublic)!;
        method.Invoke(null, ["Products, ред 2", "Chair", before, after, changes]);
        return changes;
    }
}
