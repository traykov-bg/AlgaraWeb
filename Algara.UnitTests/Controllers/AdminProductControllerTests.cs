using System.Security.Claims;
using System.Text.Json;
using Algara.Web.Services;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.DependencyInjection;
using Algara.Data.Models;
using Algara.Data.Repositories;
using Algara.Identity.Data;
using Algara.Identity.Authorization;
using Algara.Web.Controllers;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SkiaSharp;

namespace Algara.UnitTests.Controllers;

// Direct calls cover controller decisions and graph mutations. MVC binding, attributes,
// authorization, database constraints and rendered forms are separate integration checks.
public sealed class AdminProductControllerTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task WarehouseSimpleProductEditPreservesStockAndRespectsWarehousePermissions(bool view, bool inventory)
    {
        var product = Existing();
        product.StockQuantity = 84;
        var grants = new List<string> { "Products.View", "Products.Edit" };
        if (view) grants.Add("Warehouse.View");
        if (inventory) grants.Add("Warehouse.Inventory");
        using var fixture = new Fixture(new StaffAccessTestContext(StaffRoles.CatalogEditor, grants), product);
        fixture.Db.ActivateWarehouse(4, new StoreStock
        {
            ProductN = product.N, Quantity = 20, ReservedQuantity = 7,
            Store = new Store { Partner = new Partner { CompanyPartnerN = 4, Company = new Partner { N = 4 } } }
        });
        var form = Model(await fixture.Controller.ProductEdit(product.N));
        Assert.True(form.WarehouseActive);
        Assert.Equal(view && inventory, form.CanOpenInventory);
        Assert.Null(form.StockQuantity);
        Assert.Equal(new ProductStockDisplay(13, view ? 20 : null, view ? 7 : null), form.WarehouseStock);
        form.Name = "Edited";
        Redirect(await fixture.Controller.ProductEdit(form));
        Assert.Equal("Edited", product.Name);
        Assert.Equal(84, product.StockQuantity);
    }

    [Fact]
    public async Task WarehouseRejectsSimpleStockAndKindChangeThatWouldClearLegacyQuantity()
    {
        var product = Existing();
        product.StockQuantity = 22;
        using var fixture = new Fixture(product);
        fixture.Db.ActivateWarehouse(4);
        var form = Model(await fixture.Controller.ProductEdit(product.N));
        form.StockQuantity = 33;
        form.OptionKind = ProductOptionKind.Color;
        Assert.IsType<ViewResult>(await fixture.Controller.ProductEdit(form));
        AssertError(fixture, string.Empty);
        AssertError(fixture, nameof(form.OptionKind));
        Assert.Equal(22, product.StockQuantity);
        Assert.Empty(fixture.Updated);
    }

    [Fact]
    public async Task OrderModeDefaultsToStockAndIsIndependentOfIndividualCustomization()
    {
        using var fixture = new Fixture();
        var form = Model(await fixture.Controller.ProductCreate());
        Assert.Equal(ProductOrderMode.StockOnly, form.OrderMode);
        form.Name = "Standard";
        form.Price = 80;
        form.OrderMode = ProductOrderMode.AllowManufacture;
        form.ManufacturingDays = 15;
        Redirect(await fixture.Controller.ProductCreate(form));
        var saved = Assert.Single(fixture.Added);
        Assert.Equal(15, saved.ManufacturingDays);
        Assert.Equal(ProductOrderMode.AllowManufacture, saved.OrderMode);
        Assert.False(saved.IsUpholstered || saved.IsCustomizable);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProductModeSurvivesEditsAndCanRequireAnInquiryEvenWhenInStock(bool warehouse)
    {
        var product = Existing();
        product.OrderMode = ProductOrderMode.AllowManufacture;
        product.StockQuantity = 4;
        using var fixture = new Fixture(product);
        if (warehouse) fixture.Db.ActivateWarehouse(4);
        var form = Model(await fixture.Controller.ProductEdit(product.N));
        Assert.Equal(product.OrderMode, form.OrderMode);
        form.OrderMode = ProductOrderMode.InquiryOnly;
        Redirect(await fixture.Controller.ProductEdit(form));
        Assert.Equal(ProductOrderMode.InquiryOnly, product.OrderMode);
        Assert.Equal(4, product.StockQuantity);
    }

    [Fact]
    public async Task InvalidOrderModeCannotBeSaved()
    {
        var product = Existing();
        using var fixture = new Fixture(product);
        var form = Form(product.N);
        form.OrderMode = (ProductOrderMode)99;
        Model(await fixture.Controller.ProductEdit(form));
        AssertError(fixture, nameof(form.OrderMode));
        Assert.Empty(fixture.Updated);
        Assert.Equal(ProductOrderMode.StockOnly, product.OrderMode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangingHowProductsCanBeOrderedRequiresStockPermission(bool warehouse)
    {
        var product = Existing();
        product.OrderMode = ProductOrderMode.InquiryOnly;
        using var fixture = new Fixture(new StaffAccessTestContext(StaffRoles.CatalogEditor,
            ["Products.View", "Products.Edit", "Products.Create", "Products.ChangePrice"]), product);
        if (warehouse) fixture.Db.ActivateWarehouse(4);
        var form = Model(await fixture.Controller.ProductEdit(product.N));
        form.OrderMode = ProductOrderMode.StockOnly;
        Assert.IsType<ForbidResult>(await fixture.Controller.ProductEdit(form));
        Assert.Equal(ProductOrderMode.InquiryOnly, product.OrderMode);
        Assert.Empty(fixture.Updated);
        var create = Form();
        create.OrderMode = ProductOrderMode.AllowManufacture;
        Assert.IsType<ForbidResult>(await fixture.Controller.ProductCreate(create));
        Assert.Empty(fixture.Added);
        form.OrderMode = product.OrderMode;
        form.Name = "New name";
        Redirect(await fixture.Controller.ProductEdit(form));
        Assert.Equal(ProductOrderMode.InquiryOnly, product.OrderMode);
    }

    [Fact]
    public async Task EditingFromAnOlderFormCannotResetTheOrderMode()
    {
        var product = Existing();
        product.OrderMode = ProductOrderMode.AllowManufacture;
        product.ManufacturingDays = 12;
        using var fixture = new Fixture(product);
        fixture.Controller.Request.ContentType = "application/x-www-form-urlencoded";
        var form = Form(product.N);
        Redirect(await fixture.Controller.ProductEdit(form));
        Assert.Equal(ProductOrderMode.AllowManufacture, product.OrderMode);
        Assert.Equal(12, product.ManufacturingDays);
    }

    [Fact]
    public async Task ManufacturingOverrideCanReturnToTheDefault()
    {
        var product = Existing();
        product.OrderMode = ProductOrderMode.AllowManufacture;
        product.ManufacturingDays = 25;
        using var fixture = new Fixture(product);
        var form = Model(await fixture.Controller.ProductEdit(product.N));
        Assert.Equal(25, form.ManufacturingDays);
        form.ManufacturingDays = null;
        Redirect(await fixture.Controller.ProductEdit(form));
        Assert.Null(product.ManufacturingDays);
    }

    [Fact]
    public async Task ChangingOnlyManufacturingDurationStillRequiresStockPermission()
    {
        var product = Existing();
        product.OrderMode = ProductOrderMode.AllowManufacture;
        using var fixture = new Fixture(new StaffAccessTestContext(StaffRoles.CatalogEditor,
            ["Products.View", "Products.Edit", "Products.Create", "Products.ChangePrice"]), product);
        var form = Model(await fixture.Controller.ProductEdit(product.N));
        form.ManufacturingDays = 25;
        Assert.IsType<ForbidResult>(await fixture.Controller.ProductEdit(form));
        Assert.Null(product.ManufacturingDays);
        Assert.Empty(fixture.Updated);
    }

    [Fact]
    public async Task ServiceCreateGetSelectsAdministrativeService()
    {
        using var fixture = new Fixture();
        Assert.True(Model(await fixture.Controller.ProductCreate(service: true)).IsService);
    }

    [Fact]
    public async Task ServiceCreateAllowsZeroAndIgnoresForgedPhysicalInputsWithoutExtraPermissions()
    {
        using var fixture = new Fixture(new StaffAccessTestContext(StaffRoles.CatalogEditor,
            [PermissionCatalog.Products.View, PermissionCatalog.Products.Create, PermissionCatalog.Products.ChangePrice]));
        var form = Form();
        form.IsService = true;
        form.Price = 0;
        form.StockQuantity = 100;
        form.OrderMode = ProductOrderMode.AllowManufacture;
        form.ManufacturingDays = 25;
        form.OptionKind = ProductOptionKind.Fabric;
        form.WidthCm = 42;
        form.Materials = "Irrelevant";
        form.IsStaffOnly = form.IsCustomizable = form.IsFeatured = true;
        form.AllowsCourier = form.UseCatalogDimensionsForShipping = true;
        form.ShippingParcels = [new() { WeightKg = -2 }];
        form.Variants = [new() { CatalogColorN = -1, StockQuantity = 50, Surcharge = 100 }];
        form.FabricSurcharges = [new() { FabricN = -1, Surcharge = 100 }];
        fixture.Controller.ModelState.AddModelError(nameof(form.WidthCm), "Invalid posted dimension");
        fixture.Controller.ModelState.AddModelError(nameof(form.OrderMode), "Unexpected service order mode");
        fixture.Controller.ModelState.AddModelError(nameof(form.ManufacturingDays), "Unexpected service duration");
        fixture.Controller.ModelState.AddModelError("ShippingParcels[0].WeightKg", "Invalid posted parcel");

        Redirect(await fixture.Controller.ProductCreate(form));

        var saved = Assert.Single(fixture.Added);
        Assert.True(saved.IsService);
        Assert.Equal(0, saved.Price);
        Assert.Null(saved.ManufacturingDays);
        Assert.Null(saved.StockQuantity);
        Assert.Null(saved.WidthCm);
        Assert.Null(saved.Materials);
        Assert.Equal(ProductOptionKind.None, saved.OptionKind);
        Assert.Equal(ProductOrderMode.StockOnly, saved.OrderMode);
        Assert.False(saved.IsUpholstered || saved.IsCustomizable || saved.IsFeatured || saved.IsStaffOnly);
        Assert.False(saved.AllowsCourier || saved.UseCatalogDimensionsForShipping);
        Assert.Empty(saved.Variants);
        Assert.Empty(saved.FabricSurcharges);
        Assert.Empty(saved.ShippingParcels);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingProductTypeCannotBeChanged(bool service)
    {
        var saved = Existing();
        saved.IsService = service;
        using var fixture = new Fixture(saved);
        var form = Form(saved.N);
        form.IsService = !service;

        Model(await fixture.Controller.ProductEdit(form));

        AssertError(fixture, nameof(form.IsService));
        Assert.Equal(service, saved.IsService);
        Assert.Equal(service, form.IsService);
        Assert.Empty(fixture.Updated);
    }

    [Fact]
    public async Task ServiceEditRoundTripPreservesTypeAndChecksVersion()
    {
        var saved = Existing();
        saved.IsService = true;
        saved.RowVersion = [1, 2, 3];
        using var fixture = new Fixture(saved);
        var form = Model(await fixture.Controller.ProductEdit(saved.N));
        Assert.True(form.IsService);
        Assert.Equal(Convert.ToBase64String(saved.RowVersion), form.RowVersion);
        form.Price = 0;
        Redirect(await fixture.Controller.ProductEdit(form));
        Assert.Equal(0, saved.Price);
        Assert.True(saved.IsService);
    }

    [Fact]
    public async Task RegisteredServiceCannotBeDeactivatedThroughEditOrToggle()
    {
        var saved = Existing();
        saved.IsService = true;
        using var fixture = new Fixture(saved);
        fixture.Db.ServiceRegisters.Add(new() { Register = ServiceProductRoles.Assembly, ProductN = saved.N });
        var form = Form(saved.N);
        form.IsService = true;
        form.IsActive = false;
        Model(await fixture.Controller.ProductEdit(form));
        AssertError(fixture, nameof(form.IsActive));
        Assert.True(saved.IsActive);
        Assert.Empty(fixture.Updated);

        Redirect(await fixture.Controller.ProductToggle(saved.N));
        Assert.NotNull(fixture.Controller.TempData["Error"]);
        Assert.True(saved.IsActive);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, -1)]
    [InlineData(true, 0.001)]
    public async Task InvalidPricesAreRejectedByControllerWithoutMvc(bool service, double price)
    {
        using var fixture = new Fixture();
        var form = Form();
        form.IsService = service;
        form.Price = (decimal)price;
        Model(await fixture.Controller.ProductCreate(form));
        AssertError(fixture, nameof(form.Price));
        Assert.Empty(fixture.Added);
    }

    [Fact]
    public async Task ShippingCreateStoresSeparateParcelDataAndExplicitEligibility()
    {
        using var fixture = new Fixture();
        var form = Form();
        form.AllowsCourier = true;
        form.ShippingParcels =
        [
            new() { WeightKg = 1.125m, WidthCm = 10, HeightCm = 20, DepthCm = 30 },
            new() { WeightKg = 2.555m, WidthCm = 40, HeightCm = 50, DepthCm = 60 }
        ];
        Redirect(await fixture.Controller.ProductCreate(form));
        var product = Assert.Single(fixture.Added);
        Assert.True(product.AllowsCourier);
        Assert.False(product.UseCatalogDimensionsForShipping);
        Assert.Equal([1, 2], product.ShippingParcels.Select(p => p.Position));
        Assert.True(ProductShippingRules.TryGetParcels(product, out var parcels));
        Assert.Equal(2.555m, parcels[1].WeightKg);
        Assert.Equal(40m, parcels[1].WidthCm);
    }

    [Fact]
    public async Task ShippingConfirmedCatalogDimensionsRoundTripWithoutCopyingDimensions()
    {
        var product = Existing();
        product.AllowsCourier = true;
        product.UseCatalogDimensionsForShipping = true;
        product.WidthCm = 10; product.HeightCm = 20; product.DepthCm = 30;
        product.ShippingParcels.Add(new() { N = 123, Position = 1, ProductN = product.N, WeightKg = 2.125m });
        using var fixture = new Fixture(product);
        var form = Model(await fixture.Controller.ProductEdit(product.N));
        Assert.True(form.AllowsCourier);
        Assert.True(form.UseCatalogDimensionsForShipping);
        Assert.Equal(2.125m, Assert.Single(form.ShippingParcels).WeightKg);
        Assert.Null(form.ShippingParcels[0].WidthCm);
        form.ShippingParcels[0].WeightKg = 3.5m;
        Redirect(await fixture.Controller.ProductEdit(form));
        Assert.Equal(123, Assert.Single(product.ShippingParcels).N);
        Assert.Equal(3.5m, product.ShippingParcels.Single().WeightKg);
    }

    [Fact]
    public async Task ShippingIncompleteCourierDataCannotSaveOrChangeExistingProduct()
    {
        var product = Existing();
        using var fixture = new Fixture(product);
        var form = Form(product.N);
        form.AllowsCourier = true;
        form.ShippingParcels = [new() { WeightKg = 1, WidthCm = 1, HeightCm = 1 }];
        Assert.Same(form, Model(await fixture.Controller.ProductEdit(form)));
        AssertError(fixture, "ShippingParcels[0].DepthCm");
        Assert.Empty(fixture.Updated);
        Assert.False(product.AllowsCourier);
        Assert.Empty(product.ShippingParcels);
    }

    [Fact]
    public async Task ShippingRemovalAndUpdatePreserveRetainedRowIdentity()
    {
        var product = Existing();
        product.ShippingParcels =
        [
            new() { N = 123, Position = 1, WeightKg = 1, WidthCm = 10, HeightCm = 20, DepthCm = 30 },
            new() { N = 124, Position = 2, WeightKg = 2, WidthCm = 40, HeightCm = 50, DepthCm = 60 }
        ];
        using var fixture = new Fixture(product);
        var form = Form(product.N);
        form.ShippingParcels = [new() { WeightKg = 3, WidthCm = 30, HeightCm = 40, DepthCm = 50 }];
        Redirect(await fixture.Controller.ProductEdit(form));
        var retained = Assert.Single(product.ShippingParcels);
        Assert.Equal(123, retained.N);
        Assert.Equal(1, retained.Position);
        Assert.Equal(3m, retained.WeightKg);
    }

    [Fact]
    public async Task ShippingStaleFormCannotOverwriteNewParcelData()
    {
        var product = Existing();
        product.RowVersion = [1, 2, 3];
        using var fixture = new Fixture(product);
        var form = Form(product.N);
        form.RowVersion = Convert.ToBase64String([1, 2, 2]);
        form.ShippingParcels = [new() { WeightKg = 1, WidthCm = 1, HeightCm = 1, DepthCm = 1 }];
        Model(await fixture.Controller.ProductEdit(form));
        Assert.Empty(fixture.Updated);
        Assert.Empty(product.ShippingParcels);
    }

    [Fact]
    public async Task CreateGet_ReturnsActiveCategoriesAndEmptyGallery()
    {
        using var fixture = new Fixture();
        var model = Model(await fixture.Controller.ProductCreate());
        Assert.Equal([1, 2], model.Categories.Select(c => c.N).Order().ToArray());
        Assert.Empty(model.Images);
        Assert.Empty(fixture.Added);
    }

    [Fact]
    public async Task CreatePost_SavesNormalizedCodeAndCompleteProductGraph()
    {
        using var fixture = new Fixture();
        var form = Form();
        form.Sku = "  sofa-a_01  ";
        form.Name = "  Base product  ";
        form.Description = "  Base description  ";
        form.Materials = "  Wood  ";
        form.EnglishName = "  Sofa  ";
        form.EnglishDescription = "  English description  ";
        form.EnglishMaterials = "  Oak  ";
        form.WidthCm = 210.5m;
        form.HeightCm = 90m;
        form.DepthCm = 95.25m;
        form.IsFeatured = true;
        form.IsCustomizable = true;
        form.SelectedSubCategoryNs = [10, 10];

        Redirect(await fixture.Controller.ProductCreate(form));

        var saved = Assert.Single(fixture.Added);
        Assert.Equal("SOFA-A_01", saved.Sku);
        Assert.Equal("Base product", saved.Name);
        Assert.Equal("Base description", saved.Description);
        Assert.Equal("Wood", saved.Materials);
        Assert.Equal(210.5m, saved.WidthCm);
        Assert.Equal(90m, saved.HeightCm);
        Assert.Equal(95.25m, saved.DepthCm);
        Assert.Equal(123.45m, saved.Price);
        Assert.True(saved.IsCustomizable);
        Assert.True(saved.IsFeatured);
        Assert.True(saved.IsActive);
        Assert.Equal(1, saved.CategoryN);
        Assert.Equal(10, Assert.Single(saved.ProductSubCategories).SubCategoryN);
        var english = Assert.Single(saved.Translations);
        Assert.Equal("en", english.Language);
        Assert.Equal("Sofa", english.Name);
        Assert.Equal("English description", english.Description);
        Assert.Equal("Oak", english.Materials);
        Assert.Empty(saved.Images);
        Assert.Null(saved.ImageUrl);
    }

    [Fact]
    public async Task CreatePost_EmptySkuIsPassedToRepositoryForAutomaticAllocation()
    {
        using var fixture = new Fixture();
        var form = Form();
        form.Sku = "  ";
        Redirect(await fixture.Controller.ProductCreate(form));
        Assert.Equal(string.Empty, fixture.SkuBeforeSave);
        Assert.Single(fixture.Added);
    }

    [Theory]
    [InlineData("CODE WITH SPACE")]
    [InlineData("../../FILE")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task CreatePost_InvalidSkuReturnsValidationWithoutSaving(string sku)
    {
        using var fixture = new Fixture();
        var form = Form();
        form.Sku = sku;
        Assert.Same(form, Model(await fixture.Controller.ProductCreate(form)));
        AssertError(fixture, nameof(form.Sku));
        Assert.Empty(fixture.Added);
    }

    [Fact]
    public async Task CreatePost_DuplicateSkuIsNormalizedBeforeCheckingAndNeverSaves()
    {
        using var fixture = new Fixture(Existing());
        var form = Form();
        form.Sku = "  saved-01  ";
        Model(await fixture.Controller.ProductCreate(form));
        AssertError(fixture, nameof(form.Sku));
        Assert.Empty(fixture.Added);
    }

    [Fact]
    public async Task EditGet_ReturnsTranslationsDimensionsAndSortedTrustedImages()
    {
        var product = Existing();
        product.WidthCm = 12.5m;
        product.Materials = "Wood";
        product.Translations.Add(new ProductTranslation { Language = "en", Name = "English", Description = "Details" });
        product.Images.Add(new ProductImage { N = 102, ImageUrl = "/second.png", DisplayOrder = 5 });
        product.Images.Add(new ProductImage { N = 101, ImageUrl = "/first.png", DisplayOrder = 0 });
        using var fixture = new Fixture(product);

        var form = Model(await fixture.Controller.ProductEdit(product.N));

        Assert.Equal(product.N, form.N);
        Assert.Equal(product.Sku, form.Sku);
        Assert.Equal(12.5m, form.WidthCm);
        Assert.Equal("English", form.EnglishName);
        Assert.Equal("Details", form.EnglishDescription);
        Assert.Equal([101, 102], form.Images.Select(i => i.N).ToArray());
        Assert.Equal("/first.png", form.Images[0].ImageUrl);
    }

    [Fact]
    public async Task EditPost_PreservesIdentityAndSkuWhenCodeIsBlank()
    {
        var product = Existing();
        var created = product.CreatedAt;
        using var fixture = new Fixture(product);
        var form = Form(product.N);
        form.Name = "Changed";
        form.Sku = string.Empty;

        Redirect(await fixture.Controller.ProductEdit(form));

        Assert.Same(product, Assert.Single(fixture.Updated));
        Assert.Equal(7, product.N);
        Assert.Equal("SAVED-01", product.Sku);
        Assert.Equal(created, product.CreatedAt);
        Assert.Equal("Changed", product.Name);
    }

    [Fact]
    public async Task EditPost_AllowsSameNormalizedSkuAndRemovesEmptyEnglishTranslation()
    {
        var product = Existing();
        product.Translations.Add(new ProductTranslation { Language = "en", Name = "English name" });
        using var fixture = new Fixture(product);
        var form = Form(product.N);
        form.Sku = "  saved-01  ";
        form.EnglishName = " ";
        form.EnglishDescription = " ";

        Redirect(await fixture.Controller.ProductEdit(form));

        Assert.Empty(product.Translations);
        Assert.Equal(form.Name, product.GetName("en"));
        Assert.Single(fixture.Updated);
    }

    [Theory]
    [InlineData(999)]
    [InlineData(3)]
    public async Task CreatePost_RejectsMissingOrInactiveCategory(int category)
    {
        using var fixture = new Fixture();
        var form = Form();
        form.CategoryN = category;
        Model(await fixture.Controller.ProductCreate(form));
        AssertError(fixture, nameof(form.CategoryN));
        Assert.Empty(fixture.Added);
    }

    [Theory]
    [InlineData(999)]
    [InlineData(20)]
    [InlineData(11)]
    public async Task CreatePost_RejectsUnknownOtherCategoryOrInactiveSubcategory(int subcategory)
    {
        using var fixture = new Fixture();
        var form = Form();
        form.SelectedSubCategoryNs = [subcategory];
        Model(await fixture.Controller.ProductCreate(form));
        AssertError(fixture, nameof(form.SelectedSubCategoryNs));
        Assert.Empty(fixture.Added);
    }

    [Fact]
    public async Task EditPost_KeepsAlreadyAssignedInactiveCategoryAndSubcategory()
    {
        var product = Existing();
        product.CategoryN = 3;
        product.ProductSubCategories.Add(new ProductSubCategory { SubCategoryN = 30 });
        using var fixture = new Fixture(product);
        var form = Form(product.N);
        form.CategoryN = 3;
        form.SelectedSubCategoryNs = [30];
        Redirect(await fixture.Controller.ProductEdit(form));
        Assert.Equal(30, Assert.Single(product.ProductSubCategories).SubCategoryN);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditPost_RejectsForeignOrDuplicateImageIdsAndRestoresTrustedUrls(bool duplicate)
    {
        var product = GalleryProduct();
        using var fixture = new Fixture(product);
        var form = Form(product.N);
        form.Images = duplicate
            ? [new() { N = 101, ImageUrl = "https://forged.example/one" }, new() { N = 101 }]
            : [new() { N = 999, ImageUrl = "https://forged.example/two" }];
        Model(await fixture.Controller.ProductEdit(form));
        AssertError(fixture, nameof(form.Images));
        Assert.Empty(fixture.Updated);
        Assert.Equal(["/first.png", "/second.png", "/third.png"], form.Images.Select(i => i.ImageUrl).ToArray());
        Assert.Equal(3, product.Images.Count);
    }

    [Fact]
    public async Task EditPost_RejectsOmittedConcurrentImageAndRestoresCurrentGallery()
    {
        var product = GalleryProduct();
        using var fixture = new Fixture(product);
        var form = Form(product.N);
        form.Images = [new() { N = 101, DisplayOrder = 0 }];
        Model(await fixture.Controller.ProductEdit(form));
        AssertError(fixture, nameof(form.Images));
        Assert.Empty(fixture.Updated);
        Assert.Equal([101, 102, 103], form.Images.Select(i => i.N));
    }

    [Fact]
    public async Task EditPost_OrderSelectsMainImageWithoutTrustingPostedUrls()
    {
        var product = GalleryProduct();
        using var fixture = new Fixture(product);
        var form = Form(product.N);
        form.Images = [new() { N = 101, DisplayOrder = 2 }, new() { N = 102, DisplayOrder = 0, ImageUrl = "/forged.png" },
            new() { N = 103, DisplayOrder = 1 }];
        Redirect(await fixture.Controller.ProductEdit(form));
        var images = product.Images.OrderBy(i => i.DisplayOrder).ToArray();
        Assert.Equal([102, 103, 101], images.Select(i => i.N).ToArray());
        Assert.Equal([0, 1, 2], images.Select(i => i.DisplayOrder).ToArray());
        Assert.Equal("/second.png", product.ImageUrl);
        Assert.Equal("/second.png", product.GetMainImageUrl());
    }

    [Fact]
    public async Task Delete_LastImageImmediatelyClearsLegacyMainUrl()
    {
        var product = Existing();
        product.Images.Add(new ProductImage { N = 101, ImageUrl = "/old.png" });
        product.ImageUrl = "/old.png";
        using var fixture = new Fixture(product);
        Assert.IsType<JsonResult>(await fixture.Controller.ProductImageDelete(7, null, 101, null));
        Assert.Empty(product.Images);
        Assert.Null(product.ImageUrl);
        Assert.Single(fixture.Updated);
    }

    [Fact]
    public async Task Upload_ImmediatelyAppendsWithoutChangingSavedMainOrOtherFields()
    {
        var product = GalleryProduct();
        using var fixture = new Fixture(product);
        Assert.IsType<JsonResult>(await fixture.Controller.ProductImagesUpload(7, null, [Upload()]));
        Assert.Equal(4, product.Images.Count);
        Assert.Equal("/first.png", product.ImageUrl);
        Assert.Equal("Original", product.Name);
        Assert.Equal(75m, product.Price);
        Assert.Single(fixture.UploadedFiles());
        Assert.Single(fixture.Updated);
    }

    [Fact]
    public async Task Upload_InvalidFileDoesNotMutateOrSaveProduct()
    {
        var product = GalleryProduct();
        using var fixture = new Fixture(product);
        var invalid = new FormFile(new MemoryStream([1, 2, 3]), 0, 3, "files", "fake.jpg");
        var result = Assert.IsType<JsonResult>(await fixture.Controller.ProductImagesUpload(7, null, [invalid]));
        Assert.Equal(400, result.StatusCode);
        Assert.Empty(fixture.Updated);
        Assert.Equal(3, product.Images.Count);
        Assert.Empty(fixture.UploadedFiles());
    }

    [Fact]
    public async Task CreatePost_ConcurrentSkuConflictRetainsPrivateDraftAndRollsBackPublishedCopies()
    {
        using var fixture = new Fixture();
        var form = await DraftForm(fixture);
        fixture.Products.Setup(p => p.AddAsync(It.IsAny<Product>())).ThrowsAsync(new ProductSkuConflictException("NEW-01"));
        Model(await fixture.Controller.ProductCreate(form));
        AssertError(fixture, nameof(form.Sku));
        Assert.Empty(fixture.UploadedFiles());
        Assert.Single(form.Images);
        var preview = await fixture.Controller.ProductImageDraft(form.GalleryDraftId!, form.Images[0].UploadId!);
        Assert.IsType<FileContentResult>(preview);
    }

    [Fact]
    public async Task EditPost_FailedSaveRestoresTrustedGalleryAndKeepsProposedOrder()
    {
        var product = GalleryProduct();
        using var fixture = new Fixture(product);
        fixture.Products.Setup(p => p.UpdateAsync(It.IsAny<Product>())).ThrowsAsync(new DbUpdateException("Expected failure"));
        var form = Form(product.N);
        form.Images = [new() { N = 101, DisplayOrder = 2 }, new() { N = 102, DisplayOrder = 0 }, new() { N = 103, DisplayOrder = 1 }];
        Model(await fixture.Controller.ProductEdit(form));
        AssertError(fixture, string.Empty);
        Assert.Equal([102, 103, 101], form.Images.Select(i => i.N).ToArray());
        Assert.Equal("/second.png", form.Images[0].ImageUrl);
        Assert.Empty(fixture.UploadedFiles());
    }

    [Fact]
    public async Task CreatePost_PublishesPrivateDraftOnlyAfterValidationAndConsumesIt()
    {
        using var fixture = new Fixture();
        var form = await DraftForm(fixture);
        Assert.Empty(fixture.Added);
        Assert.Empty(fixture.UploadedFiles());
        Redirect(await fixture.Controller.ProductCreate(form));
        var product = Assert.Single(fixture.Added);
        Assert.StartsWith("/uploads/products/", product.ImageUrl);
        Assert.Single(fixture.UploadedFiles());
        Assert.IsType<NotFoundResult>(await fixture.Controller.ProductImageDraft(form.GalleryDraftId!, form.Images[0].UploadId!));
    }

    [Fact]
    public async Task CreatePost_ValidationFailureRetainsDraftAndProposedOrder()
    {
        using var fixture = new Fixture();
        var form = await DraftForm(fixture);
        form.Name = "";
        Model(await fixture.Controller.ProductCreate(form));
        AssertError(fixture, nameof(form.Name));
        Assert.Single(form.Images);
        Assert.IsType<FileContentResult>(await fixture.Controller.ProductImageDraft(form.GalleryDraftId!, form.Images[0].UploadId!));
        Assert.Empty(fixture.Added);
        Assert.Empty(fixture.UploadedFiles());
    }

    [Fact]
    public async Task Draft_AnotherAuthenticatedOwnerCannotPreviewDeleteOrAttach()
    {
        using var fixture = new Fixture();
        var form = await DraftForm(fixture);
        fixture.Controller.HttpContext.User = Principal("other-admin");
        Assert.IsType<NotFoundResult>(await fixture.Controller.ProductImageDraft(form.GalleryDraftId!, form.Images[0].UploadId!));
        var deletion = Assert.IsType<JsonResult>(await fixture.Controller.ProductImageDelete(0, form.GalleryDraftId, 0, form.Images[0].UploadId));
        Assert.Equal(400, deletion.StatusCode);
        Model(await fixture.Controller.ProductCreate(form));
        AssertError(fixture, nameof(form.Images));
        Assert.Empty(fixture.Added);
    }

    [Fact]
    public async Task Delete_ForeignImageCannotAffectEitherProduct()
    {
        var product = GalleryProduct();
        using var fixture = new Fixture(product);
        var deletion = Assert.IsType<JsonResult>(await fixture.Controller.ProductImageDelete(7, null, 999, null));
        Assert.Equal(404, deletion.StatusCode);
        Assert.Equal(3, product.Images.Count);
        Assert.Empty(fixture.Updated);
    }

    private static async Task<AdminProductFormViewModel> DraftForm(Fixture fixture)
    {
        var draft = Model(await fixture.Controller.ProductCreate()).GalleryDraftId!;
        var upload = Assert.IsType<JsonResult>(await fixture.Controller.ProductImagesUpload(0, draft, [Upload()]));
        var data = JsonSerializer.SerializeToElement(upload.Value);
        var uploadId = data.GetProperty("images")[0].GetProperty("UploadId").GetString();
        var form = Form();
        form.GalleryDraftId = draft;
        form.Images = [new() { UploadId = uploadId, DisplayOrder = 0 }];
        return form;
    }

    [Fact]
    public async Task EditPost_MismatchedRouteAndHiddenIdAreRejected()
    {
        using var fixture = new Fixture(Existing());
        fixture.Controller.RouteData.Values["n"] = "999";
        Assert.IsType<BadRequestResult>(await fixture.Controller.ProductEdit(Form(7)));
        Assert.Empty(fixture.Updated);
    }

    [Fact]
    public async Task Edit_GetAndPostMissingProductsReturnNotFound()
    {
        using var fixture = new Fixture();
        Assert.IsType<NotFoundResult>(await fixture.Controller.ProductEdit(99));
        Assert.IsType<NotFoundResult>(await fixture.Controller.ProductEdit(Form(99)));
    }

    [Fact]
    public async Task Upload_RejectsGalleryAboveTwentyImagesWithoutWritingFiles()
    {
        var product = Existing();
        product.Images = Enumerable.Range(1, 20).Select(n => new ProductImage { N = n, ImageUrl = $"/{n}.png" }).ToList();
        using var fixture = new Fixture(product);
        var result = Assert.IsType<JsonResult>(await fixture.Controller.ProductImagesUpload(7, null, [Upload()]));
        Assert.Equal(400, result.StatusCode);
        Assert.Empty(fixture.Updated);
        Assert.Empty(fixture.UploadedFiles());
    }

    private static ClaimsPrincipal Principal(string id) => StaffAccessTestContext.Principal(id);

    private static Product Existing() => new() { N = 7, Sku = "SAVED-01", Name = "Original", Price = 75m, CategoryN = 1 };
    private static Product GalleryProduct()
    {
        var product = Existing();
        product.ImageUrl = "/first.png";
        product.Images = [new() { N = 101, ImageUrl = "/first.png", DisplayOrder = 0 },
            new() { N = 102, ImageUrl = "/second.png", DisplayOrder = 1 }, new() { N = 103, ImageUrl = "/third.png", DisplayOrder = 2 }];
        return product;
    }
    private static AdminProductFormViewModel Form(int n = 0) => new() { N = n, Name = "Product", Sku = "NEW-01", Price = 123.45m, CategoryN = 1 };
    private static AdminProductFormViewModel Model(IActionResult result) => Assert.IsType<AdminProductFormViewModel>(Assert.IsType<ViewResult>(result).Model);
    private static void Redirect(IActionResult result) => Assert.Equal(nameof(AdminController.Products), Assert.IsType<RedirectToActionResult>(result).ActionName);
    private static void AssertError(Fixture fixture, string field) => Assert.NotEmpty(fixture.Controller.ModelState[field]!.Errors);
    private static IFormFile Upload()
    {
        using var bitmap = new SKBitmap(2, 2);
        bitmap.Erase(SKColors.Blue);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 90);
        var bytes = encoded.ToArray();
        return new FormFile(new MemoryStream(bytes), 0, bytes.Length, "NewImages", "photo.png");
    }

    private sealed class TestGalleryLock : IProductGalleryWriteLock
    {
        public Task<IProductGalleryWriteLease> AcquireAsync(int productN, CancellationToken cancellationToken)
            => Task.FromResult<IProductGalleryWriteLease>(new TestGalleryLease());
        private sealed class TestGalleryLease : IProductGalleryWriteLease
        {
            public Task CommitAsync(CancellationToken cancellationToken) => Task.CompletedTask;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly StaffAccessTestContext _identityDb;
        private readonly string _testRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "Algara.AdminProduct.Tests"));
        private readonly string _root;
        private readonly ServiceProvider _services;
        public ProductAdminTestContext Db { get; }
        public Mock<IProductRepository> Products { get; } = new(MockBehavior.Strict);
        public List<Product> Added { get; } = [];
        public List<Product> Updated { get; } = [];
        public string? SkuBeforeSave { get; private set; }
        public AdminController Controller { get; }

        public Fixture(params Product[] products) : this(new StaffAccessTestContext(), products) { }

        public Fixture(StaffAccessTestContext identityDb, params Product[] products)
        {
            _identityDb = identityDb;
            Db = new ProductAdminTestContext(products,
                [new() { N = 1, Name = "Category A", IsActive = true }, new() { N = 2, Name = "Category B", IsActive = true },
                 new() { N = 3, Name = "Category C", IsActive = false }],
                [new() { N = 10, Name = "Active", CategoryN = 1, IsActive = true }, new() { N = 11, Name = "Inactive", CategoryN = 1, IsActive = false },
                 new() { N = 20, Name = "Other", CategoryN = 2, IsActive = true }, new() { N = 30, Name = "Existing inactive", CategoryN = 3, IsActive = false }]);
            Products.Setup(p => p.AddAsync(It.IsAny<Product>())).Returns((Product product) =>
            {
                SkuBeforeSave = product.Sku;
                product.N = 101;
                if (product.Sku.Length == 0) product.Sku = "000101";
                Added.Add(product);
                return Task.CompletedTask;
            });
            Products.Setup(p => p.UpdateAsync(It.IsAny<Product>())).Returns((Product product) => { Updated.Add(product); return Task.CompletedTask; });
            _root = Path.Combine(_testRoot, Guid.NewGuid().ToString("N"));
            var environment = new Mock<IWebHostEnvironment>();
            environment.SetupGet(e => e.WebRootPath).Returns(Path.Combine(_root, "wwwroot"));
            environment.SetupGet(e => e.ContentRootPath).Returns(_root);
            var services = new ServiceCollection();
            services.AddSingleton<IProductGalleryWriteLock, TestGalleryLock>();
            _identityDb.AddServices(services);
            _services = services.BuildServiceProvider();
            var http = new DefaultHttpContext { RequestServices = _services, User = Principal("admin") };
            Controller = new AdminController(Db, _identityDb, Products.Object,
                Mock.Of<ICategoryRepository>(MockBehavior.Strict), Mock.Of<IOrderRepository>(MockBehavior.Strict),
                Mock.Of<IHeroSlideRepository>(MockBehavior.Strict), Mock.Of<IPromotionRepository>(MockBehavior.Strict),
                Mock.Of<IUserService>(MockBehavior.Strict), NullLogger<AdminController>.Instance, environment.Object)
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = http,
                    RouteData = new Microsoft.AspNetCore.Routing.RouteData()
                },
                TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>())
            };
            var urls = new Mock<IUrlHelper>();
            urls.Setup(u => u.Action(It.IsAny<UrlActionContext>())).Returns("/admin/products/images/draft");
            Controller.Url = urls.Object;
        }
        public string[] UploadedFiles() => Directory.Exists(Path.Combine(_root, "wwwroot")) ? Directory.GetFiles(Path.Combine(_root, "wwwroot"), "*", SearchOption.AllDirectories) : [];
        public void Dispose()
        {
            _services.Dispose();
            Db.Dispose();
            _identityDb.Dispose();
            var resolvedRoot = Path.GetFullPath(_root);
            if (resolvedRoot.StartsWith(_testRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && Directory.Exists(resolvedRoot))
                Directory.Delete(resolvedRoot, true);
        }
    }
}
