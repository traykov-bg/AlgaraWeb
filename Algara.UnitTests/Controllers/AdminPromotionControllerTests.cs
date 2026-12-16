using Algara.Data.Models;
using Algara.Data.Repositories;
using Algara.Identity.Data;
using Algara.Web.Controllers;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Algara.UnitTests.Controllers;

// Direct controller calls exercise promotion business validation and persistence
// decisions, not authorization, antiforgery, model binding or Razor rendering.
public sealed class AdminPromotionControllerTests
{
    [Theory]
    [InlineData("175.25", "12.345", "153.62")]
    [InlineData("999.95", "10", "899.96")]
    public async Task CreatePost_PreservesEnteredPercentageWhenItMatchesRoundedFinalPrice(
        string original, string percent, string final)
    {
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        using var fixture = new Fixture([Product(1, decimal.Parse(original, culture))]);
        var row = Row(1, promo: decimal.Parse(final, culture));
        row.DiscountPercent = decimal.Parse(percent, culture);
        var model = Form(row);
        model.Type = PromotionType.Percent;

        AssertPromotionRedirect(await fixture.Controller.PromotionCreate(model));

        var saved = Assert.Single(fixture.Db.ChangeTracker.Entries<ProductPromotion>()).Entity;
        Assert.Equal(row.DiscountPercent, saved.DiscountPercent);
        Assert.Equal(decimal.Parse(percent, culture), saved.DiscountPercent);
        Assert.Equal(decimal.Parse(final, culture), saved.PromoPrice);
    }

    [Fact]
    public async Task CreateGet_StartsWithEmptyPromotion()
    {
        using var fixture = new Fixture([Product(1, 99.49m), Product(2, 150.79m, active: false)]);

        var model = Model(await fixture.Controller.PromotionCreate());

        Assert.Empty(model.ProductRows);
        Assert.Equal(0, fixture.Db.SaveCount);
    }

    [Fact]
    public async Task EditGet_ContainsOnlyIncludedRowsAndKeepsSnapshot()
    {
        var promotion = ExistingPromotion(original: 999.95m, promo: 99.49m);
        using var fixture = new Fixture([Product(1, 149.99m), Product(2, 150.79m)], promotion);
        fixture.Promotions.Setup(p => p.GetByNWithProductsAsync(promotion.N)).ReturnsAsync(promotion);

        var model = Model(await fixture.Controller.PromotionEdit(promotion.N));

        var existing = Assert.Single(model.ProductRows, r => r.ProductN == 1);
        Assert.True(existing.Included);
        Assert.Equal(149.99m, existing.CurrentPrice);
        Assert.Equal(999.95m, existing.OriginalPrice);
        Assert.Equal(99.49m, existing.PromoPrice);
        Assert.Single(model.ProductRows);
    }

    [Fact]
    public async Task CreatePost_UsesCatalogPriceAndExactSubmittedCentsIgnoringForgedSnapshotAndPercent()
    {
        using var fixture = new Fixture([Product(1, 999.95m)]);
        var model = Form(Row(1, promo: 99.49m, postedOriginal: 100000m));
        model.ProductRows[0].DiscountPercent = 1m;
        model.ProductRows[0].Note = "  Upholstery included  ";

        var result = await fixture.Controller.PromotionCreate(model);

        AssertPromotionRedirect(result);
        var saved = Assert.Single(fixture.Db.ChangeTracker.Entries<ProductPromotion>()).Entity;
        Assert.Equal(999.95m, saved.OriginalPrice);
        Assert.Equal(99.49m, saved.PromoPrice);
        Assert.Equal(90.051m, saved.DiscountPercent);
        Assert.Equal("Upholstery included", saved.Note);
        Assert.Equal(1, fixture.Db.SaveCount);
        Assert.Equal(Assert.Single(fixture.Db.ChangeTracker.Entries<Promotion>()).Entity.N, saved.PromotionN);
    }

    [Fact]
    public async Task CreatePost_PercentageMidpointRoundsAwayFromZeroWithoutChangingPromoPrice()
    {
        using var fixture = new Fixture([Product(1, 2000m)]);

        var result = await fixture.Controller.PromotionCreate(Form(Row(1, promo: 19.99m)));

        AssertPromotionRedirect(result);
        var saved = Assert.Single(fixture.Db.ChangeTracker.Entries<ProductPromotion>()).Entity;
        Assert.Equal(19.99m, saved.PromoPrice);
        Assert.Equal(99.001m, saved.DiscountPercent);
    }

