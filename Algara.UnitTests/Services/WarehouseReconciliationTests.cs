using System.Reflection;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Controllers;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Services;

public sealed class WarehouseReconciliationTests
{
    private static StoreStock Position() => new() { ProductN = 9, VariantN = 5, Quantity = 7, ReservedQuantity = 4 };
    private static OrderItem Line() => new()
    {
        N = 15, ProductN = 9, VariantN = 5, Quantity = 5,
        Order = new Order { Status = OrderStatus.Confirmed }
    };

    [Theory]
    [InlineData(0L, 3, true)]
    [InlineData(0L, 4, false)]
    [InlineData(4L, 1, true)]
    [InlineData(4L, 2, false)]
    [InlineData(5L, 1, false)]
    [InlineData(0L, 0, false)]
    [InlineData(0L, -1, false)]
    [InlineData(0L, int.MaxValue, false)]
    public void ReservationCannotExceedOrderOrFreeStock(long heldAtAllSites, int quantity, bool allowed)
    {
        Assert.Equal(allowed, WarehouseReservations.CanReserve(Position(), Line(), heldAtAllSites, quantity));
    }

    [Fact]
    public void ReservationRequiresExactProductVariantAndConfirmedGoods()
    {
        var item = Line();
        var stock = Position();
        Assert.True(WarehouseReservations.Matches(stock, item));
        item.VariantN = null;
        Assert.False(WarehouseReservations.Matches(stock, item));
        stock.VariantN = null;
        Assert.True(WarehouseReservations.Matches(stock, item));
        stock.ProductN++;
        Assert.False(WarehouseReservations.Matches(stock, item));
        stock.ProductN--;
        item.IsService = true;
        Assert.False(WarehouseReservations.Matches(stock, item));
        item.IsService = false;
        foreach (var status in Enum.GetValues<OrderStatus>().Where(s => s != OrderStatus.Confirmed))
        {
            item.Order.Status = status;
            Assert.False(WarehouseReservations.Matches(stock, item));
        }
    }

    [Fact]
    public void AllocatedItemCanBeRepricedOrIncreasedButNotDeletedOrRedesigned()
    {
        var original = Line();
        var edited = Line();
        original.ExecutionComment = "120 см ";
        edited.ExecutionComment = "120 см";
        edited.UnitPrice = 300m;
        edited.Quantity++;
        Assert.True(WarehouseReservations.CanRetain(original, edited, 5));
        Assert.False(WarehouseReservations.CanRetain(original, null, 5));
        Assert.True(WarehouseReservations.CanRetain(original, null, 0));
        edited.Quantity = 4;
        Assert.False(WarehouseReservations.CanRetain(original, edited, 5));
        edited.Quantity = 5;
        edited.ExecutionComment = "180 см";
        Assert.False(WarehouseReservations.CanRetain(original, edited, 5));
    }

    [Fact]
    public void LegacyFreeIgnoresAlreadyDeductedQuantitiesButTheyStillNeedWarehouseHolds()
    {
        var row = new ReconciliationPosition(9, null, "9", "Стол", null, 2, 0, 1, 0, 1, 3, 1);
        Assert.Equal(2L, row.CatalogFree);
        Assert.Equal(2L, row.WarehouseFree);
        Assert.True(row.Matches);
        Assert.False((row with { Physical = 2, Reserved = 0 }).Matches);
        Assert.False((row with { Physical = null }).Matches);
        Assert.False((row with { Catalog = null }).Matches);
        Assert.True((row with { Catalog = 3, LegacyHeld = 1, Deducted = 0 }).Matches);
        Assert.True((row with { Catalog = 2, Ready = 1, Deducted = 0 }).Matches);
    }

    [Fact]
    public void OpenOrdersExcludeServicesClosedSalesAndExpiredUnpaidRequests()
    {
        var now = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
        var lines = Enumerable.Range(1, 9).Select(n =>
        {
            var item = Line();
            item.N = n;
            item.Order.ExpiresAtUtc = now.AddDays(-1);
            return item;
        }).ToArray();
        lines[1].IsService = true;
        lines[2].Order.Status = OrderStatus.Shipped;
        lines[3].Order.Status = OrderStatus.Cancelled;
        lines[4].Order.Status = OrderStatus.Delivered;
        foreach (var item in lines.Skip(5)) item.Order.Status = OrderStatus.Pending;
        lines[5].Order.ExpiresAtUtc = now;
        lines[6].Order.ExpiresAtUtc = now.AddMinutes(1);
        lines[7].Order.Payments.Add(new OrderPayment { Amount = 2m });
        lines[8].Order.Payments.Add(new OrderPayment { Amount = 1m });
        lines[8].Order.Payments.Add(new OrderPayment { Amount = -1m });
        Assert.Equal(new[] { 1, 7, 8 }, WarehouseReconciliationQuery.OpenLines(lines.AsQueryable(), now).Select(i => i.N));
    }

    [Fact]
    public void OpenLineQueryTranslatesWithPaymentAndExpirationConditions()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer("Server=.;Database=Unused;Integrated Security=true").Options);
        var sql = WarehouseReconciliationQuery.OpenLines(db.OrderItems, DateTime.UtcNow).ToQueryString();
        Assert.Contains("ExpiresAtUtc", sql);
        Assert.Contains("OrderPayments", sql);
        Assert.Contains("IsService", sql);
    }

    [Theory]
    [InlineData(nameof(AdminWarehouseReconciliationController.Index))]
    [InlineData(nameof(AdminWarehouseReconciliationController.Reserve))]
    [InlineData(nameof(AdminWarehouseReconciliationController.Release))]
    [InlineData(nameof(AdminWarehouseReconciliationController.Activate))]
    public void ReconciliationUsesIndependentPermissionsAndCsrfProtection(string action)
    {
        var controller = typeof(AdminWarehouseReconciliationController);
        var permissions = controller.GetCustomAttributes<RequirePermissionAttribute>().SelectMany(a => a.Permissions).ToArray();
        Assert.Contains(PermissionCatalog.Settings.Manage, permissions);
        Assert.Contains(PermissionCatalog.Partners.View, permissions);
        Assert.Contains(PermissionCatalog.Orders.View, permissions);
        if (action == nameof(AdminWarehouseReconciliationController.Index)) return;
        var method = controller.GetMethod(action)!;
        Assert.NotNull(method.GetCustomAttribute<HttpPostAttribute>());
        Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }
}
