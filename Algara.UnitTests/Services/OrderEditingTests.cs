using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Services.Checkout;

namespace Algara.UnitTests.Services;

public sealed class OrderEditingTests
{
    [Theory]
    [InlineData(OrderStatus.Pending, true)]
    [InlineData(OrderStatus.Confirmed, true)]
    [InlineData(OrderStatus.Shipped, false)]
    [InlineData(OrderStatus.Delivered, false)]
    [InlineData(OrderStatus.Cancelled, false)]
    public void EditingStopsAtDispatch(OrderStatus status, bool allowed) => Assert.Equal(allowed, OrderEditingService.CanEdit(new() { Status = status }));

    [Fact]
    public void AdditionalRowsStaySeparateAndDeliveryIsEditedOnce()
    {
        var order = new Order { DeliveryAmount = 20, OrderItems = [
            new() { N = 1, ProductN = 3, ProductName = "Стока", Quantity = 2, UnitPrice = 400 },
            new() { N = 2, ProductN = 17, IsService = true, ServiceRole = ServiceProductRoles.Additional, ProductName = "Качване", Quantity = 1, UnitPrice = 50 },
            new() { N = 3, ProductN = 17, IsService = true, ServiceRole = ServiceProductRoles.Additional, ProductName = "Опаковка", Quantity = 1, UnitPrice = 30 },
            new() { N = 4, ProductN = 18, IsService = true, ServiceRole = ServiceProductRoles.Delivery, ProductName = "Доставка", Quantity = 1, UnitPrice = 20 }
        ] };
        var form = OrderEditingService.FromOrder(order);
        Assert.Equal(3, form.Lines.Count);
        Assert.Equal(new[] { "Качване", "Опаковка" }, form.Lines.Where(l => l.IsService).Select(l => l.Name));
        Assert.Equal("20.00", form.DeliveryAmount);
        Assert.Equal("400.00", form.Lines[0].UnitPrice);
        Assert.False(form.CustomerAgreed);
        Assert.Null(form.PreviewToken);
    }

    [Theory]
    [InlineData("10,25", false, true)]
    [InlineData("10.25", false, true)]
    [InlineData("0", true, true)]
    [InlineData("0", false, false)]
    [InlineData("1.001", true, false)]
    [InlineData("-1", true, false)]
    [InlineData("1e2", false, false)]
    [InlineData("1,000.00", false, false)]
    public void AmountsAreExactCentsAndOnlyServicesCanBeFree(string input, bool service, bool expected) =>
        Assert.Equal(expected, OrderEditingService.TryAmount(input, service, out _));

    [Fact]
    public void AddedUnitsDoNotInheritManufactureReadiness()
    {
        var original = new OrderItem { IndividualManufacture = true, Quantity = 3, ReadyQuantity = 2, ExecutionComment = "Размер 200" };
        Assert.Equal(2, OrderEditingService.RetainedReady(original, 5, "Размер 200"));
        Assert.Equal(1, OrderEditingService.RetainedReady(original, 1, "Размер 200"));
        Assert.Equal(0, OrderEditingService.RetainedReady(original, 3, "Размер 240"));
        Assert.Equal(0, OrderEditingService.RetainedReady(null, 3, "Размер 200"));
    }

    [Theory]
    [InlineData(StaffRoles.Moderator)]
    [InlineData(StaffRoles.OrderManager)]
    [InlineData(StaffRoles.CatalogEditor)]
    public void EditingRequiresItsOwnExplicitGrant(string role) => Assert.DoesNotContain(PermissionCatalog.Orders.Edit, PermissionCatalog.DefaultGrants(role));
}
