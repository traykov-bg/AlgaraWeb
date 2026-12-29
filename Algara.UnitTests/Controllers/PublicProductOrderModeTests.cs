using Algara.Data.Models;
using Algara.Data.Repositories;
using Algara.Web.Controllers;
using Algara.Web.Helpers;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Algara.UnitTests.Controllers;

public sealed class PublicProductOrderModeTests
{
    [Theory]
    [InlineData(ProductOrderMode.StockOnly, 0, false)]
    [InlineData(ProductOrderMode.StockOnly, null, true)]
    [InlineData(ProductOrderMode.StockOnly, 2, false)]
    [InlineData(ProductOrderMode.AllowManufacture, null, true)]
    [InlineData(ProductOrderMode.AllowManufacture, 0, false)]
    [InlineData(ProductOrderMode.AllowManufacture, 2, false)]
    [InlineData(ProductOrderMode.InquiryOnly, null, true)]
    [InlineData(ProductOrderMode.InquiryOnly, 0, true)]
    [InlineData(ProductOrderMode.InquiryOnly, 2, true)]
    public void DetailAndVariantPickerUseTheSameInquiryRule(ProductOrderMode mode, int? stock, bool inquire)
    {
        var product = new Product { N = 5, OrderMode = mode, StockQuantity = stock };
        Assert.Equal(inquire, CatalogAvailability.RequiresInquiry(product.GetAvailability()));
        product.OptionKind = ProductOptionKind.Color;
        var variant = new ProductVariant
        {
            N = 8, ProductN = 5, StockQuantity = stock, Color = new CatalogColor { N = 4, Name = "Blue" }
        };
        product.Variants.Add(variant);
        Assert.Equal(inquire, CatalogAvailability.RequiresInquiry(product.GetAvailability(variant)));
    }

    [Fact]
    public async Task InStockFilterAndCounterExcludeInquiryOnlyEvenWithPositiveInventory()
    {
        var products = new Mock<IProductRepository>(MockBehavior.Strict);
        products.Setup(p => p.GetAllAsync()).ReturnsAsync(new[]
        {
            new Product { N = 1, OrderMode = ProductOrderMode.StockOnly, StockQuantity = 2 },
            new Product { N = 2, OrderMode = ProductOrderMode.AllowManufacture, StockQuantity = 1 },
            new Product { N = 3, OrderMode = ProductOrderMode.InquiryOnly, StockQuantity = 100 },
            new Product { N = 4, OrderMode = ProductOrderMode.StockOnly, StockQuantity = 0 },
            new Product { N = 5, OrderMode = ProductOrderMode.AllowManufacture, StockQuantity = 0 }
        });
        var categories = new Mock<ICategoryRepository>(MockBehavior.Strict);
        categories.Setup(c => c.GetAllWithSubCategoriesAsync()).ReturnsAsync(Array.Empty<Category>());
        var controller = new ProductController(products.Object, categories.Object, NullLogger<ProductController>.Instance);
        var all = Assert.IsType<CatalogViewModel>(Assert.IsType<ViewResult>(await controller.Index()).Model);
        Assert.Equal(5, all.TotalCount);
        Assert.Equal(2, all.InStockCount);
        var filtered = Assert.IsType<CatalogViewModel>(Assert.IsType<ViewResult>(await controller.Index(inStock: true)).Model);
        Assert.Equal(2, filtered.TotalCount);
        Assert.Equal(new[] { 1, 2 }, filtered.Products.Select(p => p.N).OrderBy(n => n));
    }
}
