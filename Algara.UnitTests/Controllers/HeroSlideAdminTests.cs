using System.Reflection;
using Algara.Data.Models;
using Algara.Data.Repositories;
using Algara.Identity.Data;
using Algara.Web.Authorization;
using Algara.Web.Controllers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Algara.UnitTests.Controllers;

public sealed class HeroSlideAdminTests
{
    private static List<HeroSlide> StoredSlides() =>
    [
        new() { N = 8, DisplayOrder = 0, Title = "Zebra" },
        new() { N = 2, DisplayOrder = 3, Title = "Archived", IsActive = false },
        new() { N = 3, DisplayOrder = 3, Title = "Maple" },
        new() { N = 5, DisplayOrder = 3, Title = "Amber" }
    ];

    [Fact]
    public void MovingSlidesResolvesTiesAndKeepsHiddenSlidesInTheSequence()
    {
        var stored = StoredSlides();
        Assert.True(HeroSlide.TryMove(stored, 2, 1, 3));
        Assert.Equal(new[] { 8, 3, 2, 5 }, stored.OrderBy(s => s.DisplayOrder).Select(s => s.N));
        Assert.Equal(new[] { 1, 2, 3, 4 }, stored.Select(s => s.DisplayOrder));
        Assert.True(HeroSlide.TryMove(stored, 3, -1, 8));
        Assert.Equal(new[] { 3, 8, 2, 5 }, stored.OrderBy(s => s.DisplayOrder).Select(s => s.N));
        Assert.Equal(new[] { 3, 8, 5 }, stored.Where(s => s.IsActive).OrderBy(s => s.DisplayOrder).Select(s => s.N));
    }

    [Theory]
    [InlineData(8, -1, 2)]
    [InlineData(5, 1, 3)]
    [InlineData(404, 1, 8)]
    [InlineData(3, 1, 2)]
    [InlineData(2, 2, 5)]
    [InlineData(2, 0, 2)]
    public void InvalidOrStaleMovesLeaveAllPositionsUnchanged(int n, int direction, int neighbor)
    {
        var stored = StoredSlides();
        Assert.False(HeroSlide.TryMove(stored, n, direction, neighbor));
        Assert.Equal(new[] { 8, 2, 3, 5 }, stored.Select(s => s.N));
        Assert.Equal(new[] { 0, 3, 3, 3 }, stored.Select(s => s.DisplayOrder));
    }

    [Fact]
    public void MovingSlidesRequiresContentEditingAndAntiforgery()
    {
        var method = typeof(AdminController).GetMethod(nameof(AdminController.HeroSlideMove))!;
        Assert.NotNull(method.GetCustomAttribute<HttpPostAttribute>());
        Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        Assert.Equal(new[] { "Content.View", "Content.Edit" }, method.GetCustomAttribute<RequirePermissionAttribute>()!.Permissions);
    }

    [Theory]
    [InlineData(true, "Success")]
    [InlineData(false, "Error")]
    public async Task MovingSlidesRedirectsToMovedRowWithResult(bool moved, string message)
    {
        var slides = new Mock<IHeroSlideRepository>(MockBehavior.Strict);
        var http = new DefaultHttpContext();
        slides.Setup(r => r.MoveAsync(3, -1, 2, http.RequestAborted)).ReturnsAsync(moved);
        await using var shop = new ProductAdminTestContext([], [], []);
        await using var identity = new StaffAccessTestContext();
        var controller = new AdminController(shop, identity,
            Mock.Of<IProductRepository>(), Mock.Of<ICategoryRepository>(), Mock.Of<IOrderRepository>(),
            slides.Object, Mock.Of<IPromotionRepository>(), Mock.Of<IUserService>(),
            NullLogger<AdminController>.Instance, Mock.Of<IWebHostEnvironment>())
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>())
        };
        Assert.IsType<BadRequestResult>(await controller.HeroSlideMove(3, -2, 2));
        Assert.IsType<BadRequestResult>(await controller.HeroSlideMove(3, -1, 3));
        var redirect = Assert.IsType<RedirectToActionResult>(await controller.HeroSlideMove(3, -1, 2));
        Assert.Equal(nameof(AdminController.HeroSlides), redirect.ActionName);
        Assert.Equal("slide-3", redirect.Fragment);
        Assert.True(controller.TempData.ContainsKey(message));
        slides.Verify(r => r.MoveAsync(3, -1, 2, http.RequestAborted), Times.Once);
    }

    [Fact]
    public async Task HeroSlides_PreservesPublicSequenceAndKeepsInactiveSlidesInTheirStoredPositions()
    {
        // GetAllAsync returns DisplayOrder, then N, just like GetActiveOrderedAsync.
        var stored = StoredSlides();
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
