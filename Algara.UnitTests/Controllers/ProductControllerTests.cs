using System.Text.Json;
using Algara.Data.Models;
using Algara.Data.Repositories;
using Algara.Web.Controllers;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Algara.UnitTests.Controllers;

public class ProductControllerTests
{
    private readonly Mock<IProductRepository> _products = new(MockBehavior.Strict);
    private readonly Mock<ICategoryRepository> _categories = new(MockBehavior.Strict);
    private readonly Mock<IUrlHelper> _url = new(MockBehavior.Strict);
    private readonly ProductController _controller;

    public ProductControllerTests()
    {
        _categories.Setup(repository => repository.GetAllWithSubCategoriesAsync())
            .ReturnsAsync(Array.Empty<Category>());
        _controller = new ProductController(
            _products.Object, _categories.Object, NullLogger<ProductController>.Instance);
        _url.Setup(helper => helper.Action(It.IsAny<UrlActionContext>()))
            .Returns((UrlActionContext context) =>
                $"/store/Product/Detail?n={new RouteValueDictionary(context.Values)["n"]}");
        _controller.Url = _url.Object;
    }

    [Theory]
    [InlineData("ДИВАН", 1)]
    [InlineData("ОФИС", 2)]
    [InlineData("дъб", 3)]
    public async Task Index_SearchesNameCategoryAndDescriptionIgnoringCase(string query, int expectedId)
    {
        SetProducts(
            new Product { N = 1, Name = "Ъглов диван" },
            new Product { N = 2, Name = "Стол", Category = new Category { Name = "Офис мебели" } },
            new Product { N = 3, Name = "Маса", Description = "Масивен ДЪБ" },
            new Product { N = 4, Name = "Табуретка" });

        var model = Model(await _controller.Index(q: query));

        Assert.Equal(expectedId, Assert.Single(model.Products).N);
        Assert.Equal(1, model.TotalCount);
        Assert.Equal(query, model.SearchQuery);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Index_EmptyQueryKeepsTheWholeCatalog(string? query)
    {
        SetProducts(Product(1), Product(2));

        var model = Model(await _controller.Index(q: query));

        Assert.Equal(2, model.TotalCount);
        Assert.Equal(2, model.Products.Count);
    }

    [Fact]
    public async Task Index_PriceFilterUsesCurrentPromotionAndIncludesBothBounds()
    {
        var promoted = Product(1, 1000m);
        promoted.ProductPromotions.Add(new ProductPromotion
        {
            OriginalPrice = 1000m,
            PromoPrice = 200m,
            DiscountPercent = 80m,
            Promotion = new Promotion
            {
                IsActive = true, StartDate = DateTime.MinValue, EndDate = DateTime.MaxValue
            }
        });
        var inactivePromotion = Product(5, 900m);
        inactivePromotion.ProductPromotions.Add(new ProductPromotion
        {
            PromoPrice = 250m,
            Promotion = new Promotion
            {
                IsActive = false, StartDate = DateTime.MinValue, EndDate = DateTime.MaxValue
            }
        });
        SetProducts(promoted, Product(2, 300m), Product(3, 199.99m), Product(4, 300.01m), inactivePromotion);

        var model = Model(await _controller.Index(minPrice: 200m, maxPrice: 300m, sort: "name_asc"));

        Assert.Equal(new[] { 1, 2 }, model.Products.Select(product => product.N));
        Assert.Equal(2, model.TotalCount);
        Assert.Equal(200m, model.MinPrice);
        Assert.Equal(300m, model.MaxPrice);
    }

    [Fact]
    public async Task Index_PriceSliderRangeUsesSearchResultsBeforePriceFiltering()
    {
        var lower = Product(1, 100.25m);
        lower.Name = "Диван A";
        var upper = Product(2, 299.75m);
        upper.Name = "Диван B";
        var unrelated = Product(3, 5000m);
        unrelated.Name = "Маса";
        SetProducts(lower, upper, unrelated);

        var model = Model(await _controller.Index(q: "диван", minPrice: 200m));

        Assert.Same(upper, Assert.Single(model.Products));
        Assert.Equal(100m, model.RangeMin);
        Assert.Equal(300m, model.RangeMax);
    }

    [Theory]
    [InlineData(1, 20, 1, 20)]
    [InlineData(2, 20, 21, 20)]
    [InlineData(3, 20, 41, 5)]
    [InlineData(2, 40, 41, 5)]
    public async Task Index_PaginatesWithoutLosingTotalCount(int page, int pageSize, int firstId, int expectedCount)
    {
        SetProducts(Enumerable.Range(1, 45).Select(id => Product(id)).ToArray());

        var model = Model(await _controller.Index(page: page, pageSize: pageSize, sort: "name_asc"));

        Assert.Equal(Enumerable.Range(firstId, expectedCount), model.Products.Select(product => product.N));
        Assert.Equal(45, model.TotalCount);
        Assert.Equal(page, model.Page);
        Assert.Equal(pageSize, model.PageSize);
        Assert.Equal(pageSize == 20 ? 3 : 2, model.TotalPages);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-5, -1)]
    [InlineData(1, 10)]
    [InlineData(1, int.MaxValue)]
    public async Task Index_NormalizesInvalidPageAndPageSize(int page, int pageSize)
    {
        SetProducts(Enumerable.Range(1, 25).Select(id => Product(id)).ToArray());

        var model = Model(await _controller.Index(page: page, pageSize: pageSize, sort: "name_asc"));

        Assert.Equal(1, model.Page);
        Assert.Equal(20, model.PageSize);
        Assert.Equal(Enumerable.Range(1, 20), model.Products.Select(product => product.N));
    }

