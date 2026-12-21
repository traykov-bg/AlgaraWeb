using System.Reflection;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Controllers;
using Algara.Web.Services;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Services;

public sealed class DocumentRegisterSettingsTests
{
    [Theory]
    [InlineData(InvoiceNumber.Issued, 1L, null)]
    [InlineData(InvoiceNumber.Issued, 9999999999L, null)]
    [InlineData(InvoiceNumber.Issued, 10000000000L, "InvalidInitialNumber")]
    [InlineData(InvoiceNumber.Proforma, 10000000000L, null)]
    [InlineData(InvoiceNumber.SalesReport, 0L, "InvalidInitialNumber")]
    [InlineData(InvoiceNumber.Received, -1L, "InvalidInitialNumber")]
    [InlineData(InvoiceNumber.Issued, null, "InvalidInitialNumber")]
    [InlineData(5, 1L, "InvalidSeries")]
    [InlineData(null, 1L, "InvalidSeries")]
    public void StartingBalanceIsAPositiveNumberInAKnownSeries(int? series, long? lastNumber, string? error)
    {
        var form = new InitialInvoiceForm { Series = series, LastNumber = lastNumber };
        Assert.Equal(error, DocumentRegisterService.ValidateInitialNumber(form)?.Key);
    }

    [Fact]
    public void StoreUsesPartnerLimitsAfterNormalization()
    {
        var form = new NewStoreForm { Name = "  " };
        Assert.Equal("Name", DocumentRegisterService.ValidateStore(form)?.Field);
        form.Name = new string('я', 401);
        Assert.Equal("Name", DocumentRegisterService.ValidateStore(form)?.Field);
        form.Name = "  " + new string('я', 400);
        Assert.Null(DocumentRegisterService.ValidateStore(form));
        form.City = new string('я', 151);
        Assert.Equal("City", DocumentRegisterService.ValidateStore(form)?.Field);
        form.City = new string('я', 150);
        form.Address = new string('я', 1501);
        Assert.Equal("Address", DocumentRegisterService.ValidateStore(form)?.Field);
        form.Address = new string('я', 1500);
        Assert.Null(DocumentRegisterService.ValidateStore(form));
    }

    [Theory]
    [InlineData(nameof(AdminServiceProductsController.CompanySearch))]
    [InlineData(nameof(AdminServiceProductsController.OwnCompany))]
    [InlineData(nameof(AdminServiceProductsController.CreateStore))]
    [InlineData(nameof(AdminServiceProductsController.UpdateStore))]
    [InlineData(nameof(AdminServiceProductsController.SetInvoiceNumber))]
    public void AllRegisterActionsRequireSettingsAndPartnerAccess(string action)
    {
        var controller = typeof(AdminServiceProductsController);
        var method = controller.GetMethod(action)!;
        var permissions = controller.GetCustomAttributes<RequirePermissionAttribute>()
            .Concat(method.GetCustomAttributes<RequirePermissionAttribute>()).SelectMany(p => p.Permissions).ToArray();
        Assert.Contains(PermissionCatalog.Settings.Manage, permissions);
        Assert.Contains(PermissionCatalog.Partners.View, permissions);
        Assert.Equal(action == nameof(AdminServiceProductsController.CreateStore),
            permissions.Contains(PermissionCatalog.Partners.Create));
        if (action == nameof(AdminServiceProductsController.CompanySearch))
        {
            Assert.NotNull(method.GetCustomAttribute<HttpGetAttribute>());
            return;
        }
        Assert.NotNull(method.GetCustomAttribute<HttpPostAttribute>());
        Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }

    [Fact]
    public async Task SearchRejectsShortOrExcessiveTermsBeforeQueryingTheDatabase()
    {
        using var db = new ShopDbContext(new DbContextOptions<ShopDbContext>());
        var service = new DocumentRegisterService(db, TimeProvider.System);
        foreach (var query in new[] { null, " ", " а ", new string('a', 101) })
            Assert.Empty(await service.SearchAsync(query, default));
    }

    [Fact]
    public void OnlyTheThreeStoreTypesAreAllowedAndExclusionIsExplicit()
    {
        var creation = new NewStoreForm { Name = "Обект" };
        Assert.Equal(StoreType.Warehouse, creation.StoreType);
        Assert.True(creation.IncludeInAvailability);
        var edit = new EditStoreForm
        {
            StoreN = 9, OriginalStoreType = StoreType.Warehouse, OriginalIncludeInAvailability = true
        };
        foreach (var type in new[] { StoreType.Warehouse, StoreType.Shop, StoreType.Production })
        {
            creation.StoreType = type;
            edit.StoreType = type;
            edit.IncludeInAvailability = false;
            Assert.Null(DocumentRegisterService.ValidateStore(creation));
            Assert.Null(DocumentRegisterService.ValidateStoreSettings(edit));
        }
        creation.StoreType = (StoreType)4;
        Assert.Equal("InvalidStoreType", DocumentRegisterService.ValidateStore(creation)?.Key);
        edit.StoreType = (StoreType)0;
        Assert.Equal("InvalidStoreType", DocumentRegisterService.ValidateStoreSettings(edit)?.Key);
        edit.StoreType = StoreType.Shop;
        edit.IncludeInAvailability = null;
        Assert.NotNull(DocumentRegisterService.ValidateStoreSettings(edit));
        edit.IncludeInAvailability = true;
        edit.OriginalIncludeInAvailability = null;
        Assert.NotNull(DocumentRegisterService.ValidateStoreSettings(edit));
    }

    [Fact]
    public void OnlyAnUnambiguousProductionReceiptSuggestsTheWorkshop()
    {
        var page = new WarehousePage
        {
            Stores = [new(10, "Магазин", StoreType.Shop, true), new(20, "Цех", StoreType.Production, false)]
        };
        Assert.Equal(0, page.SuggestedStoreN());
        page.Filter.Operation = "production";
        Assert.Equal(20, page.SuggestedStoreN());
        page.Filter.StoreN = 10;
        Assert.Equal(10, page.SuggestedStoreN());
        page.Filter.SelectedStoreN = 20;
        Assert.Equal(20, page.SuggestedStoreN());
        page.Filter.SelectedStoreN = page.Filter.StoreN = null;
        page.Stores.Add(new(30, "Втори цех", StoreType.Production, true));
        Assert.Equal(0, page.SuggestedStoreN());
    }

    [Fact]
    public void SitePreviewUsesOnlyFreeUnitsAtIncludedStoresAndKeepsPhysicalBalances()
    {
        var row = new WarehouseStockRow
        {
            Stores = [new(10, 4, 9, 6, 2, 0, ""), new(20, 4, 9, 7, 1, 0, "")]
        };
        Assert.Equal(0, row.SiteAvailability(new HashSet<int>()));
        Assert.Equal(4, row.SiteAvailability(new HashSet<int> { 10 }));
        Assert.Equal(10, row.SiteAvailability(new HashSet<int> { 10, 20 }));
        Assert.Equal(13, row.Stores.Sum(s => s.Quantity));
    }
}