    [Fact]
    public async Task EditPost_PreservesExistingSnapshotAfterCatalogPriceChanges()
    {
        var promotion = ExistingPromotion(original: 999.95m, promo: 99.49m);
        using var fixture = new Fixture([Product(1, 149.99m)], promotion);
        var model = Form(Row(1, promo: 199.49m, postedOriginal: 10000m));

        var result = await fixture.Controller.PromotionEdit(model);

        AssertPromotionRedirect(result);
        var saved = Assert.Single(promotion.ProductPromotions);
        Assert.Equal(999.95m, saved.OriginalPrice);
        Assert.Equal(199.49m, saved.PromoPrice);
        Assert.Equal(80.05m, saved.DiscountPercent);
        Assert.Equal(1, fixture.Db.SaveCount);
    }

    [Fact]
    public async Task EditPost_ExplicitRefreshUsesDatabaseCatalogPriceAndRecomputesDiscount()
    {
        var promotion = ExistingPromotion(original: 999.95m, promo: 99.49m);
        using var fixture = new Fixture([Product(1, 149.99m)], promotion);
        var row = Row(1, promo: 99.49m, postedOriginal: 10000m);
        row.RefreshOriginalPrice = true;

        var result = await fixture.Controller.PromotionEdit(Form(row));

        AssertPromotionRedirect(result);
        var saved = Assert.Single(promotion.ProductPromotions);
        Assert.Equal(149.99m, saved.OriginalPrice);
        Assert.Equal(99.49m, saved.PromoPrice);
        Assert.Equal(33.669m, saved.DiscountPercent);
    }

    [Fact]
    public async Task EditPost_NewProductUsesItsCurrentCatalogPrice()
    {
        var promotion = ExistingPromotion(original: 999.95m, promo: 99.49m);
        using var fixture = new Fixture([Product(1, 149.99m), Product(2, 150.79m)], promotion);
        var model = Form(Row(1, promo: 99.49m), Row(2, promo: 129.79m, postedOriginal: 10000m));

        var result = await fixture.Controller.PromotionEdit(model);

        AssertPromotionRedirect(result);
        var saved = Assert.Single(fixture.Db.ChangeTracker.Entries<ProductPromotion>(), e => e.Entity.ProductN == 2).Entity;
        Assert.Equal(150.79m, saved.OriginalPrice);
        Assert.Equal(129.79m, saved.PromoPrice);
        Assert.Equal(13.927m, saved.DiscountPercent);
    }

    public static TheoryData<bool, decimal> InvalidPrices => new()
    {
        { false, 0m }, { true, 0m },
        { false, -0.01m }, { true, -0.01m },
        { false, 100m }, { true, 100m },
        { false, 100.01m }, { true, 100.01m },
        { false, 99.499m }, { true, 99.499m },
    };

    [Theory]
    [MemberData(nameof(InvalidPrices))]
    public async Task Post_InvalidPriceReturnsValidationWithoutWriting(bool edit, decimal promoPrice)
    {
        var promotion = ExistingPromotion(original: 100m, promo: 80m);
        using var fixture = new Fixture([Product(1, 100m)], edit ? promotion : null);
        var model = Form(Row(1, promo: promoPrice, postedOriginal: 100000m));

        var result = await fixture.Post(model, edit);

        Assert.Same(model, Model(result));
        Assert.False(fixture.Controller.ModelState.IsValid);
        Assert.Contains(fixture.Controller.ModelState, e => e.Key.EndsWith(".PromoPrice") && e.Value!.Errors.Count > 0);
        Assert.Equal(0, fixture.Db.SaveCount);
        Assert.Equal(80m, Assert.Single(promotion.ProductPromotions).PromoPrice);
    }

    [Fact]
    public async Task EditPost_RefreshCannotTurnAStoredDiscountIntoMarkup()
    {
        var promotion = ExistingPromotion(original: 999.95m, promo: 199.49m);
        using var fixture = new Fixture([Product(1, 149.99m)], promotion);
        var row = Row(1, promo: 199.49m, postedOriginal: 10000m);
        row.RefreshOriginalPrice = true;

        var result = await fixture.Controller.PromotionEdit(Form(row));

        var model = Model(result);
        Assert.False(fixture.Controller.ModelState.IsValid);
        Assert.Equal(149.99m, Assert.Single(model.ProductRows).OriginalPrice);
        Assert.Equal(999.95m, Assert.Single(promotion.ProductPromotions).OriginalPrice);
        Assert.Equal(0, fixture.Db.SaveCount);
    }