    [Fact]
    public async Task Index_NoSearchResultsHasAnEmptyPriceRangeAndOnePage()
    {
        SetProducts(Product(1));

        var model = Model(await _controller.Index(q: "missing"));

        Assert.Empty(model.Products);
        Assert.Equal(0, model.TotalCount);
        Assert.Equal(1, model.TotalPages);
        Assert.Equal(0m, model.RangeMin);
        Assert.Equal(0m, model.RangeMax);
        Assert.Equal(100m, model.PriceCeiling);
    }

    [Fact]
    public async Task Index_PagePastEndShowsFinalPageAndNormalizesUnknownViewAndSort()
    {
        SetProducts(Enumerable.Range(1, 21).Select(id => Product(id)).ToArray());

        var model = Model(await _controller.Index(page: int.MaxValue, view: "bad", sort: "bad"));

        Assert.Equal(2, model.Page);
        Assert.Equal(1, Assert.Single(model.Products).N);
        Assert.Equal(21, model.AllCount);
        Assert.False(model.IsList);
        Assert.Equal("newest", model.Sort);
    }

    [Theory]
    [InlineData("newest", 5, 2, 6, 3, 4, 1)]
    [InlineData("name_asc", 2, 5, 3, 6, 1, 4)]
    [InlineData("name_desc", 5, 2, 6, 3, 4, 1)]
    [InlineData("price_asc", 5, 2, 6, 3, 4, 1)]
    [InlineData("price_desc", 2, 5, 3, 6, 1, 4)]
    public async Task Index_AllSortModesPrioritizeStockThenUnknownThenZero(string sort, params int[] expected)
    {
        var products = Enumerable.Range(1, 6).Select(id => Product(id, 100m - id)).ToArray();
        products[0].StockQuantity = 0;
        products[1].StockQuantity = 3;
        products[3].StockQuantity = 0;
        products[3].OrderMode = ProductOrderMode.AllowManufacture;
        products[4].StockQuantity = 1;
        SetProducts(products);

        var model = Model(await _controller.Index(sort: sort));

        Assert.Equal(expected, model.Products.Select(product => product.N));
    }

    [Fact]
    public async Task Category_StockOrderingOccursBeforePagingAndSearchLimit()
    {
        SetCategory(CategoryWithSubcategories());
        var products = Enumerable.Range(1, 23).Select(id => Product(id, id)).ToArray();
        foreach (var product in products)
        {
            product.CategoryN = 10;
            product.StockQuantity = product.N > 2 ? 1 : 0;
        }
        SetProducts(products);

        var secondPage = Model(await _controller.Category("meka-mebel", page: 2, sort: "price_asc"));
        Assert.Equal(new[] { 23, 1, 2 }, secondPage.Products.Select(product => product.N));

        var result = Assert.IsType<JsonResult>(await _controller.Search("Product"));
        var suggestions = JsonSerializer.SerializeToElement(result.Value).EnumerateArray();
        Assert.Equal(new[] { 3, 4, 5, 6, 7 }, suggestions.Select(item => item.GetProperty("n").GetInt32()));
    }

