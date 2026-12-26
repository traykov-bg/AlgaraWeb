using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services;
using Algara.Web.Services.Checkout;
using Algara.Web.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Services;

public sealed class ProfileOrdersTests
{
    private static Order Example() => new()
    {
        N = 508, UserN = 9, PartnerN = 5, InquiryN = 10, InquiryOfferN = 12, TotalAmount = 465,
        ContactName = "Recipient", Comment = "Personal", WaybillNumber = "1234", DeliverySnapshot = "Private",
        OrderItems =
        [
            new() { N = 1, ProductName = "Доставка", Sku = "SHIP", IsService = true, Quantity = 1 },
            new() { N = 2, ProductName = "Стол", Sku = "000501", Quantity = 3 },
            new() { N = 3, ProductName = "Бюро", Sku = "000502", Quantity = 1 },
            new() { N = 4, ProductName = "Фотьойл Лина", VariantName = "Сиена · Слонова кост", Sku = "000301-IVORY",
                ProductN = 301, VariantN = 42, Quantity = 2, ExecutionComment = "Private specification" }
        ]
    };

    [Theory]
    [InlineData(null, "Стол")]
    [InlineData("  № 508 ", "Стол")]
    [InlineData("#508", "Стол")]
    [InlineData("  лина ", "Фотьойл Лина")]
    [InlineData("СЛОНОВА", "Фотьойл Лина")]
    [InlineData("301-ivory", "Фотьойл Лина")]
    public void PreviewPrioritizesMatchesAnywhereInTheOrderAndCountsOnlyGoods(string? search, string first)
    {
        var query = new ProfileOrderQuery(search, "all", 1);
        var matching = query.SearchVisible(new[] { Example() }.AsQueryable());
        var row = Assert.Single(query.Rows(matching, Array.Empty<Partner>().AsQueryable(), 9, 1));
        Assert.True(row.IsCustom);
        Assert.False(row.IsShared);
        Assert.Equal(6, row.ItemCount);
        Assert.Equal(2, row.Lines.Count);
        Assert.Equal(first, row.Lines[0].ProductName);
        Assert.DoesNotContain(row.Lines, line => line.Sku == "SHIP");
        Assert.Equal(1, row.RemainingLineCount);
    }

    [Theory]
    [InlineData("доставка")]
    [InlineData("SHIP")]
    [InlineData("Recipient")]
    [InlineData("Private")]
    [InlineData("1234")]
    public void ServiceAndPrivateFieldsCannotBeUsedToFindAnOrder(string search)
    {
        var query = new ProfileOrderQuery(search, "all", 1);
        Assert.Empty(query.SearchVisible(new[] { Example() }.AsQueryable()));
    }

    [Theory]
    [InlineData("active", 3, 5)]
    [InlineData("done", 2, 10)]
    [InlineData("unknown", 4, 15)]
    public void CountsUseTheSearchAndVisibilityScopeBeforeFilteringAndPaging(string filter, int lastPage, int lastSize)
    {
        var orders = Enumerable.Range(1, 100).Select(n => new Order
        {
            N = n, CreatedAt = DateTime.UnixEpoch, UserN = n > 90 ? 2 : 1, Status = (OrderStatus)(n % 5),
            OrderItems = [new() { N = n, ProductName = n <= 75 ? "Chair" : "Sofa", Sku = "123", Quantity = 1 }]
        }).AsQueryable();
        var query = new ProfileOrderQuery("chair", filter, int.MaxValue);
        var matching = query.SearchVisible(orders.Where(o => o.UserN == 1));
        var counts = matching.GroupBy(o => o.Status).ToDictionary(g => g.Key, g => g.Count());
        var pages = query.Pages(counts);
        Assert.Equal((75, 45, 30, lastPage, lastPage), pages);
        var rows = query.Rows(matching, Array.Empty<Partner>().AsQueryable(), 1, pages.Page).ToList();
        Assert.Equal(lastSize, rows.Count);
        Assert.All(rows, row =>
        {
            Assert.True(row.N <= 75);
            if (filter == "active") Assert.True(row.Status < OrderStatus.Delivered);
            if (filter == "done") Assert.True(row.Status >= OrderStatus.Delivered);
        });
        Assert.Equal(rows.OrderByDescending(row => row.N), rows);
    }

    [Fact]
    public void CatalogueSkuIsOnlyUsedForLegacyLinesWithoutASnapshot()
    {
        var order = Example();
        var item = order.OrderItems.Last();
        item.Product = new Product { N = item.ProductN, Sku = "CURRENT" };
        var query = new ProfileOrderQuery("current", null, 1);
        var visible = new[] { order }.AsQueryable();
        Assert.Empty(query.SearchVisible(visible));

        item.Sku = null;
        var row = Assert.Single(query.Rows(query.SearchVisible(visible), Array.Empty<Partner>().AsQueryable(), 9, 1));
        Assert.Equal("CURRENT", row.Lines[0].Sku);
    }

