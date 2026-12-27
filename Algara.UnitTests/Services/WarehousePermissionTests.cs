using System.Text.Json;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Services;

public sealed class WarehousePermissionTests
{
    [Theory]
    [InlineData("transfer", PermissionCatalog.Warehouse.Transfer)]
    [InlineData("inventory", PermissionCatalog.Warehouse.Inventory)]
    [InlineData("scrap", PermissionCatalog.Warehouse.Inventory)]
    [InlineData("opening", PermissionCatalog.Settings.Manage)]
    public void AutomaticValuationNeedsOnlyTheStockOperation(string operation, string permission)
    {
        var input = new WarehouseInput { Operation = operation, Lines = [new() { Quantity = 1 }] };
        Assert.Equal(new[] { PermissionCatalog.Warehouse.View, permission }, WarehousePermissions.Required(input));
    }

    [Theory]
    [InlineData("inventory", false)]
    [InlineData("transfer", true)]
    public void ManualPricesAndOrderLinksAreCheckedOnEveryLine(string operation, bool revaluation)
    {
        var input = new WarehouseInput
        {
            Operation = operation,
            Lines = [new() { Quantity = 1 }, new() { Quantity = 2, UnitPrice = 0m, OrderItemN = 9 }]
        };
        var required = WarehousePermissions.Required(input);
        Assert.Contains(PermissionCatalog.Prices.Cost, required);
        Assert.Contains(PermissionCatalog.Orders.View, required);
        Assert.Equal(revaluation, required.Contains(PermissionCatalog.Warehouse.Revalue));
    }

    [Fact]
    public void DeliveryAndProductionUseSeparatePricePermissionsBeforeAnyLineIsEntered()
    {
        var receipt = WarehousePermissions.Required(new() { Operation = "delivery" });
        Assert.Contains(PermissionCatalog.Warehouse.View, receipt);
        Assert.Contains(PermissionCatalog.Suppliers.Receive, receipt);
        Assert.Contains(PermissionCatalog.Suppliers.View, receipt);
        Assert.Contains(PermissionCatalog.Prices.Purchase, receipt);
        Assert.DoesNotContain(PermissionCatalog.Prices.Cost, receipt);
        var production = WarehousePermissions.Required(new() { Operation = "production" });
        Assert.Contains(PermissionCatalog.Warehouse.Production, production);
        Assert.Contains(PermissionCatalog.Prices.Cost, production);
        Assert.DoesNotContain(PermissionCatalog.Prices.Purchase, production);
    }

    [Fact]
    public void MovementLinksAndDirectDocumentRequestsRespectTheOrigin()
    {
        var stock = new WarehousePermissions { Stock = true, Cost = true };
        Assert.True(stock.CanList("moves"));
        Assert.False(stock.CanList("deliveries"));
        Assert.False(stock.CanList("reconcile"));
        Assert.False(stock.CanOpen(DocumentType.Receipt, DocumentDirection.Incoming));
        Assert.False(stock.CanOpen(DocumentType.Receipt, DocumentDirection.Outgoing));
        Assert.True(stock.CanOpen(DocumentType.Transfer, DocumentDirection.Outgoing));
        Assert.False(stock.CanOpen(9999, DocumentDirection.Incoming));
        var deliveries = new WarehousePermissions { Deliveries = true, Payments = true };
        Assert.True(deliveries.CanOpen(DocumentType.Receipt, DocumentDirection.Incoming));
        Assert.False(deliveries.CanOpen(DocumentType.Credit, DocumentDirection.Incoming));
        Assert.False(deliveries.CanList("debts"));
        Assert.False(deliveries.CanList("outgoing"));
        var purchases = deliveries with { Purchase = true };
        Assert.True(purchases.CanList("debts"));
        Assert.True(purchases.CanList("outgoing"));
        Assert.True(purchases.CanOpen(DocumentType.Credit, DocumentDirection.Incoming));
        Assert.False(purchases.CanOpen(DocumentType.Credit, DocumentDirection.Outgoing));
    }

    [Fact]
    public void CountWithoutAStoredAverageExplainsWhoCanSupplyTheCost()
    {
        var line = new WarehouseLineInput { ProductN = 9, Quantity = 1 };
        var error = WarehousePostingService.ValidateInventoryPosition(1, line, null, 0, canPrice: false);
        Assert.Contains("право за складова себестойност", error);
    }

    [Fact]
    public void QuantityJsonOmitsCostButKeepsConcurrencyVersionAndPhysicalStock()
    {
        var balance = new WarehouseBalance(1, 2, null, 3, 1, null, "row");
        Assert.DoesNotContain("\"Value\":", Newtonsoft.Json.JsonConvert.SerializeObject(balance));
        var json = JsonSerializer.SerializeToElement(balance, JsonSerializerOptions.Web);
        Assert.False(json.TryGetProperty("value", out _));
        Assert.Equal(3, json.GetProperty("quantity").GetInt32());
        Assert.Equal(1, json.GetProperty("reserved").GetInt32());
        Assert.Equal("row", json.GetProperty("version").GetString());
        json = JsonSerializer.SerializeToElement(balance with { Value = 0m }, JsonSerializerOptions.Web);
        Assert.Equal(0m, json.GetProperty("value").GetDecimal());
    }
}
