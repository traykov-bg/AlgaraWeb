using System.Security.Claims;
using Algara.Data.Models;
using Algara.Data.Repositories;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.Controllers;
using Algara.Web.Services.CatalogTransfer;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Algara.UnitTests.Controllers;

// Real SQL/HTTP covers commit atomicity, authoritative permission recheck and antiforgery.
public class CatalogTransferControllerTests
{
    [Fact]
    public async Task ExportAndUnchangedPreviewLeaveProductUntouched()
    {
        var product = Product();
        using var f = new Fixture(product);
        var bytes = Assert.IsType<FileContentResult>(await f.Controller.CatalogExport()).FileContents;
        var sheets = CatalogXlsx.Read(new MemoryStream(bytes));
        Assert.True(sheets.Single(s => s.Name == "Служебни данни").Hidden);
        Assert.All(sheets.Where(s => !s.Hidden), sheet => Assert.DoesNotContain(sheet.Headers,
            h => h.Contains("ID", StringComparison.Ordinal) || h.Contains("RowVersion", StringComparison.Ordinal)));
        var products = sheets.Single(s => s.Name == "Продукти");
        Assert.Equal("000007", products.Rows[0][products.Headers.ToList().IndexOf("Артикулен код")]);
        Assert.Equal("Да", products.Rows[0][products.Headers.ToList().IndexOf("Активен")]);
        Assert.Equal("", products.Rows[0][products.Headers.ToList().IndexOf("Услуга")]);
        var preview = Model(await f.Controller.CatalogPreviewFile(File(bytes)));
        Assert.Empty(preview.Errors);
        Assert.Empty(preview.Changes);
        Assert.Equal(1, preview.Unchanged);
        Assert.Null(preview.PreviewId);
        Assert.Equal("Стол", product.Name);
        f.Repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task EditedWorkbookOnlyPreviewsAndRequiresFieldConsentAndReason()
    {
        var product = Product();
        using var f = new Fixture(product);
        var sheets = CatalogWorkbook.Export([product], false);
        var preview = Model(await f.Controller.CatalogPreviewFile(File(Edit(sheets, "Продукти", "Наименование", "Нов стол"))));
        Assert.Empty(preview.Errors);
        Assert.NotNull(preview.PreviewId);
        Assert.Contains(preview.Changes, c => c.Before == "Стол" && c.After == "Нов стол");
        Assert.Equal("Стол", product.Name);
        var retained = Model(await f.Controller.CatalogCommit(preview.PreviewId, "", false));
        Assert.Equal(preview.PreviewId, retained.PreviewId);
        Assert.NotEmpty(f.Controller.ModelState[nameof(retained.Reason)]!.Errors);
        Assert.NotEmpty(f.Controller.ModelState[nameof(retained.Agreement)]!.Errors);
        Assert.Equal(preview.Changes.Count, retained.Changes.Count);
        f.Repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExportVersionChangedBeforeUploadRejectsEntirePreview()
    {
        var product = Product();
        using var f = new Fixture(product);
        var bytes = Edit(CatalogWorkbook.Export([product], false), "Продукти", "Цена (€)", "222.50");
        product.RowVersion = [0, 0, 0, 0, 0, 0, 0, 2];
        var preview = Model(await f.Controller.CatalogPreviewFile(File(bytes)));
        Assert.NotEmpty(preview.Errors);
        Assert.Null(preview.PreviewId);
        Assert.Equal(100m, product.Price);
        f.Repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task PreviewTokenCannotBeUsedByAnotherActor()
    {
        using var f = new Fixture(Product());
        var preview = Model(await f.Controller.CatalogPreviewFile(File(Edit(CatalogWorkbook.Export([Product()], false), "Продукти", "Наименование", "Нов стол"))));
        Assert.NotNull(preview.PreviewId);
        f.Controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "different-actor")], "fixture"));
        var rejected = Model(await f.Controller.CatalogCommit(preview.PreviewId, "Проверка", true));
        Assert.NotEmpty(rejected.Errors);
        Assert.Null(rejected.PreviewId);
        f.Repository.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("changed.xls")]
    [InlineData("changed.csv")]
    public async Task UnsupportedFilesHaveNoPreview(string filename)
    {
        using var f = new Fixture(Product());
        var bytes = CatalogXlsx.Write(CatalogWorkbook.Export([Product()], false));
        var preview = Model(await f.Controller.CatalogPreviewFile(File(bytes, filename)));
        Assert.NotEmpty(preview.Errors);
        Assert.Null(preview.PreviewId);
        f.Repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ActiveWarehouseKeepsCatalogTransferAndRedirectsOldStockRequestsToExcel()
    {
        var product = Product();
        using var f = new Fixture(product);
        Assert.False(Model(await f.Controller.CatalogTransfer(true)).InventoryExcel);
        f.ActivateWarehouse();
        var catalog = Model(await f.Controller.CatalogTransfer());
        Assert.False(catalog.Stock);
        Assert.True(catalog.InventoryExcel);
        foreach (var result in new[]
        {
            await f.Controller.CatalogTransfer(true),
            await f.Controller.CatalogExport(true),
            await f.Controller.CatalogPreviewFile(null, true)
        })
        {
            var redirect = Assert.IsType<RedirectToActionResult>(result);
            Assert.Equal("AdminInventoryExcel", redirect.ControllerName);
            Assert.Equal("Index", redirect.ActionName);
            Assert.True(Assert.IsType<bool>(redirect.RouteValues!["excel"]));
        }
        Assert.Contains("не е приложен", Assert.IsType<string>(f.Controller.TempData["Error"]));
        Assert.Equal(10, product.StockQuantity);
        f.Repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task StockImportRequiresSeparateStockPermissionBeforeReadingFile()
    {
        using var f = new Fixture(new StaffAccessTestContext(StaffRoles.CatalogEditor,
            [PermissionCatalog.Products.View, PermissionCatalog.Products.Import]), Product());
        Assert.IsType<ForbidResult>(await f.Controller.CatalogPreviewFile(null, true));
        f.Repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task PriceChangesRequirePricePermissionDespiteImportGrant()
    {
        using var f = new Fixture(new StaffAccessTestContext(StaffRoles.CatalogEditor,
            [PermissionCatalog.Products.View, PermissionCatalog.Products.Import, PermissionCatalog.Products.Edit]), Product());
        var bytes = Edit(CatalogWorkbook.Export([Product()], false), "Продукти", "Цена (€)", "222.50");
        var preview = Model(await f.Controller.CatalogPreviewFile(File(bytes)));
        Assert.NotEmpty(preview.Errors);
        Assert.Null(preview.PreviewId);
        f.Repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task CategoryAndSubcategoryNamesResolveWithoutTechnicalColumns()
    {
        var category = new Category { N = 30, Name = "Мека мебел", IsActive = true };
        var subcategory = new SubCategory { N = 31, CategoryN = 30, Name = "Дивани", IsActive = true };
        var product = Product();
        using var f = new Fixture(product, [category], [subcategory]);
        var bytes = Assert.IsType<FileContentResult>(await f.Controller.CatalogExport()).FileContents;
        bytes = Edit(CatalogXlsx.Read(new MemoryStream(bytes)), "Продукти", "Категория", "  мека   МЕБЕЛ  ");
        bytes = Edit(CatalogXlsx.Read(new MemoryStream(bytes)), "Продукти", "Подкатегории", "Дивани");
        var preview = Model(await f.Controller.CatalogPreviewFile(File(bytes)));
        Assert.Empty(preview.Errors);
        Assert.NotNull(preview.PreviewId);
        Assert.Contains(preview.Changes, c => c.Field == "Категория" && c.After == "Мека мебел");
        Assert.Contains(preview.Changes, c => c.Field.StartsWith("Подкатегории", StringComparison.Ordinal) && c.After == "Дивани");
        Assert.DoesNotContain(preview.Changes, c => c.After is "30" or "31" || c.Field.Contains("№", StringComparison.Ordinal));
        Assert.Null(product.CategoryN);
        Assert.Empty(product.ProductSubCategories);
        f.Repository.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("Категория", "Мека мебл")]
    [InlineData("Подкатегории", "Дивнии")]
    public async Task MisspelledCategoryNamesReportVisibleColumnAndRow(string field, string value)
    {
        var category = new Category { N = 30, Name = "Мека мебел", IsActive = true };
        var subcategory = new SubCategory { N = 31, CategoryN = 30, Name = "Дивани", IsActive = true };
        var product = Product(); product.CategoryN = category.N; product.Category = category;
        using var f = new Fixture(product, [category], [subcategory]);
        var bytes = Assert.IsType<FileContentResult>(await f.Controller.CatalogExport()).FileContents;
        var preview = Model(await f.Controller.CatalogPreviewFile(File(Edit(CatalogXlsx.Read(new MemoryStream(bytes)), "Продукти", field, value))));
        Assert.Null(preview.PreviewId);
        Assert.Contains(preview.Errors, e => e.Contains("Продукти") && e.Contains("ред 2") && e.Contains(field));
        f.Repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AmbiguousCategoryNameCannotPickArbitraryCategory()
    {
        using var f = new Fixture(Product(), [new() { N = 30, Name = "Мебели" }, new() { N = 40, Name = " МЕБЕЛИ " }], []);
        var bytes = Assert.IsType<FileContentResult>(await f.Controller.CatalogExport()).FileContents;
        var preview = Model(await f.Controller.CatalogPreviewFile(File(Edit(CatalogXlsx.Read(new MemoryStream(bytes)), "Продукти", "Категория", "мебели"))));
        Assert.Null(preview.PreviewId);
        Assert.Contains(preview.Errors, e => e.Contains("Категория"));
        f.Repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task MissingHiddenMetadataRejectsImportInsteadOfDroppingStaleWriteProtection()
    {
        using var f = new Fixture(Product());
        var sheets = CatalogWorkbook.Export([Product()], false).Where(s => !s.Hidden).ToList();
        var preview = Model(await f.Controller.CatalogPreviewFile(File(CatalogXlsx.Write(sheets))));
        Assert.Null(preview.PreviewId);
        Assert.NotEmpty(preview.Errors);
        f.Repository.VerifyNoOtherCalls();
    }

    private static Product Product() => new() { N = 7, Sku = "000007", Name = "Стол", Price = 100m, StockQuantity = 10,
        RowVersion = [0, 0, 0, 0, 0, 0, 0, 1] };
    private static CatalogTransferViewModel Model(IActionResult result)
        => Assert.IsType<CatalogTransferViewModel>(Assert.IsType<ViewResult>(result).Model);
    private static IFormFile File(byte[] bytes, string name = "edited.xlsx") => new FormFile(new MemoryStream(bytes), 0, bytes.Length, "file", name);
    private static byte[] Edit(IReadOnlyList<CatalogSheet> sheets, string sheetName, string header, string value)
        => CatalogXlsx.Write(sheets.Select(s => s.Name != sheetName ? s : s with
        {
            Rows = s.Rows.Select((r, i) => (IReadOnlyList<string>)(i == 0
                ? r.Select((v, c) => c == s.Headers.ToList().IndexOf(header) ? value : v).ToArray() : r)).ToArray()
        }).ToList());

    private sealed class Fixture : IDisposable
    {
        private readonly StaffAccessTestContext _identity;
        private readonly ServiceProvider _services;
        private readonly ProductAdminTestContext _shop;
        public Mock<IProductRepository> Repository { get; } = new(MockBehavior.Strict);
        public AdminController Controller { get; }
        public void ActivateWarehouse() => _shop.ActivateWarehouse(4);
        public Fixture(params Product[] products) : this(new StaffAccessTestContext(), products) { }
        public Fixture(Product product, Category[] categories, SubCategory[] subcategories)
            : this(new StaffAccessTestContext(), [product], categories, subcategories) { }
        public Fixture(StaffAccessTestContext identity, params Product[] products) : this(identity, products, [], []) { }
        private Fixture(StaffAccessTestContext identity, Product[] products, Category[] categories, SubCategory[] subcategories)
        {
            _identity = identity;
            _shop = new ProductAdminTestContext(products, categories, subcategories);
            var services = new ServiceCollection();
            identity.AddServices(services);
            _services = services.BuildServiceProvider();
            var http = new DefaultHttpContext { RequestServices = _services, User = StaffAccessTestContext.Principal("admin") };
            Controller = new AdminController(_shop, identity, Repository.Object, Mock.Of<ICategoryRepository>(MockBehavior.Strict),
                Mock.Of<IOrderRepository>(MockBehavior.Strict), Mock.Of<IHeroSlideRepository>(MockBehavior.Strict),
                Mock.Of<IPromotionRepository>(MockBehavior.Strict), Mock.Of<IUserService>(MockBehavior.Strict),
                NullLogger<AdminController>.Instance, Mock.Of<IWebHostEnvironment>())
            {
                ControllerContext = new ControllerContext { HttpContext = http },
                TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>())
            };
        }
        public void Dispose() { _services.Dispose(); _shop.Dispose(); _identity.Dispose(); }
    }
}