    [Fact]
    public void InvalidInputDefaultsToFirstPageAndDoesNotSplitSurrogatePairs()
    {
        var term = new string('a', ProfileOrderQuery.SearchLimit - 1);
        var query = new ProfileOrderQuery(term + "🪑", "arbitrary", -2);
        Assert.Equal(term, query.Search);
        Assert.Equal("all", query.Filter);
        Assert.Equal((0, 0, 0, 1, 1), query.Pages(new Dictionary<OrderStatus, int>()));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(7)]
    public void SharedOrdersShowTheSiteAndItemsWithoutPrivateFields(int companyPartnerN)
    {
        var order = Example();
        order.DebitedAmount = 60m;
        order.CreditedAmount = 25m;
        var query = new ProfileOrderQuery(null, null, 1);
        var sites = new[] { new Partner { N = 5, CompanyPartnerN = companyPartnerN, SiteName = "Studio" } }.AsQueryable();
        var row = Assert.Single(query.Rows(new[] { order }.AsQueryable(), sites, 10, 1));
        Assert.True(row.IsShared);
        Assert.False(row.IsCustom);
        Assert.Equal("Studio", row.SiteName);
        var shared = ProfileOrderQuery.SharedDetails(order);
        Assert.Equal(order.TotalAmount, shared.TotalAmount);
        Assert.Equal(order.TotalAmount + 35m, row.TotalAmount);
        Assert.Equal(row.TotalAmount, shared.AmountDue);
        Assert.Equal(order.OrderItems.Count, shared.OrderItems.Count);
        Assert.Null(shared.ContactName);
        Assert.Null(shared.Comment);
        Assert.Null(shared.InquiryN);
        Assert.Null(shared.InquiryOfferN);
        Assert.Null(shared.DeliverySnapshot);
        Assert.Null(shared.WaybillNumber);
        Assert.All(shared.OrderItems, i => Assert.Null(i.ExecutionComment));
        Assert.NotNull(order.OrderItems.Last().ExecutionComment);
    }

    [Fact]
    public void PhotoUsesOnlyPublicSelectableVariantsAndFallsBackToLocalCover()
    {
        var product = new Product { N = 301, ImageUrl = "/cover.jpg", OptionKind = ProductOptionKind.Color };
        var variant = new ProductVariant
        {
            N = 42, ProductN = 301, Color = new CatalogColor(), ProductImageN = 4,
            Image = new ProductImage { N = 4, ProductN = 301, ImageUrl = "/ivory.jpg" }
        };
        Assert.Equal("/shop/ivory.jpg", PublicProductImages.Resolve(product, variant, "/shop"));
        variant.Color.IsActive = false;
        Assert.Equal("/shop/cover.jpg", PublicProductImages.Resolve(product, variant, "/shop"));
        variant.Color.IsActive = true;
        variant.Image.ImageUrl = "//invalid.example/image.jpg";
        Assert.Equal("/shop/cover.jpg", PublicProductImages.Resolve(product, variant, "/shop"));
        product.IsStaffOnly = true;
        Assert.Null(PublicProductImages.Resolve(product, variant, "/shop"));
        product.IsStaffOnly = false;
        product.ImageUrl = "https://invalid.example/image.jpg";
        Assert.Null(PublicProductImages.Resolve(product, variant, "/shop"));
        var details = new ProfileOrderDetailViewModel { Images = new Dictionary<(int, int?), string> { [(301, 42)] = "/ivory.jpg" } };
        Assert.Equal("/ivory.jpg", details.ImageUrlFor(new OrderItem { ProductN = 301, VariantN = 42 }));
        Assert.Empty(details.ImageUrlFor(new OrderItem { ProductN = 301, VariantN = 5 }));
        Assert.Empty(details.ImageUrlFor(new OrderItem { ProductN = 301, VariantN = 42, IsService = true }));
    }

    [Theory]
    [InlineData("Лина", "active", true)]
    [InlineData(null, "all", false)]
    public void SqlServerCanTranslateScopedSearchAndLimitedPreviewWithoutConnecting(string? search, string filter, bool mine)
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var query = new ProfileOrderQuery(search, filter, 1);
        var matching = query.SearchVisible(CustomerOrderAccess.OrderList(db, 9, mine, null));
        var sql = query.Rows(matching, db.Partners, 9, 1).ToQueryString();
        Assert.Contains("OrderItems", sql);
        Assert.Contains("OFFSET", sql);
        Assert.DoesNotContain("DeliverySnapshot", sql);
        Assert.DoesNotContain("ExecutionComment", sql);
        Assert.DoesNotMatch(@"COALESCE\(\[\w+\]\.\[Sku\],\s*\[\w+\]\.\[Sku\]\)", sql);
    }
}
