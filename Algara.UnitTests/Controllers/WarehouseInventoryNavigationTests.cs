using Algara.Identity.Authorization;
using Algara.Web.Controllers;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Moq;

namespace Algara.UnitTests.Controllers;

public sealed class WarehouseInventoryNavigationTests
{
    [Theory]
    [InlineData("stock", "AdminWarehouse")]
    [InlineData("moves", "AdminWarehouse")]
    [InlineData("reconcile", "AdminWarehouseReconciliation")]
    public async Task LegacyLinkKeepsTheListSeparateFromTheSelectedStockRow(string tab, string listController)
    {
        using var identity = new StaffAccessTestContext();
        UrlActionContext? origin = null;
        var controller = Controller(identity, action => origin = action);
        var result = await controller.Index(new WarehouseFilter
        {
            Tab = tab, Operation = "inventory", Q = "  стол  ", Page = 3, PageSize = 10,
            StoreN = 2, SelectedStoreN = 8, ProductN = 41, VariantN = 9
        }, default);
        var target = Inventory(result);
        Assert.Equal(tab == "stock" ? 8 : 2, target["storeN"]);
        Assert.Equal(tab == "stock" ? 41 : (int?)null, target["productN"]);
        Assert.Equal(tab == "stock" ? 9 : (int?)null, target["variantN"]);
        Assert.Equal("/previous-list", target["returnUrl"]);
        Assert.DoesNotContain("excel", target.Keys);
        Assert.DoesNotContain("q", target.Keys);
        Assert.NotNull(origin);
        Assert.Equal(listController, origin.Controller);
        Assert.Equal("Index", origin.Action);
        Assert.Null(origin.Protocol);
        Assert.Null(origin.Host);
        var list = new RouteValueDictionary(origin.Values);
        Assert.Equal("стол", list["q"]);
        Assert.Equal("3", list["page"]);
        Assert.Equal("10", list[tab == "reconcile" ? "size" : "pageSize"]);
        Assert.Equal("2", list["storeN"]);
        Assert.Equal(tab == "stock" ? null : "41", list["productN"]);
        Assert.Equal(tab == "stock" ? null : "9", list["variantN"]);
        Assert.DoesNotContain("operation", list.Keys);
        Assert.DoesNotContain("selectedStoreN", list.Keys);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OldCountFormsAlwaysRequireNewReviewEvenWithManualCountingRights(bool json)
    {
        using var identity = new StaffAccessTestContext(StaffRoles.CatalogEditor, ["Warehouse.View", "Warehouse.Inventory"]);
        var controller = Controller(identity);
        var input = new WarehouseInput { Operation = "inventory", CompanyN = 3, StoreN = 8, Note = "Проверка" };
        if (json)
            controller.Request.Form = new FormCollection(new() { ["InventoryLines"] = """[{"productN":41,"quantity":2}]""" });
        else
            input.Lines.Add(new() { ProductN = 41, Quantity = 2, UnitPrice = 4 });
        var target = Inventory(await controller.Post(input, new() { StoreN = 2 }, default));
        Assert.Equal(8, target["storeN"]);
        Assert.Null(target["productN"]);
        Assert.DoesNotContain("lines", target.Keys);
        Assert.DoesNotContain("note", target.Keys);
        Assert.Contains("отново", Assert.IsType<string>(controller.TempData["Error"]));
        Assert.Null(controller.TempData["WarehouseSaved"]);
    }

    [Theory]
    [InlineData("Warehouse.View")]
    [InlineData("Warehouse.Inventory")]
    public async Task LegacyRequestsRequireBothWarehouseRights(string onlyGrant)
    {
        using var identity = new StaffAccessTestContext(StaffRoles.CatalogEditor, [onlyGrant]);
        var controller = Controller(identity);
        Assert.IsType<ForbidResult>(await controller.Index(new() { Operation = "inventory" }, default));
        Assert.IsType<ForbidResult>(await controller.Post(new() { Operation = "inventory" }, new(), default));
    }

    [Fact]
    public async Task InventoryPayloadCannotBeReinterpretedAsAnotherOperation()
    {
        using var identity = new StaffAccessTestContext();
        var controller = Controller(identity);
        controller.Request.Form = new FormCollection(new() { ["InventoryLines"] = "[]" });
        Assert.IsType<BadRequestResult>(await controller.Post(new() { Operation = "scrap" }, new(), default));
    }

    private static RouteValueDictionary Inventory(IActionResult result)
    {
        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("AdminInventoryExcel", redirect.ControllerName);
        Assert.Equal("Index", redirect.ActionName);
        return Assert.IsType<RouteValueDictionary>(redirect.RouteValues);
    }

    private static AdminWarehouseController Controller(StaffAccessTestContext identity, Action<UrlActionContext>? capture = null)
    {
        var http = new DefaultHttpContext { User = StaffAccessTestContext.Principal() };
        var urls = new Mock<IUrlHelper>();
        urls.Setup(u => u.Action(It.IsAny<UrlActionContext>()))
            .Callback<UrlActionContext>(action => capture?.Invoke(action)).Returns("/previous-list");
        // A legacy request must redirect before any query for the old editor or attempt to post a document.
        return new AdminWarehouseController(null!, null!, new StaffAccessService(identity), TimeProvider.System)
        {
            ControllerContext = new ControllerContext { HttpContext = http }, Url = urls.Object,
            TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>())
        };
    }
}
