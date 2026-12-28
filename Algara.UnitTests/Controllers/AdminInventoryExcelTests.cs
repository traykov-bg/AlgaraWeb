using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Controllers;
using Algara.Web.Services.CatalogTransfer;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Primitives;
using System.Reflection;

namespace Algara.UnitTests.Controllers;

public sealed class AdminInventoryExcelTests
{
    private static readonly InventoryExcelEntry[] Rows = [new(4, "A", "A-R", "5"), new(7, "B", "B", "2")];

    [Fact]
    public void EditsKeepTrustedCodesAndDistinguishEmptyZeroAndExcluded()
    {
        var edited = AdminInventoryExcelController.ReadEdits(Rows, new FormCollection(new()
        {
            ["count-4"] = " 0 ", ["count-7"] = "", ["sku-4"] = "B", ["qty-4"] = "200",
            ["cost-4"] = " 2,35 ", ["count-500"] = "999"
        }));
        Assert.NotNull(edited);
        Assert.Equal([Rows[0] with { Count = "0" }, Rows[1] with { Count = "" }], edited.Value.Rows);
        Assert.Equal("2,35", edited.Value.Costs[4]);
        var without = AdminInventoryExcelController.ReadEdits(Rows, new FormCollection(new()
        {
            ["count-4"] = "9", ["exclude-7"] = "true", ["cost-7"] = "33"
        }));
        Assert.NotNull(without);
        Assert.Equal(Rows[0] with { Count = "9" }, Assert.Single(without.Value.Rows));
        Assert.Empty(without.Value.Costs);
    }

    [Fact]
    public void TruncatedAmbiguousAndOversizedInputsCannotSilentlySkipAPosition()
    {
        var fields = new Dictionary<string, StringValues> { ["count-4"] = "2" };
        Assert.Null(AdminInventoryExcelController.ReadEdits(Rows, new FormCollection(fields)));
        fields.Add("count-7", "4");
        foreach (var key in new[] { "count-7", "cost-7", "exclude-7" })
        {
            var form = new FormCollection(new(fields) { [key] = new StringValues(new[] { "true", "3" }) });
            Assert.Null(AdminInventoryExcelController.ReadEdits(Rows, form));
            form = new FormCollection(new(fields) { [key] = new string('1', 129) });
            Assert.Null(AdminInventoryExcelController.ReadEdits(Rows, form));
        }
    }

    [Fact]
    public void InventoryRightsAndProductTransferRightsAreBothRequired()
    {
        var controller = typeof(AdminInventoryExcelController);
        Assert.Equal([PermissionCatalog.Warehouse.View, PermissionCatalog.Warehouse.Inventory],
            controller.GetCustomAttribute<RequirePermissionAttribute>()!.Permissions);
        Assert.Equal([PermissionCatalog.Products.Export],
            controller.GetMethod("TemplateFile")!.GetCustomAttribute<RequirePermissionAttribute>()!.Permissions);
        foreach (var name in new[] { "Upload", "Add", "Review", "Edit", "Confirm" })
        {
            var method = controller.GetMethod(name)!;
            Assert.NotNull(method.GetCustomAttribute<HttpPostAttribute>());
            Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
            if (name == "Upload")
                Assert.Equal([PermissionCatalog.Products.Import], method.GetCustomAttribute<RequirePermissionAttribute>()!.Permissions);
            else
                Assert.Null(method.GetCustomAttribute<RequirePermissionAttribute>());
        }
    }
}