    [Theory]
    [InlineData(false, "unknown")]
    [InlineData(true, "unknown")]
    [InlineData(false, "inactive")]
    [InlineData(true, "inactive")]
    [InlineData(false, "duplicate")]
    [InlineData(true, "duplicate")]
    public async Task Post_InvalidSelectedProductReturnsValidationWithoutWriting(bool edit, string kind)
    {
        var promotion = ExistingPromotion(original: 100m, promo: 80m);
        using var fixture = new Fixture([Product(1, 100m), Product(2, 120m, active: false)], edit ? promotion : null);
        var rows = kind switch
        {
            "unknown" => new[] { Row(999, promo: 50m) },
            "inactive" => new[] { Row(2, promo: 50m) },
            _ => new[] { Row(1, promo: 50m), Row(1, promo: 60m) },
        };

        var result = await fixture.Post(Form(rows), edit);

        Assert.IsType<ViewResult>(result);
        Assert.False(fixture.Controller.ModelState.IsValid);
        Assert.Equal(0, fixture.Db.SaveCount);
        Assert.Equal(80m, Assert.Single(promotion.ProductPromotions).PromoPrice);
    }

    [Fact]
    public async Task CreatePost_InvalidModelReloadsProductInfoAndAuthoritativePrice()
    {
        using var fixture = new Fixture([Product(1, 99.49m), Product(2, 150.79m)]);
        var model = Form(Row(1, promo: 79.49m, postedOriginal: 999m));
        fixture.Controller.ModelState.AddModelError(nameof(model.Name), "Name is required.");

        var result = await fixture.Controller.PromotionCreate(model);

        var returned = Model(result);
        var posted = Assert.Single(returned.ProductRows, r => r.ProductN == 1);
        Assert.Equal("Product 1", posted.ProductName);
        Assert.Equal(99.49m, posted.CurrentPrice);
        Assert.Equal(99.49m, posted.OriginalPrice);
        Assert.Equal(79.49m, posted.PromoPrice);
        Assert.Single(returned.ProductRows);
        Assert.Equal(0, fixture.Db.SaveCount);
    }

    [Fact]
    public async Task Picker_FiltersByCodeCategoryAndSubcategoryAndExcludesServices()
    {
        var first = Product(1, 123.45m); first.Sku = "000123"; first.CategoryN = 5;
        first.ProductSubCategories.Add(new ProductSubCategory { ProductN = 1, SubCategoryN = 8 });
        var service = Product(2, 20m); service.IsService = true; service.Sku = "000123-service";
        using var fixture = new Fixture([first, service, Product(3, 10m, active: false), Product(4, 50m)]);
        var result = Assert.IsType<PartialViewResult>(await fixture.Controller.PromotionProducts(search: "000123", categoryN: 5, subCategoryN: 8));
        var row = Assert.Single(Assert.IsType<AdminPromotionPickerViewModel>(result.Model).ProductRows);
        Assert.Equal(1, row.ProductN);
        Assert.Equal(123.45m, row.OriginalPrice);
        Assert.Equal(123.45m, row.PromoPrice);
        Assert.True(row.Included);
        var all = Assert.IsType<AdminPromotionPickerViewModel>(Assert.IsType<PartialViewResult>(await fixture.Controller.PromotionProducts()).Model);
        Assert.Equal(new[] { 1, 4 }, all.ProductRows.Select(r => r.ProductN));
        var mismatch = Assert.IsType<AdminPromotionPickerViewModel>(Assert.IsType<PartialViewResult>(await fixture.Controller.PromotionProducts(categoryN: 6, subCategoryN: 8)).Model);
        Assert.Empty(mismatch.ProductRows);
        Assert.Equal(0, fixture.Db.SaveCount);
    }