    [Fact]
    public async Task Index_SaleUsesActivePromotionsAndStockUsesOnlyTheDefaultVariant()
    {
        var products = ProductsWithDifferentPromotionStates();
        foreach (var product in products) product.StockQuantity = 4;
        var withVariants = products.Single(product => product.N == 1);
        withVariants.OptionKind = ProductOptionKind.Color;
        withVariants.Variants =
        [
            new() { N = 1, ProductN = 1, Color = new CatalogColor(), StockQuantity = 0, IsDefault = true, Surcharge = 15m },
            new() { N = 2, ProductN = 1, Color = new CatalogColor(), StockQuantity = 3, Surcharge = 5m },
            new() { N = 3, ProductN = 1, Color = new CatalogColor(), StockQuantity = 8, IsActive = false }
        ];
        SetProducts(products);

        var sale = Model(await _controller.Index(onSale: true, sort: "price_desc"));
        Assert.Equal(new[] { 6, 1 }, sale.Products.Select(product => product.N));
        Assert.Equal(2, sale.OnSaleCount);
        Assert.Equal(1, sale.InStockCount);
        var available = Model(await _controller.Index(onSale: true, inStock: true));
        Assert.Equal(6, Assert.Single(available.Products).N);
        Assert.Equal(1, available.OnSaleCount);
        var exact = Model(await _controller.Index(minPrice: 105.25m, maxPrice: 105.25m, onSale: true));
        Assert.Same(withVariants, Assert.Single(exact.Products));
    }

    [Fact]
    public async Task Category_QueryAndPriceApplyToCountsAcrossCategoriesBeforePagination()
    {
        SetCategory(CategoryWithSubcategories(), new Category { N = 20, Name = "Office", Slug = "office" });
        var products = Enumerable.Range(1, 26).Select(id => Product(id)).ToArray();
        foreach (var product in products)
        {
            product.Sku = "000" + product.N;
            product.CategoryN = product.N == 23 ? 20 : 10;
            product.StockQuantity = 2;
            product.ProductSubCategories.Add(new() { SubCategoryN = product.N == 22 ? 12 : 11 });
        }
        products[23].Sku = "other";
        products[24].Price = 400.25m;
        products[25].StockQuantity = null;
        SetProducts(products);

        var model = Model(await _controller.Category("meka-mebel", sub: "divani", q: "000",
            inStock: true, view: "list", page: 2, maxPrice: 120m));

        Assert.Equal(1, Assert.Single(model.Products).N);
        Assert.Equal(21, model.TotalCount);
        Assert.Equal(23, model.AllCount);
        Assert.Equal(22, model.CategoryCounts[10]);
        Assert.Equal(1, model.CategoryCounts[20]);
        Assert.Equal(21, model.SubCategoryCounts[11]);
        Assert.Equal(1, model.SubCategoryCounts[12]);
        Assert.Equal(21, model.InStockCount);
        Assert.Equal(401m, model.PriceCeiling);
        Assert.Equal("000", model.SearchQuery);
        Assert.True(model.IsList);
        Assert.True(model.InStock);
    }

    [Fact]
    public async Task Catalog_PrivateAndInactiveRowsAreAbsentFromCountsPricesAndSuggestions()
    {
        var staff = Product(2, 200m);
        staff.IsStaffOnly = true;
        var service = Product(3, 300m);
        service.IsService = true;
        var inactive = Product(4, 400m);
        inactive.IsActive = false;
        SetProducts(Product(1), staff, service, inactive);

        var model = Model(await _controller.Index());
        Assert.Equal(1, Assert.Single(model.Products).N);
        Assert.Equal(1, model.AllCount);
        Assert.Equal(100m, model.PriceCeiling);
        var result = Assert.IsType<JsonResult>(await _controller.Search("Product"));
        Assert.Single(JsonSerializer.SerializeToElement(result.Value).EnumerateArray());
    }

