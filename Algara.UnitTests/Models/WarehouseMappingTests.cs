using System.Reflection;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Controllers;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Algara.UnitTests.Models;

public sealed class WarehouseMappingTests
{
    [Fact]
    public void MovementHistoryIsAViewOfSignedLinesWithExactCosts()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var model = db.GetService<IDesignTimeModel>().Model;
        var view = model.FindEntityType(typeof(StockMovement))!;
        Assert.Null(view.GetTableName());
        Assert.Null(view.FindPrimaryKey());
        Assert.Equal("StockMovements", view.GetViewName());
        var item = model.FindEntityType(typeof(DocumentItem))!;
        foreach (var column in new[] { nameof(DocumentItem.StockValue), nameof(DocumentItem.CostPrice) })
        {
            var property = item.FindProperty(column)!;
            Assert.True(property.IsNullable);
            Assert.Equal(6, property.GetScale());
        }
        Assert.Null(item.FindProperty("PostingOrder"));
        Assert.Null(model.FindSequence("DocumentItemPostingOrder"));
        Assert.Null(item.FindProperty("StoreStockN"));
        Assert.Null(item.FindNavigation("StoreStock"));
        Assert.DoesNotContain(item.GetForeignKeys(), fk => fk.PrincipalEntityType.ClrType == typeof(StoreStock));
        Assert.Contains(item.GetIndexes(), ix =>
            ix.Properties.Select(p => p.Name).SequenceEqual(["ProductN", "VariantN", "DocumentN"]));
        Assert.Contains(view.GetForeignKeys(), fk => fk.PrincipalEntityType.ClrType == typeof(StoreStock) &&
            fk.Properties.Single().Name == nameof(StockMovement.StoreStockN));
        Assert.Contains(item.GetCheckConstraints(), c => c.Name == "CK_DocumentItems_Stock" &&
            c.Sql.Contains("[StockValue] IS NULL") && c.Sql.Contains("[Quantity] < 0") &&
            c.Sql.Contains("[OriginalItemN] IS NOT NULL") && !c.Sql.Contains("[StoreStockN]"));
    }

    [Fact]
    public void StockWithNoVariantAlsoHasOneRowPerStoreAndProduct()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var model = db.GetService<IDesignTimeModel>().Model;
        var stock = model.FindEntityType(typeof(StoreStock))!;
        var index = Assert.Single(stock.GetIndexes(), i => i.IsUnique);
        Assert.Equal(new[] { "StoreN", "ProductN", "VariantN" }, index.Properties.Select(p => p.Name));
        Assert.Null(index.GetFilter());
        Assert.True(stock.FindProperty("RowVersion")!.IsConcurrencyToken);
        Assert.Equal("TR_StoreStocks_Position", Assert.Single(stock.GetDeclaredTriggers()).ModelName);
        Assert.False(stock.IsSqlOutputClauseUsed());
        var reservation = model.FindEntityType(typeof(StoreReservation))!;
        Assert.Contains(reservation.GetForeignKeys(), k => k.PrincipalEntityType.ClrType == typeof(OrderItem) &&
            k.IsRequired && k.DeleteBehavior == DeleteBehavior.Restrict);
        Assert.Contains(reservation.GetIndexes(), i => i.IsUnique &&
            i.Properties.Select(p => p.Name).SequenceEqual(["StoreStockN", "OrderItemN"]));
    }

    [Fact]
    public void NoSampleTransactionsAndNoCascadingHistoryLoss()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var model = db.GetService<IDesignTimeModel>().Model;
        foreach (var type in new[] { typeof(Document), typeof(DocumentItem), typeof(DocumentHistory),
            typeof(StockMovement), typeof(SupplierPayment), typeof(StoreStock), typeof(StoreReservation), typeof(WarehouseActivation) })
        {
            var entity = model.FindEntityType(type)!;
            Assert.Empty(entity.GetSeedData());
            Assert.All(entity.GetForeignKeys(), k => Assert.Equal(DeleteBehavior.Restrict, k.DeleteBehavior));
        }
        foreach (var type in new[] { typeof(Document), typeof(SupplierPayment) })
            Assert.Contains(model.FindEntityType(type)!.GetIndexes(), i => i.IsUnique &&
                i.Properties.Select(p => p.Name).SequenceEqual(["SubmissionId"]));
        var lines = model.FindEntityType(typeof(DocumentItem))!;
        Assert.Equal("TR_DocumentItems_Totals", Assert.Single(lines.GetDeclaredTriggers()).ModelName);
        Assert.DoesNotContain(lines.GetProperties(), p => p.Name is "VatAmount" or "NetAmount" or "TotalAmount" or "DiscountAmount");
        // A reprint must keep its original SKU even after catalogue maintenance.
        Assert.Equal(64, lines.FindProperty(nameof(DocumentItem.Sku))!.GetMaxLength());
        var sale = model.FindEntityType(typeof(Document))!;
        Assert.Contains(sale.GetIndexes(), i => i.IsUnique && i.Properties.Count == 1 && i.Properties[0].Name == nameof(Document.OrderN) &&
            i.GetFilter() == "[DocumentTypeN] = 1 AND [Direction] = 2 AND [OrderN] IS NOT NULL AND [IsCancelled] = 0");
    }

    [Theory]
    [InlineData(typeof(AdminWarehouseController), nameof(AdminWarehouseController.Post))]
    [InlineData(typeof(AdminSalesController), nameof(AdminSalesController.Issue))]
    [InlineData(typeof(AdminSalesController), nameof(AdminSalesController.Preview))]
    [InlineData(typeof(AdminWarehouseController), nameof(AdminWarehouseController.Pay))]
    [InlineData(typeof(AdminWarehouseController), nameof(AdminWarehouseController.Reference))]
    [InlineData(typeof(AdminWarehouseReconciliationController), nameof(AdminWarehouseReconciliationController.Reserve))]
    [InlineData(typeof(AdminWarehouseReconciliationController), nameof(AdminWarehouseReconciliationController.Release))]
    public void ChangingStockRequiresAuthorisedPost(Type controller, string action)
    {
        var method = controller.GetMethod(action)!;
        var permissions = controller.GetCustomAttributes<RequirePermissionAttribute>()
            .Concat(method.GetCustomAttributes<RequirePermissionAttribute>()).SelectMany(a => a.Permissions).ToArray();
        if (controller == typeof(AdminWarehouseReconciliationController))
        {
            Assert.Contains(PermissionCatalog.Settings.Manage, permissions);
            Assert.Contains(PermissionCatalog.Partners.View, permissions);
            Assert.Contains(PermissionCatalog.Orders.View, permissions);
        }
        else if (controller == typeof(AdminSalesController))
            Assert.Contains(PermissionCatalog.Sales.View, permissions);
        else if (action == nameof(AdminWarehouseController.Pay))
        {
            Assert.Contains(PermissionCatalog.Prices.Purchase, permissions);
            Assert.Contains(PermissionCatalog.Payments.Record, permissions);
        }
        else if (action == nameof(AdminWarehouseController.Reference))
            Assert.Contains(PermissionCatalog.Suppliers.Receive, permissions);
        else
            Assert.Contains(PermissionCatalog.Warehouse.View, permissions);
        Assert.NotNull(method.GetCustomAttribute<HttpPostAttribute>());
        Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }

    [Fact]
    public void MovementsDefaultToLastThirtyDaysButArticleHistoryIncludesOlderDocuments()
    {
        var today = new DateOnly(2026, 12, 20);
        var filter = new WarehouseFilter { Tab = "moves", PageSize = 100000 };
        filter.Normalize(today);
        Assert.Equal(20, filter.PageSize);
        Assert.Equal(today.AddDays(-29), filter.From);
        Assert.Equal(today, filter.To);
        var history = new WarehouseFilter { Tab = "moves", ProductN = 101 };
        history.Normalize(today);
        Assert.Null(history.From);
        Assert.Null(history.To);
    }
}
