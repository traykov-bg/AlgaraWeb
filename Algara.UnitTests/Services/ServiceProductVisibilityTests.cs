using Algara.Data.Models;
using Algara.Data.Repositories;
using Algara.Web.Controllers;
using Algara.Web.Services.Cart;
using Algara.Web.Services.Inquiries;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Algara.UnitTests.Services;

public sealed class ServiceProductVisibilityTests
{
    private static Product ServiceProduct(bool staffOnly = false) => new()
    {
        N = 7, Name = "Assembly", Sku = "ASSEMBLY", Price = 100,
        IsActive = true, IsService = true, IsStaffOnly = staffOnly,
        // Even contradictory old or forged goods data cannot make a service purchasable.
        StockQuantity = 99, IsUpholstered = true
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicDetailRejectsServicesRegardlessOfStaffOnlyFlag(bool staffOnly)
    {
        var repository = new Mock<IProductRepository>(MockBehavior.Strict);
        repository.Setup(r => r.GetPublicDetailAsync(7)).ReturnsAsync(ServiceProduct(staffOnly));
        var controller = new ProductController(repository.Object,
            Mock.Of<ICategoryRepository>(MockBehavior.Strict), NullLogger<ProductController>.Instance);

        Assert.IsType<NotFoundResult>(await controller.Detail(7));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ServiceCannotBeAddedUpdatedOrQuotedAsGoods(bool staffOnly)
    {
        var product = ServiceProduct(staffOnly);
        var repository = new Mock<IProductRepository>(MockBehavior.Strict);
        repository.Setup(r => r.GetByNAsync(7)).ReturnsAsync(product);
        var store = new MemoryCart(new CartEntry(7, null, 1));
        var service = new CartService(repository.Object, store, TimeProvider.System);

        Assert.Equal(CartLineIssue.InactiveProduct, (await service.AddAsync(7, null, 1)).Issue);
        Assert.Equal(CartLineIssue.InactiveProduct, (await service.UpdateAsync(7, null, 2)).Issue);
        var cart = await service.GetAsync();
        var line = Assert.Single(cart.Lines);
        Assert.Equal(CartLineIssue.InactiveProduct, line.Issue);
        Assert.Null(line.UnitPrice);
        Assert.False(cart.CanQuote);
        Assert.Equal(0, store.WriteCount);
        Assert.Equal(1, Assert.Single(store.Read()).Quantity);
        Assert.Equal(99, product.StockQuantity);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ServiceCannotBecomeAnInquiryGoodsOrManufacturingLine(bool staffOnly)
    {
        var product = ServiceProduct(staffOnly);

        Assert.Null(InquiryOfferBuilder.Selection(product, null, 1, DateTime.UtcNow));
        Assert.Null(InquiryProductSelection.Describe(product, null, 1, "en"));
        Assert.Equal(ProductAvailability.Unknown, product.GetAvailability());
    }

    [Fact]
    public void OrdinaryStaffOnlyProductStillSupportsAgreedIndividualManufacture()
    {
        var product = ServiceProduct(true);
        product.IsService = false;

        var line = Assert.IsType<AgreedOfferLine>(InquiryOfferBuilder.Selection(product, null, 1, DateTime.UtcNow));

        Assert.Equal(product.N, line.ProductN);
        Assert.True(line.IndividualManufacture);
        Assert.Equal(product.Price, line.UnitPrice);
    }

    private sealed class MemoryCart(params CartEntry[] entries) : ICartStore
    {
        private IReadOnlyList<CartEntry> values = entries;
        public int WriteCount { get; private set; }
        public IReadOnlyList<CartEntry> Read() => values;
        public void Write(IReadOnlyList<CartEntry> updated)
        {
            values = updated.ToArray();
            WriteCount++;
        }
    }
}
