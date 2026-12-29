using System.Globalization;
using Algara.Data.Models;
using Algara.Data.Repositories;
using Algara.Web.Controllers;
using Algara.Web.Services.Checkout;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;

namespace Algara.UnitTests.Controllers;

public sealed class InquiryFormTests
{
    private static InquiriesController Controller(IProductRepository products)
    {
        var tokens = new CheckoutTokens(new EphemeralDataProtectionProvider(), TimeProvider.System);
        var controller = new InquiriesController(null!, null!, tokens, null!, products)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        controller.Request.PathBase = "/shop";
        return controller;
    }

    private static InquiryForm Form(IActionResult result) =>
        Assert.IsType<InquiryForm>(Assert.IsType<ViewResult>(result).Model);

    private static Product Chair() => new()
    {
        N = 5, Name = "Стол", Sku = "CHAIR", Materials = "Бук", WidthCm = 45,
        Translations = [new ProductTranslation { Name = "Chair", Materials = "Beech" }],
        OptionKind = ProductOptionKind.Fabric,
        Images =
        [
            new ProductImage { N = 1, ProductN = 5, ImageUrl = "/main.jpg" },
            new ProductImage { N = 2, ProductN = 5, ImageUrl = "~/selected.jpg" }
        ],
        FabricSurcharges = [new ProductFabricSurcharge { FabricN = 4 }],
        Variants =
        [
            new ProductVariant
            {
                N = 8, ProductN = 5, Sku = "CHAIR-8", ProductImageN = 2,
                Color = new CatalogColor
                {
                    Name = "Синьо", EnglishName = "Blue", ImageUrl = "blue.png", HexColor = "#1a3B50",
                    FabricN = 4, Fabric = new Fabric { N = 4, Name = "Лен", EnglishName = "Linen", ImageUrl = "/linen.png" }
                }
            }
        ]
    };

