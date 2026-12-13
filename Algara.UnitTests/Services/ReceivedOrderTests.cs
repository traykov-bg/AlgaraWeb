using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Shipping;
using Algara.Web.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Services;

public sealed class ReceivedOrderTests
{
    [Fact]
    public void ReadsSavedAmountsAndOfficeAndPlacesDeliveryAfterOtherServices()
    {
        var order = new Order
        {
            DeliverySnapshot = """{"Method":2,"City":"Пловдив","Office":{"Name":"Тракия","Address":"ул. Липа 1"}}""",
            TotalAmount = 104m, DeliveryAmount = 4m,
            OrderItems =
            [
                new() { N = 5, ProductName = "Лампа", Quantity = 1, UnitPrice = 10m },
                new() { N = 1, IsService = true, ServiceRole = ServiceProductRoles.Delivery, Quantity = 1, UnitPrice = 4m },
                new() { N = 3, ProductName = "Стол", Quantity = 2, UnitPrice = 40m },
                new() { N = 4, IsService = true, ServiceRole = ServiceProductRoles.Assembly, Quantity = 1, UnitPrice = 10m }
            ]
        };
        var model = new ReceivedOrderViewModel(order, new Dictionary<int, Product>(), default);

        Assert.Equal(3, model.ItemCount);
        Assert.Equal(90m, model.GoodsTotal);
        Assert.Equal(new[] { 3, 5 }, model.Goods.Select(i => i.N));
        Assert.Equal(new[] { 4, 1 }, model.Services.Select(i => i.N));
        Assert.False(model.ShowSeparateDelivery);
        Assert.Equal(104m, model.Order.TotalAmount);
        Assert.Equal(DeliveryMethod.EcontOffice, model.Delivery?.Method);
        Assert.Equal(new ProfileDeliveryOffice("Тракия", "ул. Липа 1"), model.Delivery?.Office);
    }

    [Theory]
    [InlineData(12, 2, true)]
    [InlineData(10, 2, false)]
    [InlineData(10, 0, false)]
    public void LegacyChargeIsShownOnlyWhenItReconcilesTheRecordedTotal(int total, int fee, bool showFee)
    {
        var order = new Order
        {
            DeliverySnapshot = "{", TotalAmount = total, DeliveryAmount = fee,
            OrderItems = [new() { Quantity = 2, UnitPrice = 5m }]
        };
        var model = new ReceivedOrderViewModel(order, new Dictionary<int, Product>(), default);
        Assert.Null(model.Delivery);
        Assert.Equal(showFee, model.ShowSeparateDelivery);
        Assert.Equal((decimal)total, model.Order.TotalAmount);
    }

    [Fact]
    public void FreePickupRequiresSavedMethodAndMatchingLineTotalsWithoutDeliveryService()
    {
        var order = new Order
        {
            DeliverySnapshot = """{"Method":0}""", TotalAmount = 20m,
            OrderItems = [new() { Quantity = 2, UnitPrice = 10m }]
        };
        ReceivedOrderViewModel Receipt() => new(order, new Dictionary<int, Product>(), default);
        Assert.True(Receipt().ShowSeparateDelivery);
        order.TotalAmount = 22m;
        Assert.False(Receipt().ShowSeparateDelivery);
        order.TotalAmount = 20m;
        order.OrderItems.Add(new() { IsService = true, ServiceRole = ServiceProductRoles.Delivery, Quantity = 1 });
        Assert.False(Receipt().ShowSeparateDelivery);
    }

    [Fact]
    public void SelectableVariantAddsLocalArtworkAndLinksWithoutReplacingTheOrderSnapshot()
    {
        var product = new Product
        {
            N = 301, Name = "Renamed chair", Price = 1000m, ImageUrl = "/cover.jpg", OptionKind = ProductOptionKind.Fabric,
            FabricSurcharges = [new() { ProductN = 301, FabricN = 8 }],
            Variants =
            [
                new()
                {
                    N = 42, ProductN = 301, ProductImageN = 5,
                    Image = new ProductImage { N = 5, ProductN = 301, ImageUrl = "/chair.jpg" },
                    Color = new CatalogColor
                    {
                        FabricN = 8, ImageUrl = "~/colour.jpg", Fabric = new Fabric { N = 8, ImageUrl = "/fabric.jpg" }
                    }
                }
            ]
        };
        var item = new OrderItem { ProductN = 301, ProductName = "Лина", VariantN = 42, Quantity = 1, UnitPrice = 49m };
        var service = new OrderItem { ProductN = 301, VariantN = 42, IsService = true };
        var order = new Order { OrderItems = [item, service] };
        ReceivedOrderViewModel Render() => new(order, new Dictionary<int, Product> { [301] = product }, "/shop");

        var model = Render();
        Assert.Equal("Лина", Assert.Single(model.Goods).ProductName);
        Assert.Equal(49m, item.UnitPrice);
        Assert.Equal("/shop/Product/Detail?n=301&variant=42", model.ProductUrlFor(item));
        Assert.Equal("/shop/colour.jpg", model.SwatchUrlFor(item));
        Assert.Equal("/shop/chair.jpg", model.ImageUrlFor(item));
        Assert.Null(model.ProductUrlFor(service));
        Assert.Null(model.SwatchUrlFor(service));
        Assert.Empty(model.ImageUrlFor(service));

        var color = product.Variants.Single().Color;
        color.ImageUrl = "//invalid.example/swatch";
        Assert.Equal("/shop/fabric.jpg", Render().SwatchUrlFor(item));
        color.Fabric!.IsActive = false;
        model = Render();
        Assert.Equal("/shop/Product/Detail?n=301", model.ProductUrlFor(item));
        Assert.Null(model.SwatchUrlFor(item));
        Assert.Equal("/shop/cover.jpg", model.ImageUrlFor(item));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void NonPublicProductsNeverSupplyLinksOrImages(bool active, bool staffOnly, bool service)
    {
        var item = new OrderItem { ProductN = 8, VariantN = 9 };
        var product = new Product
        {
            N = 8, IsActive = active, IsStaffOnly = staffOnly, IsService = service,
            ImageUrl = "/hidden.jpg", OptionKind = ProductOptionKind.Color,
            Variants = [new() { ProductN = 8, N = 9, Color = new CatalogColor { ImageUrl = "/sample.jpg" } }]
        };
        var model = new ReceivedOrderViewModel(new Order { OrderItems = [item] }, new Dictionary<int, Product> { [8] = product }, default);
        Assert.Null(model.ProductUrlFor(item));
        Assert.Null(model.SwatchUrlFor(item));
        Assert.Empty(model.ImageUrlFor(item));
    }

    [Theory]
    [InlineData(null, 7)]
    [InlineData(8, null)]
    public async Task IncompleteOfferKeysDoNotAttemptToReadAnotherOffer(int? inquiry, int? offer)
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var order = new Order { InquiryN = inquiry, InquiryOfferN = offer, OrderItems = [new() { IsService = true }] };
        var model = await ReceivedOrderViewModel.CreateAsync(db, order, default, CancellationToken.None);
        Assert.Null(model.OfferTerms);
        Assert.Null(model.OfferDescription);
        Assert.Empty(model.Goods);
    }
}
