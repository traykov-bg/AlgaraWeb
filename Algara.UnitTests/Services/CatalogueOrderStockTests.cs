using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Data.Repositories;
using Algara.UnitTests.Controllers;
using Algara.Web.Services.Cart;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Warehouse;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Services;

public sealed class CatalogueOrderStockTests
{
    [Theory]
    [InlineData(OrderStatus.Cancelled, 0, true)]
    [InlineData(OrderStatus.Cancelled, 2, false)]
    [InlineData(OrderStatus.Shipped, 2, true)]
    [InlineData(OrderStatus.Delivered, 1, false)]
    public async Task MissingVariantAllowsOnlyTransitionsWithoutPhysicalChanges(OrderStatus target, int deducted, bool expected)
    {
        await using var db = new ProductAdminTestContext([new Product { N = 8, OptionKind = ProductOptionKind.Color }], [], []);
        var line = new OrderItem { ProductN = 8, VariantN = 42, Quantity = 2, ReservedQuantity = 2, DeductedQuantity = deducted };
        var order = new Order { N = 5, Status = OrderStatus.Confirmed, SubmissionId = Guid.NewGuid(), OrderItems = [line] };
        Assert.Equal(expected, await CatalogueOrderStock.ApplyAsync(db, order, target, DateTime.UtcNow, default));
        Assert.Equal(expected ? 0 : 2, line.ReservedQuantity);
        Assert.Equal(deducted, line.DeductedQuantity);
    }

    [Fact]
    public async Task PublicCatalogueCartAndOrderSelectorCountOnlyOutstandingLiveHolds()
    {
        var expired = DateTime.UtcNow.AddDays(-1);
        var ordinary = new Product { N = 8, StockQuantity = 10, IsFeatured = true };
        var variants = new Product { N = 9, IsFeatured = true, OptionKind = ProductOptionKind.Color,
            Variants = [new() { N = 41, StockQuantity = 4 }, new() { N = 42, StockQuantity = null }] };
        await using var db = new ProductAdminTestContext([ordinary, variants], [], [], orderItems:
        [
            new() { OrderN = 1, Order = new() { Status = OrderStatus.Confirmed }, ProductN = 8, Quantity = 3, ReservedQuantity = 3 },
            new() { OrderN = 2, Order = new() { Status = OrderStatus.Confirmed }, ProductN = 8, Quantity = 2, ReservedQuantity = 2, DeductedQuantity = 1 },
            new() { OrderN = 3, Order = new() { Status = OrderStatus.Pending, ExpiresAtUtc = expired }, ProductN = 8, Quantity = 2, ReservedQuantity = 2 },
            new() { OrderN = 4, Order = new() { Status = OrderStatus.Pending, ExpiresAtUtc = expired, Payments = [new() { Amount = 1 }] },
                ProductN = 8, Quantity = 1, ReservedQuantity = 1 },
            new() { OrderN = 5, Order = new() { Status = OrderStatus.Delivered }, ProductN = 8, Quantity = 2, ReservedQuantity = 2 },
            new() { OrderN = 6, Order = new() { Status = OrderStatus.Confirmed }, ProductN = 9, VariantN = 41, Quantity = 3, ReservedQuantity = 3 }
        ]);
        var cart = new StockReservationReader(db, TimeProvider.System);
        Assert.Equal(5, (await cart.ReadAsync(8, null)).Free(ordinary.StockQuantity));
        var selector = await OrderStock.LoadAsync(db, [8], 2, DateTime.UtcNow, default);
        Assert.Equal(7, selector.Available(ordinary, null));
        var catalog = await new ProductRepository(db).GetFeaturedAsync();
        Assert.Equal(5, catalog.Single(p => p.N == 8).StockQuantity);
        var projected = catalog.Single(p => p.N == 9).Variants;
        Assert.Equal(1, projected.Single(v => v.N == 41).StockQuantity);
        Assert.Null(projected.Single(v => v.N == 42).StockQuantity);
    }

