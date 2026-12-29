using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Cart;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Services;

public sealed class WarehouseCutoverTests
{
    [Theory]
    [InlineData(0, 0, 0, 0, true)]
    [InlineData(0, 2, 0, 1, false)]
    [InlineData(1, 2, 0, 2, true)]
    [InlineData(3, 1, 0, 2, false)]
    [InlineData(3, 1, 0, 3, true)]
    [InlineData(0, 0, 2, 1, false)]
    [InlineData(0, 0, 2, 2, true)]
    [InlineData(0, 0, 0, 5, false)]
    public void CoversBothKindsOfLegacyReservationsOnce(int reserved, int deducted, int ready, int held, bool ok)
    {
        var item = new OrderItem { Quantity = 4, ReservedQuantity = reserved, DeductedQuantity = deducted,
            IndividualManufacture = ready > 0, ReadyQuantity = ready };
        Assert.Equal(ok, WarehouseCutover.Covered(item, held));
    }

    [Theory]
    [InlineData(OrderStatus.Confirmed, OrderStatus.Shipped, true, false, false)]
    [InlineData(OrderStatus.Confirmed, OrderStatus.Delivered, true, false, false)]
    [InlineData(OrderStatus.Confirmed, OrderStatus.Shipped, true, true, true)]
    [InlineData(OrderStatus.Confirmed, OrderStatus.Delivered, true, true, true)]
    [InlineData(OrderStatus.Shipped, OrderStatus.Delivered, true, true, false)]
    [InlineData(OrderStatus.Shipped, OrderStatus.Delivered, true, false, true)]
    [InlineData(OrderStatus.Confirmed, OrderStatus.Cancelled, true, false, true)]
    [InlineData(OrderStatus.Confirmed, OrderStatus.Confirmed, true, false, true)]
    [InlineData(OrderStatus.Pending, OrderStatus.Confirmed, true, true, false)]
    [InlineData(OrderStatus.Confirmed, OrderStatus.Delivered, false, true, false)]
    [InlineData(OrderStatus.Confirmed, OrderStatus.Delivered, false, false, true)]
    public void FirstHandoffUsesReceiptOnlyAfterActivation(OrderStatus from, OrderStatus to, bool active, bool issuing, bool expected) =>
        Assert.Equal(expected, OrderLifecycleService.ValidHandover(from, to, active, issuing));

    [Fact]
    public void OnlyAnExplicitReviewedActivationIsValid()
    {
        var form = new WarehouseActivationForm { ReviewVersion = "snapshot", Note = "checked" };
        Assert.False(form.Valid);
        form.CountsChecked = true;
        Assert.False(form.Valid);
        form.HandoffsChecked = true;
        Assert.True(form.Valid);
        form.Note = "   ";
        Assert.False(form.Valid);
        form.Note = new string('x', 501);
        Assert.False(form.Valid);
        form.Note = "ok";
        form.ReviewVersion = null;
        Assert.False(form.Valid);
    }

    [Theory]
    [InlineData(99, 0, CartLineIssue.InsufficientStock)]
    [InlineData(99, 1, CartLineIssue.InsufficientStock)]
    [InlineData(null, 2, CartLineIssue.None)]
    [InlineData(0, 2, CartLineIssue.None)]
    [InlineData(0, null, CartLineIssue.InsufficientStock)]
    [InlineData(null, null, CartLineIssue.UnknownStock)]
    public void CartUsesWarehouseQuantityEvenForUnknownLegacyStock(int? catalog, int? warehouse, CartLineIssue issue)
    {
        var product = new Product { N = 9, Price = 49m, StockQuantity = catalog };
        Assert.Equal(issue, CartService.Evaluate(new(9, null, 2), product, DateTime.Today, 0, warehouse).Issue);
        Assert.Equal(issue, StaffOrderService.EvaluateStaffLine(new(9, null, 2), product, DateTime.Today, 0, false, warehouse).Issue);
    }

    [Fact]
    public void ActiveReconciliationSubtractsOnlyFloatingHoldsFromSiteFree()
    {
        var row = new ReconciliationPosition(9, null, "9", "Маса", null, 91, 3, 0, 0, 3, 10, 2, true, 1, 4);
        Assert.True(row.Matches);
        Assert.Equal(3, row.CatalogFree);
        Assert.Equal(8, row.WarehouseFree);
        Assert.Equal(2, row.ExpectedHeld);
        Assert.False((row with { Site = 0 }).Matches);
        Assert.Equal(0, (row with { Site = 0 }).CatalogFree);
    }

    [Fact]
    public void PendingAndIncludedQueriesTranslateToSqlWithOwnershipAndExpiry()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer("Server=.;Database=Unused;Integrated Security=true").Options);
        var holds = WarehouseAvailability.Pending(db, DateTime.UtcNow, 9).ToQueryString();
        Assert.Contains("ExpiresAtUtc", holds);
        Assert.Contains("OrderPayments", holds);
        Assert.Contains("ReservedQuantity", holds);
        var included = WarehouseAvailability.Included(db, 3).ToQueryString();
        Assert.Contains("IncludeInAvailability", included);
        Assert.Contains("CompanyPartnerN", included);
        Assert.Contains("IsActive", included);
        var model = db.Model.FindEntityType(typeof(WarehouseActivation))!;
        Assert.Equal("CompanyN", Assert.Single(model.FindPrimaryKey()!.Properties).Name);
        Assert.Equal(DeleteBehavior.Restrict, Assert.Single(model.GetForeignKeys()).DeleteBehavior);
    }
}
