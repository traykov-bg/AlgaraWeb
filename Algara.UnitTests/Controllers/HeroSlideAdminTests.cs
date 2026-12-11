using Algara.Data.Models;
using Algara.Data.Repositories;
using Algara.Identity.Data;
using Algara.Web.Controllers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Algara.UnitTests.Controllers;

public sealed class HeroSlideAdminTests
{
    [Fact]
    public async Task HeroSlides_PreservesPublicSequenceAndKeepsInactiveSlidesInTheirStoredPositions()
    {
        // GetAllAsync returns DisplayOrder, then N, just like GetActiveOrderedAsync.
        HeroSlide[] stored =
        [
            new() { N = 8, DisplayOrder = 0, Title = "Zebra" },
            new() { N = 2, DisplayOrder = 3, Title = "Archived", IsActive = false },
            new() { N = 3, DisplayOrder = 3, Title = "Maple" },
            new() { N = 5, DisplayOrder = 3, Title = "Amber" }
        ];
        var slides = new Mock<IHeroSlideRepository>(MockBehavior.Strict);
        slides.Setup(r => r.GetAllAsync()).ReturnsAsync(stored);
        await using var shop = new ProductAdminTestContext([], [], []);
        await using var identity = new StaffAccessTestContext();
        var controller = new AdminController(shop, identity,
            Mock.Of<IProductRepository>(), Mock.Of<ICategoryRepository>(), Mock.Of<IOrderRepository>(),
            slides.Object, Mock.Of<IPromotionRepository>(), Mock.Of<IUserService>(),
            NullLogger<AdminController>.Instance, Mock.Of<IWebHostEnvironment>());

        var view = Assert.IsType<ViewResult>(await controller.HeroSlides());
        var rows = Assert.IsAssignableFrom<IEnumerable<HeroSlide>>(view.Model).ToArray();

        Assert.Equal(new[] { 8, 2, 3, 5 }, rows.Select(s => s.N));
        Assert.Equal(new[] { 8, 3, 5 }, rows.Where(s => s.IsActive).Select(s => s.N));
    }
}