    [Theory]
    [InlineData(OrderStatus.Shipped)]
    [InlineData(OrderStatus.Delivered)]
    public void ConfirmReservesAndFirstHandoverDebitsOnce(OrderStatus handover)
    {
        var line = new OrderItem { Quantity = 2, ReservedQuantity = 2 };
        Assert.True(CatalogueOrderStock.TryChange([line], OrderStatus.Confirmed, 10, 3, out var physical));
        Assert.Equal(10, physical);
        Assert.Equal(2, line.ReservedQuantity);
        Assert.Equal(0, line.DeductedQuantity);
        Assert.Equal(5, physical - 3 - line.ReservedQuantity);
        Assert.False(WarehouseCutover.Covered(line, 1));
        Assert.True(WarehouseCutover.Covered(line, 2));
        Assert.True(CatalogueOrderStock.TryChange([line], handover, physical, 3, out var after));
        Assert.Equal(8, after);
        Assert.Equal(0, line.ReservedQuantity);
        Assert.Equal(2, line.DeductedQuantity);
        Assert.Equal(5, after - 3);
        Assert.True(CatalogueOrderStock.TryChange([line], OrderStatus.Delivered, after, 3, out var again));
        Assert.Equal(after, again);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(1, 9)]
    [InlineData(2, 8)]
    public void CancelReleasesTheHoldAndRestoresOnlyPreviouslyDeductedUnits(int alreadyDeducted, int physical)
    {
        var line = new OrderItem { Quantity = 2, ReservedQuantity = 2, DeductedQuantity = alreadyDeducted };
        Assert.True(CatalogueOrderStock.TryChange([line], OrderStatus.Cancelled, physical, 3, out var after));
        Assert.Equal(10, after);
        Assert.Equal(0, line.ReservedQuantity);
        Assert.Equal(0, line.DeductedQuantity);
        Assert.Equal(7, after - 3);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(1, 9)]
    [InlineData(2, 8)]
    public void LegacyConfirmationsChargeOnlyTheOutstandingUnits(int alreadyDeducted, int physical)
    {
        var line = new OrderItem { Quantity = 2, ReservedQuantity = 2, DeductedQuantity = alreadyDeducted };
        Assert.True(CatalogueOrderStock.TryChange([line], OrderStatus.Delivered, physical, 3, out var after));
        Assert.Equal(8, after);
        Assert.Equal(0, line.ReservedQuantity);
        Assert.Equal(2, line.DeductedQuantity);
    }

    [Fact]
    public void PartialManufactureCannotTakeAnotherRowsOrOrdersUnits()
    {
        var build = new OrderItem { Quantity = 4, ReservedQuantity = 1, RequiresManufacturing = true };
        var ready = new OrderItem { Quantity = 2, ReservedQuantity = 2 };
        Assert.True(CatalogueOrderStock.TryChange([build, ready], OrderStatus.Confirmed, 7, 3, out var physical));
        Assert.Equal(7, physical);
        Assert.Equal(2, build.ReservedQuantity);
        Assert.Equal(2, ready.ReservedQuantity);
        Assert.False(CatalogueOrderStock.TryChange([build, ready], OrderStatus.Shipped, 8, 3, out var unchanged));
        Assert.Equal(8, unchanged);
        Assert.Equal(2, build.ReservedQuantity);
        Assert.Equal(2, ready.ReservedQuantity);
        Assert.True(CatalogueOrderStock.TryChange([build, ready], OrderStatus.Shipped, 9, 3, out var after));
        Assert.Equal(3, after);
    }

    [Theory]
    [InlineData(OrderStatus.Confirmed)]
    [InlineData(OrderStatus.Shipped)]
    [InlineData(OrderStatus.Delivered)]
    public void InsufficientOrUnknownStockCannotBeTakenFromOthers(OrderStatus status)
    {
        var line = new OrderItem { Quantity = 2, ReservedQuantity = 2 };
        Assert.False(CatalogueOrderStock.TryChange([line], status, 4, 3, out var physical));
        Assert.Equal(4, physical);
        Assert.False(CatalogueOrderStock.TryChange([line], status, null, 0, out var unknown));
        Assert.Null(unknown);
        Assert.Equal(2, line.ReservedQuantity);
        Assert.Equal(0, line.DeductedQuantity);
    }

