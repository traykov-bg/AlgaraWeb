using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Checkout;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Algara.UnitTests.Services;

public class OrderServiceLineTests
{
    private static Product Service() => new() { N = 17, IsService = true, IsActive = true, Name = "Монтаж", Sku = "SERVICE-17", Price = 30 };

    [Fact]
    public void ZeroPricedAssemblyRemainsAnExplicitNonStockService()
    {
        var line = OrderServiceLines.Create(Service(), ServiceProductRoles.Assembly, null, 0);
        Assert.Equal("Монтаж", line.ProductName);
        Assert.Equal(ServiceProductRoles.Assembly, line.ServiceRole);
        Assert.True(line.IsService);
        Assert.Equal(1, line.Quantity);
        Assert.Equal(0, line.ReservedQuantity + line.DeductedQuantity + line.ReadyQuantity);
        Assert.False(line.RequiresManufacturing || line.IndividualManufacture);
        Assert.Null(line.VariantN);
    }

    [Fact]
    public void GenericProductKeepsSeparatelyNamedAndPricedLines()
    {
        var product = Service();
        var first = OrderServiceLines.Create(product, ServiceProductRoles.Additional, "Качване", 20);
        var second = OrderServiceLines.Create(product, ServiceProductRoles.Additional, "Демонтаж", 40);
        product.Name = "Променено име";
        product.Price = 999;
        Assert.Equal(first.ProductN, second.ProductN);
        Assert.Equal("Качване", first.ProductName);
        Assert.Equal("Демонтаж", second.ProductName);
        Assert.Equal(20, first.UnitPrice);
        Assert.Equal(40, second.UnitPrice);
        Assert.Equal(30, first.CatalogUnitPrice);
    }

    [Fact]
    public void MissingRegisterFailsInsteadOfInventingAnArticle()
        => Assert.Throws<ServiceProductConfigurationException>(() => OrderServiceLines.Create(new Dictionary<string, Product>(), ServiceProductRoles.Assembly, null, 50));

    [Fact]
    public void GoodsCannotBeUsedAsService()
        => Assert.Throws<ArgumentException>(() => OrderServiceLines.Create(new Product(), ServiceProductRoles.Assembly, null, 50));

    [Theory]
    [InlineData(-1)]
    [InlineData(0.001)]
    [InlineData(1000000000)]
    public void InvalidServiceMoneyCannotReachOrder(decimal value)
        => Assert.Throws<ArgumentOutOfRangeException>(() => OrderServiceLines.Create(Service(), ServiceProductRoles.Assembly, null, value));

    [Fact]
    public void FinancialColumnsCannotBeIndependentlySavedByEf()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer("Server=127.0.0.1,1;Database=DesignOnly;Integrated Security=true").Options);
        var order = db.Model.FindEntityType(typeof(Order))!;
        foreach (var name in new[] { nameof(Order.TotalAmount), nameof(Order.DeliveryAmount) })
        {
            var property = order.FindProperty(name)!;
            Assert.Equal(ValueGenerated.OnAddOrUpdate, property.ValueGenerated);
            Assert.Equal(PropertySaveBehavior.Ignore, property.GetBeforeSaveBehavior());
            Assert.Equal(PropertySaveBehavior.Ignore, property.GetAfterSaveBehavior());
        }
        Assert.Null(order.FindProperty("ServicesJson"));
        var item = db.Model.FindEntityType(typeof(OrderItem))!;
        Assert.False(item.IsSqlOutputClauseUsed());
    }
}