    [Theory]
    [InlineData("filters", "_CatalogFilters", 0)]
    [InlineData("results", "_CatalogBody", 1)]
    public async Task Catalog_PreviewAndResultsUseTheSameFilteredCounts(string mode, string viewName, int rows)
    {
        var product = Product(1);
        product.CategoryN = 10;
        product.StockQuantity = 1;
        SetProducts(product, Product(2));
        SetCategory(CategoryWithSubcategories());
        _controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        _controller.TempData = new TempDataDictionary(_controller.HttpContext, Mock.Of<ITempDataProvider>());
        _controller.Request.Headers["X-Algara-Catalog"] = mode;

        var result = Assert.IsType<PartialViewResult>(await _controller.Category("meka-mebel", inStock: true));
        var model = Assert.IsType<CatalogViewModel>(result.Model);

        Assert.Equal(viewName, result.ViewName);
        Assert.Equal(1, model.TotalCount);
        Assert.Equal(1, model.CategoryCounts[10]);
        Assert.Equal(rows, model.Products.Count);
    }

    [Theory]
    [InlineData(null, 2, 1, 3)]
    [InlineData("newest", 2, 1, 3)]
    [InlineData("unknown", 2, 1, 3)]
    [InlineData("name_asc", 1, 2, 3)]
    [InlineData("name_desc", 3, 2, 1)]
    [InlineData("price_asc", 2, 3, 1)]
    [InlineData("price_desc", 1, 3, 2)]
    public async Task Index_SortsProductsWithoutPromotions(string? sort, int first, int second, int third)
    {
        var middleByDate = Product(1, 300m);
        var newest = Product(2, 100m);
        var oldest = Product(3, 200m);
        oldest.CreatedAt = new DateTime(2026, 1, 1);
        SetProducts(oldest, middleByDate, newest);

        var model = Model(await _controller.Index(sort: sort));

        Assert.Equal(new[] { first, second, third }, model.Products.Select(product => product.N));
    }

    [Theory]
    [InlineData("price_asc", false)]
    [InlineData("price_desc", true)]
    public async Task Index_SortsByCurrentEffectivePriceIncludingCents(string sort, bool descending)
    {
        var products = ProductsWithDifferentPromotionStates();
        SetProducts(products);

        var model = Model(await _controller.Index(sort: sort));

        var ascendingIds = new[] { 1, 6, 2, 3, 4, 5 };
        Assert.Equal(descending ? ascendingIds.Reverse() : ascendingIds,
            model.Products.Select(product => product.N));
    }

    [Theory]
    [InlineData("price_asc", false)]
    [InlineData("price_desc", true)]
    public async Task Index_PriceFilterAndSortUseTheSameEffectivePrices(string sort, bool descending)
    {
        SetProducts(ProductsWithDifferentPromotionStates());

        var model = Model(await _controller.Index(sort: sort, minPrice: 100.25m, maxPrice: 100.50m));

        var ascendingIds = new[] { 1, 6, 2 };
        Assert.Equal(descending ? ascendingIds.Reverse() : ascendingIds,
            model.Products.Select(product => product.N));
        Assert.Equal(3, model.TotalCount);
        Assert.Equal(100m, model.RangeMin);
        Assert.Equal(351m, model.RangeMax);
    }

    [Fact]
    public async Task Category_UnknownSlugReturnsNotFoundWithoutLoadingProducts()
    {
        SetCategory(CategoryWithSubcategories());

        Assert.IsType<NotFoundResult>(await _controller.Category("missing"));

        Assert.Empty(_products.Invocations);
    }