    [Fact]
    public void EditAndSplitAreReservationsUntilEachPartLeaves()
    {
        var old = new OrderItem { N = 14, Quantity = 2, ReservedQuantity = 2 };
        var edited = new OrderItem { N = 14, Quantity = 5 };
        var physical = CatalogueOrderStock.Edit([old], [edited], 10, 3);
        Assert.Equal(10, physical);
        Assert.Equal(5, edited.ReservedQuantity);
        Assert.Equal(0, edited.DeductedQuantity);
        var child = OrderSplitQuantities.Transfer(edited, 2);
        Assert.Equal(3, edited.ReservedQuantity);
        Assert.Equal(2, child.ReservedQuantity);
        Assert.True(CatalogueOrderStock.TryChange([child], OrderStatus.Shipped, physical, 3 + edited.ReservedQuantity, out var after));
        Assert.Equal(8, after);
        Assert.True(CatalogueOrderStock.TryChange([edited], OrderStatus.Cancelled, after, 3, out var final));
        Assert.Equal(8, final);
    }

    [Fact]
    public void EditOnlyReversesRemovedLegacyDeductionsAndReservesAddedQuantities()
    {
        var old = new OrderItem { N = 14, Quantity = 3, ReservedQuantity = 3, DeductedQuantity = 3 };
        var retained = new OrderItem { N = 14, Quantity = 2 };
        var added = new OrderItem { Quantity = 2 };
        var physical = CatalogueOrderStock.Edit([old], [added, retained], 7, 3);
        Assert.Equal(8, physical);
        Assert.Equal(2, retained.DeductedQuantity);
        Assert.Equal(2, added.ReservedQuantity);
        Assert.Equal(0, added.DeductedQuantity);
        Assert.True(CatalogueOrderStock.TryChange([retained, added], OrderStatus.Delivered, physical, 3, out var final));
        Assert.Equal(6, final);
        Assert.Equal(10, CatalogueOrderStock.Edit([old], [], 7, 3));
    }

    [Fact]
    public void ServicesAndCustomManufactureDoNotTouchCatalogueStock()
    {
        var ordinary = new OrderItem { Quantity = 1 };
        var order = new Order { SubmissionId = Guid.NewGuid(), OrderItems = [ordinary,
            new() { IsService = true, Quantity = 1 },
            new() { IndividualManufacture = true, Quantity = 1, ReadyQuantity = 1 }] };
        Assert.Same(ordinary, Assert.Single(CatalogueOrderStock.Goods(order)));
        order.SubmissionId = null;
        Assert.Empty(CatalogueOrderStock.Goods(order));
        ordinary.ReservedQuantity = 1;
        Assert.Same(ordinary, Assert.Single(CatalogueOrderStock.Goods(order)));
    }

    [Theory]
    [InlineData(OrderStatus.Shipped)]
    [InlineData(OrderStatus.Delivered)]
    public void ActiveWarehouseRequiresReceiptUnlessOrdersOnly(OrderStatus handover)
    {
        Assert.True(OrderLifecycleService.ValidHandover(OrderStatus.Confirmed, handover, true, false, true));
        Assert.False(OrderLifecycleService.ValidHandover(OrderStatus.Confirmed, handover, true, true, true));
        Assert.True(OrderLifecycleService.ValidHandover(OrderStatus.Confirmed, handover, true, true, false));
        Assert.False(OrderLifecycleService.ValidHandover(OrderStatus.Confirmed, handover, true, false, false));
    }

    [Fact]
    public void CatalogueReservationQueryIncludesExpiryPaymentsAndOnlyNetHolds()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>()
            .UseSqlServer("Server=.;Database=Unused;Integrated Security=true").Options);
        var sql = WarehouseAvailability.CatalogueReservations(db, DateTime.UtcNow, 12)
            .GroupBy(i => new { i.ProductN, i.VariantN })
            .Select(g => new { g.Key.ProductN, g.Key.VariantN, Quantity = g.Sum(i => i.ReservedQuantity - i.DeductedQuantity) })
            .ToQueryString();
        Assert.Contains("ExpiresAtUtc", sql);
        Assert.Contains("OrderPayments", sql);
        Assert.Contains("ReservedQuantity", sql);
        Assert.Contains("DeductedQuantity", sql);
        Assert.Contains("IndividualManufacture", sql);
        Assert.Contains("OrderN", sql);
    }
}
