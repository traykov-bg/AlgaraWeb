using Algara.Data.Models;
using Algara.Data.Repositories;
using Algara.Web.Controllers;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Algara.UnitTests.Controllers;

public class HomeControllerTests
{
    [Fact]
    public async Task Index_GroupsOffersByStockBeforeRecencyAndKeepsTiesStable()
    {
        var date = new DateTime(2026, 12, 12);
        var products = Enumerable.Range(1, 5)
            .Select(n => new Product { N = n, IsFeatured = true, CreatedAt = date.AddDays(n) }).ToArray();
        products[0].StockQuantity = 4;
        products[1].StockQuantity = 1;
        products[3].StockQuantity = 0;
        products[4].StockQuantity = 0;
        products[4].OrderMode = ProductOrderMode.AllowManufacture;
        await using var db = new ProductAdminTestContext(products, [], []);

        var model = await Index(db);

        Assert.Equal(new[] { 2, 1, 3, 5, 4 }, model.FeaturedProducts.Select(p => p.N));
    }

    [Fact]
    public async Task Index_ReturnsEveryPublicRecommendationInStableOrderAndKeepsSlideOrder()
    {
        var date = new DateTime(2026, 12, 12);
        var products = Enumerable.Range(1, 8)
            .Select(n => new Product { N = n, IsFeatured = true, CreatedAt = date }).ToArray();
        products[0].CreatedAt = date.AddDays(1);
        products[1].IsActive = false;
        products[2].IsStaffOnly = true;
        products[3].IsService = true;
        var slides = new[] { new HeroSlide { N = 8 }, new HeroSlide { N = 3 } };
        await using var db = new ProductAdminTestContext(
            [.. products, new Product { N = 9, IsFeatured = false }], [], []);

        var model = await Index(db, slides);

        Assert.Equal(new[] { 1, 8, 7, 6, 5 }, model.FeaturedProducts.Select(p => p.N));
        Assert.Equal(slides, model.HeroSlides);
        Assert.Empty(model.Categories);
        Assert.Null(model.CustomImageUrl);
    }

    [Fact]
    public async Task Index_ReturnsAllActiveCategoriesWithFeaturedFirstAndOnlyPublicCoverPhotos()
    {
        var pictured = new Product
        {
            N = 9, IsFeatured = true, ImageUrl = "/legacy.jpg",
            Images =
            [
                new ProductImage { N = 1, DisplayOrder = 2, ImageUrl = "/later.jpg" },
                new ProductImage { N = 4, DisplayOrder = 0, ImageUrl = "/other.jpg" },
                new ProductImage { N = 3, DisplayOrder = 0, ImageUrl = "/main.jpg" }
            ]
        };
        var categories = new Category[]
        {
            new() { N = 1, Name = "A", IsActive = false, IsFeatured = true },
            new() { N = 5, Name = "A" },
            new() { N = 3, Name = "A", Products = [new Product { ImageUrl = "/fallback.jpg" }] },
            new() { N = 4, Name = "Z", Slug = "z", IsFeatured = true, Products =
            [
                new Product { ImageUrl = "/regular.jpg" }, pictured,
                new Product { IsFeatured = true, ImageUrl = " " }
            ] },
            new() { N = 2, Name = "B", IsFeatured = true, Products =
            [
                new Product { IsActive = false, ImageUrl = "/inactive.jpg" },
                new Product { IsStaffOnly = true, ImageUrl = "/staff.jpg" },
                new Product { IsService = true, ImageUrl = "/service.jpg" }
            ] },
            new() { N = 6, Name = "B" }
        };
        await using var db = new ProductAdminTestContext([], categories, []);

        var model = await Index(db);

        Assert.Equal(new[] { 2, 4, 3, 5, 6 }, model.Categories.Select(c => c.N));
        Assert.Null(model.Categories[0].ImageUrl);
        Assert.Equal(new HomeCategory(4, "Z", "z", true, pictured.GetMainImageUrl()), model.Categories[1]);
        Assert.Equal("/fallback.jpg", model.Categories[2].ImageUrl);
        Assert.Null(model.Categories[3].ImageUrl);
        Assert.Empty(model.FeaturedProducts);
        Assert.Empty(model.HeroSlides);
    }

    [Theory]
    [InlineData("/colour.jpg", "/fabric.jpg", "/colour.jpg")]
    [InlineData("  ", "/fabric.jpg", "/fabric.jpg")]
    [InlineData(null, null, null)]
    public async Task Index_UsesSelectableFabricImageEvenWhenProductIsNotFeatured(
        string? colour, string? fabric, string? expected)
    {
        var product = FabricProduct(1);
        product.Variants.Single().Color.ImageUrl = colour;
        product.Variants.Single().Color.Fabric!.ImageUrl = fabric;
        await using var db = new ProductAdminTestContext([product], [], []);

        Assert.Equal(expected, (await Index(db)).CustomImageUrl);
    }

    [Fact]
    public async Task Index_RejectsNonPublicProductsAndUnselectableFabricImages()
    {
        var products = Enumerable.Range(1, 8).Select(FabricProduct).ToArray();
        products[0].IsActive = false;
        products[1].IsStaffOnly = true;
        products[2].IsService = true;
        products[3].OptionKind = ProductOptionKind.Color;
        products[4].Variants.Single().IsActive = false;
        products[5].Variants.Single().Color.IsActive = false;
        products[6].Variants.Single().Color.Fabric!.IsActive = false;
        products[7].FabricSurcharges.Clear();
        await using var db = new ProductAdminTestContext(products, [], []);

        Assert.Null((await Index(db)).CustomImageUrl);
    }

    private static Product FabricProduct(int n) => new()
    {
        N = n, OptionKind = ProductOptionKind.Fabric,
        Variants = [new ProductVariant
        {
            ProductN = n, Color = new CatalogColor
            {
                ImageUrl = "/colour.jpg", FabricN = 3, Fabric = new Fabric { N = 3, ImageUrl = "/fabric.jpg" }
            }
        }],
        FabricSurcharges = [new ProductFabricSurcharge { ProductN = n, FabricN = 3 }]
    };

    private static async Task<HomeViewModel> Index(ProductAdminTestContext db, params HeroSlide[] slides)
    {
        var banners = new Mock<IHeroSlideRepository>(MockBehavior.Strict);
        banners.Setup(r => r.GetActiveOrderedAsync()).ReturnsAsync(slides);
        var controller = new HomeController(NullLogger<HomeController>.Instance,
            new ProductRepository(db), new CategoryRepository(db), banners.Object);
        return Assert.IsType<HomeViewModel>(Assert.IsType<ViewResult>(await controller.Index()).Model);
    }
}
