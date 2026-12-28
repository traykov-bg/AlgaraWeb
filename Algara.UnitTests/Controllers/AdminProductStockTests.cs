using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Controllers;

public class AdminProductStockTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ListSupportsSqlFilteringSortingAndPaging(bool details)
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>()
            .UseSqlServer("Server=.;Database=Unused;Integrated Security=true").Options);
        var sql = AdminProductStock.List(db, db.Products.AsNoTracking(), 5, details, DateTime.UtcNow)
            .Where(p => p.Units == 0).OrderBy(p => p.Units).ThenBy(p => p.N).Skip(20).Take(20).ToQueryString();
        Assert.Contains("StoreStocks", sql);
        Assert.Contains("OrderPayments", sql);
        Assert.Contains("ExpiresAtUtc", sql);
        Assert.Contains("OFFSET", sql);
        Assert.DoesNotContain("[StockQuantity]", sql);
    }

    [Fact]
    public void LiveTotalsCombineSiteStoresAndSubtractPendingOncePerVariant()
    {
        var now = new DateTime(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);
        var product = new Product { N = 1, OptionKind = ProductOptionKind.Color };
        foreach (var n in new[] { 10, 11, 12 })
            product.Variants.Add(new ProductVariant { N = n, ProductN = 1, Product = product,
                StockQuantity = 800, Color = new CatalogColor { N = n, IsActive = n != 12 } });
        StoreStock Stock(int variant, int qty, int held, bool included = true) => new()
        {
            ProductN = 1, VariantN = variant, Quantity = qty, ReservedQuantity = held,
            Store = new Store { IncludeInAvailability = included, Partner = new Partner { CompanyPartnerN = 5, Company = new Partner { N = 5 } } }
        };
        OrderItem Hold(int variant, int quantity, int expires, decimal paid = 0) => new()
        {
            ProductN = 1, VariantN = variant, ReservedQuantity = quantity,
            Order = new Order { Status = OrderStatus.Pending, ExpiresAtUtc = now.AddDays(expires),
                Payments = paid > 0 ? [new OrderPayment { Amount = paid }] : [] }
        };
        using var db = new ProductAdminTestContext([product, new Product { N = 2, StockQuantity = 30 },
            new Product { N = 3, IsService = true }], [], [], orderItems:
            [Hold(10, 2, 1), Hold(10, 5, -1), Hold(10, 1, -1, 25), Hold(11, 3, 1)]);
        db.ActivateWarehouse(5, Stock(10, 10, 1), Stock(10, 6, 2), Stock(10, 90, 0, false),
            Stock(11, 2, 0), Stock(12, 70, 0));
        var live = AdminProductStock.List(db, db.Products, 5, true, now).OrderBy(p => p.N).ToArray();
        Assert.Equal(18L, live[0].Physical);
        Assert.Equal(9L, live[0].Reserved);
        Assert.Equal(10L, live[0].Units);
        Assert.Equal(2, Assert.Single(live, p => p.Units == 0).N);
        Assert.Null(live[2].Units);
        var restricted = AdminProductStock.List(db, db.Products, 5, false, now).Single(p => p.N == 1);
        Assert.Equal(live[0].Units, restricted.Units);
        Assert.Null(restricted.Physical);
        Assert.Null(restricted.Reserved);
        Assert.Equal(30L, AdminProductStock.List(db, db.Products, null, false, now).Single(p => p.N == 2).Units);
    }
}