    [Fact]
    public async Task Category_ActiveSubcategoryUsesItsProductsAndPreservesSlugNavigation()
    {
        var category = CategoryWithSubcategories();
        var selectedProduct = Product(1);
        selectedProduct.CategoryN = category.N;
        selectedProduct.ProductSubCategories.Add(new ProductSubCategory { SubCategoryN = 11 });
        SetCategory(category);
        var sibling = Product(2);
        sibling.CategoryN = category.N;
        SetProducts(selectedProduct, sibling, Product(3));

        var result = Assert.IsType<ViewResult>(await _controller.Category("meka-mebel", sub: "divani"));
        var model = Assert.IsType<CatalogViewModel>(result.Model);

        Assert.Equal("Index", result.ViewName);
        Assert.Same(selectedProduct, Assert.Single(model.Products));
        Assert.Equal("meka-mebel", model.CategorySlug);
        Assert.Equal("Мека мебел", model.CategoryName);
        Assert.Equal("divani", model.ActiveSubSlug);
        Assert.Equal(new[] { "divani", "taburetki" }, model.SubCategories!.Select(sub => sub.Slug));
        Assert.Equal(2, model.CategoryCounts[10]);
        Assert.Equal(1, model.SubCategoryCounts[11]);
        Assert.Equal(0, model.SubCategoryCounts[12]);
        Assert.False(model.SubCategoryCounts.ContainsKey(13));
        _products.Verify(repository => repository.GetAllAsync(), Times.Once);
        _products.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("inactive")]
    [InlineData("from-another-category")]
    public async Task Category_AbsentOrUnavailableSubcategoryUsesParentCategory(string? sub)
    {
        SetCategory(CategoryWithSubcategories());
        var product = Product(1);
        product.CategoryN = 10;
        SetProducts(product, Product(2));

        var model = Model(await _controller.Category("meka-mebel", sub: sub));

        Assert.Same(product, Assert.Single(model.Products));
        Assert.Null(model.ActiveSubSlug);
        _products.Verify(repository => repository.GetAllAsync(), Times.Once);
        _products.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("price_asc", false)]
    [InlineData("price_desc", true)]
    public async Task Category_PriceFilterAndSortUseCurrentEffectivePrices(string sort, bool descending)
    {
        SetCategory(CategoryWithSubcategories());
        var products = ProductsWithDifferentPromotionStates();
        foreach (var product in products) product.CategoryN = 10;
        SetProducts(products);

        var model = Model(await _controller.Category("meka-mebel", sort: sort,
            minPrice: 100.25m, maxPrice: 100.50m));

        var ascendingIds = new[] { 1, 6, 2 };
        Assert.Equal(descending ? ascendingIds.Reverse() : ascendingIds,
            model.Products.Select(product => product.N));
        Assert.Equal(3, model.TotalCount);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("д")]
    public async Task Search_ShortOrEmptyQueryDoesNotLoadCatalog(string? query)
    {
        var result = Assert.IsType<JsonResult>(await _controller.Search(query));

        Assert.Empty(Assert.IsType<object[]>(result.Value));
        Assert.Empty(_products.Invocations);
    }

    [Fact]
    public async Task Search_ReturnsAtMostFiveMatchingSuggestions()
    {
        SetProducts(new[] { new Product { N = 99, Name = "Маса" } }
            .Concat(Enumerable.Range(1, 7).Select(id => new Product { N = id, Name = $"Диван {id}" }))
            .ToArray());

        var result = Assert.IsType<JsonResult>(await _controller.Search("ДИВАН"));
        var suggestions = JsonSerializer.SerializeToElement(result.Value).EnumerateArray().ToArray();

        Assert.Equal(Enumerable.Range(1, 5), suggestions.Select(item => item.GetProperty("n").GetInt32()));
        Assert.All(suggestions, item => Assert.StartsWith("Диван", item.GetProperty("name").GetString()));
    }

    [Theory]
    [InlineData(1, 10025)]
    [InlineData(2, 10050)]
    [InlineData(3, 25075)]
    [InlineData(4, 30099)]
    [InlineData(5, 35090)]
    [InlineData(6, 10045)]
    public async Task Search_ReturnsExactBaseAndCurrentPromotionPrices(int productId, int expectedCents)
    {
        SetProducts(ProductsWithDifferentPromotionStates().Single(product => product.N == productId));

        var result = Assert.IsType<JsonResult>(await _controller.Search("Product"));
        var suggestion = Assert.Single(JsonSerializer.SerializeToElement(result.Value).EnumerateArray());

        Assert.Equal(expectedCents / 100m, suggestion.GetProperty("price").GetDecimal());
    }