    [Fact]
    public async Task Picker_PagesDeterministicallyAndRestoresSavedSnapshot()
    {
        var promotion = ExistingPromotion(200m, 150m);
        using var fixture = new Fixture(Enumerable.Range(1, 21).Select(n => new Product { N = n, Name = "Same", Price = 300m }).ToArray(), promotion);
        var first = Assert.IsType<AdminPromotionPickerViewModel>(Assert.IsType<PartialViewResult>(await fixture.Controller.PromotionProducts(promotionN: 7)).Model);
        Assert.Equal(20, first.ProductRows.Count); Assert.True(first.HasNext);
        Assert.Equal(200m, first.ProductRows[0].OriginalPrice); Assert.Equal(150m, first.ProductRows[0].PromoPrice);
        var second = Assert.IsType<AdminPromotionPickerViewModel>(Assert.IsType<PartialViewResult>(await fixture.Controller.PromotionProducts(page: 2)).Model);
        Assert.Equal(21, Assert.Single(second.ProductRows).ProductN); Assert.False(second.HasNext);
    }

    [Fact]
    public async Task Picker_RejectsInvalidRequestsAndMissingPromotion()
    {
        using var fixture = new Fixture([]);
        Assert.IsType<BadRequestResult>(await fixture.Controller.PromotionProducts(page: 0));
        Assert.IsType<BadRequestResult>(await fixture.Controller.PromotionProducts(page: int.MaxValue));
        Assert.IsType<BadRequestResult>(await fixture.Controller.PromotionProducts(search: new string('x', 201)));
        Assert.IsType<NotFoundResult>(await fixture.Controller.PromotionProducts(promotionN: 123));
    }

    [Fact]
    public async Task FailedPost_PreservesOrderMissingRowsAndFieldErrors()
    {
        using var fixture = new Fixture([Product(1, 100m), Product(2, 150m)]);
        var vm = Form(Row(2, 90m), Row(999, 40m), Row(1, 75m));
        vm.ProductRows[0].Note = "Draft";
        fixture.Controller.ModelState.SetModelValue("ProductRows[2].PromoPrice", "invalid", "invalid");
        fixture.Controller.ModelState.AddModelError("ProductRows[2].PromoPrice", "Invalid number");
        var returned = Model(await fixture.Controller.PromotionCreate(vm));
        Assert.Equal(new[] { 2, 999, 1 }, returned.ProductRows.Select(r => r.ProductN));
        Assert.Equal("Draft", returned.ProductRows[0].Note);
        Assert.False(returned.ProductRows[1].IsAvailable);
        Assert.Equal("invalid", fixture.Controller.ModelState["ProductRows[2].PromoPrice"]!.AttemptedValue);
        Assert.Equal(0, fixture.Db.SaveCount);
    }

    [Fact]
    public async Task EditGet_ShowsInactiveIncludedProductInsteadOfSilentlyDroppingIt()
    {
        var promotion = ExistingPromotion(100m, 80m);
        using var fixture = new Fixture([Product(1, 100m, active: false)], promotion);
        fixture.Promotions.Setup(p => p.GetByNWithProductsAsync(7)).ReturnsAsync(promotion);
        var row = Assert.Single(Model(await fixture.Controller.PromotionEdit(7)).ProductRows);
        Assert.False(row.IsAvailable); Assert.Equal(80m, row.PromoPrice);
    }

    [Fact]
    public async Task Post_RejectsServiceProductsAndOversizedNotes()
    {
        var service = Product(1, 100m); service.IsService = true;
        using var fixture = new Fixture([service, Product(2, 100m)]);
        var vm = Form(Row(1, 80m), Row(2, 80m)); vm.ProductRows[1].Note = new string('x', 501);
        Assert.IsType<ViewResult>(await fixture.Controller.PromotionCreate(vm));
        Assert.NotEmpty(fixture.Controller.ModelState["ProductRows[0].Included"]!.Errors);
        Assert.NotEmpty(fixture.Controller.ModelState["ProductRows[1].Note"]!.Errors);
        Assert.Equal(0, fixture.Db.SaveCount);
    }

