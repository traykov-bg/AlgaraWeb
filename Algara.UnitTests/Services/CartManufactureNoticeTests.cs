using System.Globalization;
using Algara.Data.Models;
using Algara.Data.Repositories;
using Algara.Web.Localization;
using Algara.Web.Services.Cart;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Moq;

namespace Algara.UnitTests.Services;

public sealed class CartManufactureNoticeTests
{
    private static readonly DateTime Now = new(2026, 12, 29);

    private static Product Model(int? stock) => new()
    {
        N = 1, Name = "Sofa", Sku = "P1", Price = 100, OrderMode = ProductOrderMode.AllowManufacture, StockQuantity = stock
    };

    [Theory]
    [InlineData(7, 5, null, 2, 3)]
    [InlineData(7, 7, null, 0, 5)]
    [InlineData(1, 3, null, 0, 5)]
    [InlineData(7, 6, 2, 2, 3)]
    [InlineData(7, 0, 0, 0, 5)]
    [InlineData(null, 0, 1, 1, 4)]
    [InlineData(5, 0, null, 5, 0)]
    [InlineData(200, 0, null, 5, 0)]
    [InlineData(1, 0, 200, 5, 0)]
    public void ReportsOnlyTheRequestedUnitsAndNeverSubtractsReservationsTwice(
        int? stock, int reserved, int? warehouseFree, int available, int manufacture)
    {
        var line = CartService.Evaluate(new(1, null, 5), Model(stock), Now, reserved, warehouseFree);
        Assert.Equal(CartLineIssue.None, line.Issue);
        Assert.Equal(available, line.AvailableQuantity);
        Assert.Equal(manufacture, line.ManufactureQuantity);
        Assert.Equal(500m, line.LineTotal);
        if (manufacture == 0) Assert.Null(line.ManufactureNotice(Mock.Of<IStringLocalizer<CartResources>>(MockBehavior.Strict)));
    }

    [Fact]
    public async Task RechecksEachVariantOnEditsAndNewStockWithoutChangingTheCart()
    {
        var product = Model(50);
        product.OptionKind = ProductOptionKind.Color;
        foreach (var id in new[] { 10, 11 })
            product.Variants.Add(new ProductVariant
            {
                N = id, ProductN = 1, Sku = "P1-" + id, StockQuantity = 8,
                Color = new CatalogColor { N = id, Name = "Color " + id }
            });
        var products = new Mock<IProductRepository>(MockBehavior.Strict);
        products.Setup(p => p.GetByNAsync(1)).ReturnsAsync(product);
        var stock = new Mock<IStockReservationReader>(MockBehavior.Strict);
        var free = 2;
        stock.Setup(s => s.ReadAsync(1, 10)).ReturnsAsync(() => new CartStock(0, free));
        stock.Setup(s => s.ReadAsync(1, 11)).ReturnsAsync(new CartStock(4));
        var cart = new CartService(products.Object, new MemoryCart(), TimeProvider.System, stock.Object);

        Assert.True((await cart.AddAsync(1, 10, 2)).Success);
        Assert.True((await cart.AddAsync(1, 11, 5)).Success);
        Assert.Equal(0, (await cart.GetAsync()).Lines[0].ManufactureQuantity);
        Assert.True((await cart.UpdateAsync(1, 10, 5)).Success);
        var changed = await cart.GetAsync();
        Assert.True(changed.CanQuote);
        Assert.Equal(3, changed.Lines[0].ManufactureQuantity);
        Assert.Equal(1, changed.Lines[1].ManufactureQuantity);
        Assert.True((await cart.UpdateAsync(1, 10, 1)).Success);
        Assert.Equal(0, (await cart.GetAsync()).Lines[0].ManufactureQuantity);
        free = 0;
        var refreshed = await cart.GetAsync();
        Assert.Equal(1, refreshed.Lines[0].ManufactureQuantity);
        Assert.Equal(6, refreshed.ItemCount);
    }

    [Fact]
    public void HiddenUnknownUnavailableOrIndividualProductsNeverGetAStandardManufactureNotice()
    {
        var staff = Model(1);
        staff.IsStaffOnly = true;
        var inactive = Model(1);
        inactive.IsActive = false;
        var service = Model(1);
        service.IsService = true;
        var other = Model(1);
        other.OrderMode = ProductOrderMode.StockOnly;
        var entry = new CartEntry(1, null, 5);
        var lines = new[]
        {
            CartService.Evaluate(entry, staff, Now),
            CartService.Evaluate(entry, inactive, Now),
            CartService.Evaluate(entry, service, Now),
            CartService.Evaluate(entry, other, Now),
            CartService.Evaluate(entry, other, Now, reserved: 1),
            CartService.Evaluate(entry, Model(null), Now),
            CartService.Evaluate(new(1, 99, 5), Model(1), Now),
            new CartLine { Entry = entry, IndividualManufacture = true, Availability = ProductAvailability.MadeToOrder }
        };
        var text = Mock.Of<IStringLocalizer<CartResources>>(MockBehavior.Strict);
        Assert.All(lines, line =>
        {
            Assert.Equal(0, line.AvailableQuantity);
            Assert.Equal(0, line.ManufactureQuantity);
            Assert.Null(line.ManufactureNotice(text));
        });
    }

    [Theory]
    [InlineData("bg", "5 бр.", "В наличност има 2 бр.", "Още 3 бр.", "няма наличност")]
    [InlineData("en", "selected 5", "2 in stock", "remaining 3", "out of stock")]
    public void NoticesDistinguishPartialAndFullManufactureInTheSelectedLanguage(
        string language, string ordered, string available, string missing, string none)
    {
        var original = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            using var services = new ServiceCollection().AddLogging()
                .AddLocalization(options => options.ResourcesPath = "Resources").BuildServiceProvider();
            var text = services.GetRequiredService<IStringLocalizer<CartResources>>();
            var entry = new CartEntry(1, null, 5);
            var partial = CartService.Evaluate(entry, Model(97), Now, reserved: 95).ManufactureNotice(text);
            var all = CartService.Evaluate(entry, Model(97), Now, reserved: 97).ManufactureNotice(text);
            Assert.False(text["PartlyInStock"].ResourceNotFound);
            Assert.Contains(ordered, partial);
            Assert.Contains(available, partial);
            Assert.Contains(missing, partial);
            Assert.DoesNotContain("97", partial);
            Assert.DoesNotContain("95", partial);
            Assert.Contains(ordered, all);
            Assert.Contains(none, all);
            Assert.DoesNotContain("97", all);
        }
        finally { CultureInfo.CurrentUICulture = original; }
    }

    private sealed class MemoryCart : ICartStore
    {
        private IReadOnlyList<CartEntry> entries = [];
        public IReadOnlyList<CartEntry> Read() => entries;
        public void Write(IReadOnlyList<CartEntry> updated) => entries = updated;
    }
}