    [Fact]
    public async Task Search_ReturnsGeneratedDetailUrlUsingTheProductN()
    {
        SetProducts(Product(42));
        _url.Setup(helper => helper.Action(It.Is<UrlActionContext>(context =>
                context.Action == "Detail" &&
                (int)new RouteValueDictionary(context.Values)["n"]! == 42)))
            .Returns("/shop/offer/42");

        var result = Assert.IsType<JsonResult>(await _controller.Search("Product"));
        var suggestion = Assert.Single(JsonSerializer.SerializeToElement(result.Value).EnumerateArray());

        Assert.Equal("/shop/offer/42", suggestion.GetProperty("url").GetString());
        _url.Verify(helper => helper.Action(It.Is<UrlActionContext>(context =>
            context.Action == "Detail" &&
            (int)new RouteValueDictionary(context.Values)["n"]! == 42)), Times.Once);
    }

    [Fact]
    public async Task Detail_MissingProductReturnsNotFound()
    {
        _products.Setup(repository => repository.GetPublicDetailAsync(404)).ReturnsAsync((Product?)null);

        Assert.IsType<NotFoundResult>(await _controller.Detail(404));
    }

    [Fact]
    public async Task Detail_InactiveProductReturnsNotFound()
    {
        var product = Product(42);
        product.IsActive = false;
        _products.Setup(repository => repository.GetPublicDetailAsync(42)).ReturnsAsync(product);

        Assert.IsType<NotFoundResult>(await _controller.Detail(42));
    }

    [Fact]
    public async Task Detail_ActiveProductReturnsItsView()
    {
        var product = Product(42);
        _products.Setup(repository => repository.GetPublicDetailAsync(42)).ReturnsAsync(product);

        var result = Assert.IsType<ViewResult>(await _controller.Detail(42));

        Assert.Same(product, result.Model);
    }

    private void SetProducts(params Product[] products) =>
        _products.Setup(repository => repository.GetAllAsync()).ReturnsAsync(products);

    private void SetCategory(params Category[] categories) =>
        _categories.Setup(repository => repository.GetAllWithSubCategoriesAsync())
            .ReturnsAsync(categories);

    private static CatalogViewModel Model(IActionResult result) =>
        Assert.IsType<CatalogViewModel>(Assert.IsType<ViewResult>(result).Model);

    private static Product Product(int id, decimal price = 100m) => new()
    {
        N = id,
        Name = $"Product {id:D3}",
        Price = price,
        CreatedAt = new DateTime(2026, 1, 1).AddDays(id)
    };

    private static Product[] ProductsWithDifferentPromotionStates()
    {
        var now = DateTime.Now;
        var active = Product(1, 900m);
        active.ProductPromotions.Add(PromotionPrice(100.25m, true, now.AddYears(-1), now.AddYears(1)));
        var regular = Product(2, 100.50m);
        var inactive = Product(3, 250.75m);
        inactive.ProductPromotions.Add(PromotionPrice(0.01m, false, now.AddYears(-1), now.AddYears(1)));
        var expired = Product(4, 300.99m);
        expired.ProductPromotions.Add(PromotionPrice(0.02m, true, now.AddYears(-2), now.AddYears(-1)));
        var future = Product(5, 350.90m);
        future.ProductPromotions.Add(PromotionPrice(0.03m, true, now.AddYears(1), now.AddYears(2)));
        var multiple = Product(6, 500m);
        multiple.ProductPromotions.Add(PromotionPrice(180.60m, true, now.AddYears(-1), now.AddYears(1)));
        multiple.ProductPromotions.Add(PromotionPrice(100.45m, true, now.AddYears(-1), now.AddYears(1)));
        multiple.ProductPromotions.Add(PromotionPrice(0.04m, false, now.AddYears(-1), now.AddYears(1)));
        return new[] { future, regular, inactive, multiple, active, expired };
    }

    private static ProductPromotion PromotionPrice(decimal price, bool isActive, DateTime start, DateTime end) => new()
    {
        PromoPrice = price,
        Promotion = new Promotion { IsActive = isActive, StartDate = start, EndDate = end }
    };

    private static Category CategoryWithSubcategories() => new()
    {
        N = 10,
        Name = "Мека мебел",
        Slug = "meka-mebel",
        SubCategories = new List<SubCategory>
        {
            new() { N = 12, Name = "Табуретки", Slug = "taburetki", IsActive = true },
            new() { N = 13, Name = "Скрити", Slug = "inactive", IsActive = false },
            new() { N = 11, Name = "Дивани", Slug = "divani", IsActive = true }
        }
    };
}