    [Fact]
    public async Task ConflictPreview_UsesInclusiveDatesAndExcludesThePromotionBeingEdited()
    {
        var existing = ExistingPromotion(100m, 90m);
        using var fixture = new Fixture([Product(1, 100m), Product(2, 100m)], existing);
        var start = existing.EndDate;
        var end = start.AddDays(1);
        var result = Assert.IsType<JsonResult>(await fixture.Controller.PromotionConflicts(0, start, end, [1, 2, 1]));
        var conflict = Assert.Single(Assert.IsType<Dictionary<int, string>>(result.Value));
        Assert.Equal(1, conflict.Key);
        Assert.Equal(existing.Name, conflict.Value);
        var edit = Assert.IsType<JsonResult>(await fixture.Controller.PromotionConflicts(existing.N, start, end, [1]));
        Assert.Empty(Assert.IsType<Dictionary<int, string>>(edit.Value));
        var later = Assert.IsType<JsonResult>(await fixture.Controller.PromotionConflicts(0, end, end, [1]));
        Assert.Empty(Assert.IsType<Dictionary<int, string>>(later.Value));
        Assert.IsType<BadRequestResult>(await fixture.Controller.PromotionConflicts(0, end, start, [1]));
        Assert.Equal(0, fixture.Db.SaveCount);
    }

    private static Product Product(int n, decimal price, bool active = true)
        => new() { N = n, Name = $"Product {n}", Price = price, IsActive = active };

    private static Promotion ExistingPromotion(decimal original, decimal promo)
    {
        var promotion = new Promotion
        {
            N = 7, Name = "Existing", StartDate = new DateTime(2026, 9, 1), EndDate = new DateTime(2026, 10, 1),
        };
        promotion.ProductPromotions.Add(new ProductPromotion
        {
            ProductN = 1, PromotionN = promotion.N, Promotion = promotion,
            OriginalPrice = original, PromoPrice = promo, DiscountPercent = 20m,
        });
        return promotion;
    }

    private static AdminPromotionProductRowViewModel Row(int n, decimal promo, decimal postedOriginal = 100m)
        => new() { ProductN = n, Included = true, OriginalPrice = postedOriginal, PromoPrice = promo, DiscountPercent = 1m };

    private static AdminPromotionFormViewModel Form(params AdminPromotionProductRowViewModel[] rows)
        => new()
        {
            N = 7, Name = "September offers", StartDate = new DateTime(2026, 9, 1),
            EndDate = new DateTime(2026, 10, 1), ProductRows = rows.ToList(),
        };

    private static AdminPromotionFormViewModel Model(IActionResult result)
        => Assert.IsType<AdminPromotionFormViewModel>(Assert.IsType<ViewResult>(result).Model);

    private static void AssertPromotionRedirect(IActionResult result)
        => Assert.Equal(nameof(AdminController.Promotions), Assert.IsType<RedirectToActionResult>(result).ActionName);

    private sealed class Fixture : IDisposable
    {
        private readonly StaffAccessTestContext _identityDb = new();
        private readonly ServiceProvider _services;
        public PromotionTestContext Db { get; }
        public Mock<IPromotionRepository> Promotions { get; } = new(MockBehavior.Strict);
        public AdminController Controller { get; }

        public Fixture(Product[] products, Promotion? promotion = null)
        {
            Db = new PromotionTestContext(products, promotion == null ? [] : [promotion]);
            _services = _identityDb.AddServices(new ServiceCollection()).BuildServiceProvider();
            var http = new DefaultHttpContext { RequestServices = _services, User = StaffAccessTestContext.Principal() };
            var categories = new Mock<ICategoryRepository>(MockBehavior.Strict);
            categories.Setup(c => c.GetAllWithSubCategoriesAsync()).ReturnsAsync(Array.Empty<Category>());
            Controller = new AdminController(Db, _identityDb,
                Mock.Of<IProductRepository>(MockBehavior.Strict), categories.Object,
                Mock.Of<IOrderRepository>(MockBehavior.Strict), Mock.Of<IHeroSlideRepository>(MockBehavior.Strict),
                Promotions.Object, Mock.Of<IUserService>(MockBehavior.Strict), NullLogger<AdminController>.Instance,
                Mock.Of<IWebHostEnvironment>(MockBehavior.Strict))
            {
                ControllerContext = new ControllerContext { HttpContext = http },
                TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>()),
            };
        }

        public Task<IActionResult> Post(AdminPromotionFormViewModel model, bool edit)
            => edit ? Controller.PromotionEdit(model) : Controller.PromotionCreate(model);

        public void Dispose()
        {
            _services.Dispose();
            Db.Dispose();
            _identityDb.Dispose();
        }
    }
}