    [Theory]
    [InlineData("bg", 5, "оферта с цена")]
    [InlineData("en", 0, "a quote")]
    [InlineData("bg", null, "оферта с цена")]
    public async Task InquiryOnlyKeepsVariantAndQuantityAndRequestsAQuoteWithoutCustomization(
        string culture, int? stock, string request)
    {
        var product = Chair();
        product.IsCustomizable = false;
        product.OrderMode = ProductOrderMode.InquiryOnly;
        product.Variants.Single().StockQuantity = stock;
        var products = new Mock<IProductRepository>(MockBehavior.Strict);
        products.Setup(p => p.GetPublicDetailAsync(5)).ReturnsAsync(product);
        var controller = Controller(products.Object);
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            var redirect = Assert.IsType<RedirectToActionResult>(controller.ProductEntry(5, 8, 3));
            Assert.Equal(nameof(InquiriesController.New), redirect.ActionName);
            Assert.Equal(5, redirect.RouteValues!["productN"]);
            Assert.Equal(8, redirect.RouteValues["variantN"]);
            Assert.Equal(3, redirect.RouteValues["quantity"]);
            var form = Form(await controller.New(5, 8, 3));
            Assert.Contains(request, form.Description);
            Assert.Contains("CHAIR-8", form.ProductSelection);
            Assert.Equal(3, form.Quantity);
            Assert.NotNull(form.SelectedProduct);
        }
        finally { CultureInfo.CurrentUICulture = previous; }
    }

    [Theory]
    [InlineData("bg", "Стол", "Бук", "Лен", "Синьо")]
    [InlineData("en", "Chair", "Beech", "Linen", "Blue")]
    public async Task CardAndStoredSelectionUseTheSameLocalizedVariant(string culture, string name, string materials,
        string fabric, string color)
    {
        var products = new Mock<IProductRepository>(MockBehavior.Strict);
        products.Setup(p => p.GetPublicDetailAsync(5)).ReturnsAsync(Chair());
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            var form = Form(await Controller(products.Object).New(5, 8, 3));
            var card = Assert.IsType<InquiryProductCard>(form.SelectedProduct);
            Assert.Equal(new InquiryProductCard(name, "CHAIR-8", "/shop/selected.jpg",
                fabric, color, "/shop/blue.png", "#1a3B50"), card);
            Assert.Equal(5, form.ProductN);
            Assert.Equal(8, form.VariantN);
            Assert.Equal(3, form.Quantity);
            Assert.Equal(culture == "en" ? "Width 45 cm" : "Ширина 45 см", form.Dimensions);
            Assert.Equal(materials, form.Materials);
            Assert.NotNull(form.ProductSelection);
            Assert.Contains(fabric + " / " + color, form.ProductSelection);
            Assert.EndsWith(": 3", form.ProductSelection);
            Assert.Equal(4000 - form.ProductSelection.Length - 2, form.DescriptionMaxLength);
            Assert.Null(form.CustomImageUrl);
        }
        finally { CultureInfo.CurrentUICulture = previous; }
    }

    [Theory]
    [InlineData("~/textures/oak.jpg", "/shop/textures/oak.jpg")]
    [InlineData("https://example.test/remote.jpg", null)]
    [InlineData("//example.test/remote.jpg", null)]
    [InlineData(null, null)]
    public async Task CustomProjectUsesLocalFabricOrNeutralFallbackOnGetAndValidationError(string? source, string? expected)
    {
        var products = new Mock<IProductRepository>(MockBehavior.Strict);
        products.Setup(p => p.GetPublicFabricImageAsync()).ReturnsAsync(source);
        var controller = Controller(products.Object);
        var form = Form(await controller.New(null));
        Assert.Null(form.SelectedProduct);
        Assert.Equal(4000, form.DescriptionMaxLength);
        Assert.Equal(expected, form.CustomImageUrl);
        controller.ModelState.AddModelError("Phone", "Invalid");
        var returned = Form(await controller.Create(new InquiryForm { Description = "A new project" }));
        Assert.Equal(expected, returned.CustomImageUrl);
        Assert.Equal("A new project", returned.Description);
    }

    [Fact]
    public async Task ValidationErrorRestoresLocalImagesAndOriginalSelectionWithoutOverwritingCustomerFields()
    {
        var product = Chair();
        product.Images.Single(image => image.N == 2).ImageUrl = "https://example.test/remote.jpg";
        product.Variants.Single().Color.ImageUrl = "//example.test/swatch.jpg";
        product.Variants.Single().Color.HexColor = "#123456; color: red";
        var products = new Mock<IProductRepository>(MockBehavior.Strict);
        products.Setup(p => p.GetPublicDetailAsync(5)).ReturnsAsync(product);
        var controller = Controller(products.Object);
        controller.ModelState.AddModelError("Phone", "Invalid");
        var form = Form(await controller.Create(new InquiryForm
        {
            ProductN = 5, VariantN = 8, Quantity = 99, ProductSelection = "Ignore this text",
            Description = "Custom question", Dimensions = "50 cm", Materials = "Oak"
        }));

        var card = Assert.IsType<InquiryProductCard>(form.SelectedProduct);
        Assert.Equal("/shop/main.jpg", card.ImageUrl);
        Assert.Equal("/shop/linen.png", card.SwatchImageUrl);
        Assert.Null(card.ColorHex);
        Assert.Contains("CHAIR-8", form.ProductSelection);
        Assert.Equal("Custom question", form.Description);
        Assert.Equal("50 cm", form.Dimensions);
        Assert.Equal("Oak", form.Materials);
    }

    [Fact]
    public async Task ProductWithoutOptionsUsesItsOwnCodeAndNoSwatch()
    {
        var products = new Mock<IProductRepository>(MockBehavior.Strict);
        products.Setup(p => p.GetPublicDetailAsync(5)).ReturnsAsync(new Product { N = 5, Name = "Desk", Sku = "DESK" });
        var form = Form(await Controller(products.Object).New(5));
        Assert.Equal(new InquiryProductCard("Desk", "DESK", null, null, null, null, null), form.SelectedProduct);
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData(9, 1)]
    [InlineData(8, 100)]
    public async Task InvalidProductChoiceDoesNotGetReplacedByAnotherVariant(int? variant, int quantity)
    {
        var products = new Mock<IProductRepository>(MockBehavior.Strict);
        products.Setup(p => p.GetPublicDetailAsync(5)).ReturnsAsync(Chair());
        Assert.IsType<NotFoundResult>(await Controller(products.Object).New(5, variant, quantity));
    }

    [Fact]
    public async Task StaffQueriesDoNotLoadThePublicFabricImage()
    {
        var controller = Controller(Mock.Of<IProductRepository>(MockBehavior.Strict));
        var form = Form(controller.StaffNew(null));
        controller.ModelState.AddModelError("Phone", "Invalid");
        var returned = Form(await controller.StaffCreate(form));
        Assert.True(returned.Staff);
        Assert.Null(returned.SelectedProduct);
        Assert.Null(returned.CustomImageUrl);
    }
}
