using Algara.Data.Models;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Payments;

namespace Algara.UnitTests.Services;

public class OrderServiceLifecycleTests
{
    [Fact]
    public void DifferentNamedServicesFromSameProductRemainSeparateWhenAllocated()
    {
        var first = Service(101, "Качване до етаж", 80m);
        var second = Service(205, "Специална опаковка", 30m);
        var allocation = OrderSplitServices.Allocate([first, second], new Dictionary<int, decimal> { [101] = 25m, [205] = 30m }, []);
        Assert.NotNull(allocation);
        Assert.Equal(110m, allocation.Sum(x => x.Remaining + x.Separated));
        Assert.Equal(55m, allocation[0].Remaining);
        var moved = allocation.Select(x => OrderSplitServices.Copy(x.Source, x.Separated)).ToList();
        Assert.All(moved, line => { Assert.Equal(77, line.ProductN); Assert.True(line.IsService); Assert.Equal(1, line.Quantity); Assert.Equal(0, line.ReadyQuantity); Assert.Equal(0, line.DeductedQuantity); Assert.Equal(0, line.ReservedQuantity); });
        Assert.Equal("Качване до етаж", moved[0].ProductName);
        Assert.Equal("Специална опаковка", moved[1].ProductName);
        Assert.Equal(ServiceProductRoles.Additional, moved[0].ServiceRole);
        Assert.Equal("AGREED-SERVICE", moved[0].Sku);
        Assert.Equal("Agreed exact scope", moved[0].ExecutionComment);
        Assert.Equal(99m, moved[0].CatalogUnitPrice);
        Assert.Equal(25m, moved[0].UnitPrice);
        Assert.Equal(30m, moved[1].UnitPrice);
    }

    [Fact]
    public void ZeroPriceAssemblyMovesOnlyByExplicitSelection()
    {
        var assembly = Service(900, "Безплатен монтаж", 0m); assembly.ServiceRole = ServiceProductRoles.Assembly;
        var retained = OrderSplitServices.Allocate([assembly], new Dictionary<int, decimal>(), []);
        var transferred = OrderSplitServices.Allocate([assembly], new Dictionary<int, decimal>(), [900]);
        Assert.False(Assert.Single(retained!).MoveZero);
        Assert.True(Assert.Single(transferred!).MoveZero);
        Assert.Equal(ServiceProductRoles.Assembly, OrderSplitServices.Copy(assembly, 0).ServiceRole);
    }

    [Theory]
    [InlineData(-1)] [InlineData(20.001)] [InlineData(101)]
    public void InvalidAmountsCannotChangeServiceAllocation(decimal amount)
    {
        var line = Service(50, "Scope", 100m);
        Assert.Null(OrderSplitServices.Allocate([line], new Dictionary<int, decimal> { [50] = amount }, []));
        Assert.Equal(100m, line.UnitPrice);
    }

    [Fact]
    public void ForgedLineAndDeliveryAllocationsAreRejected()
    {
        var line = Service(50, "Scope", 100m);
        Assert.Null(OrderSplitServices.Allocate([line], new Dictionary<int, decimal> { [51] = 1 }, []));
        Assert.Null(OrderSplitServices.Allocate([line], new Dictionary<int, decimal>(), [50]));
        line.ServiceRole = ServiceProductRoles.Delivery;
        Assert.Null(OrderSplitServices.Allocate([line], new Dictionary<int, decimal>(), []));
        line.ServiceRole = ServiceProductRoles.Additional; line.UnitPrice = 0;
        Assert.Null(OrderSplitServices.Allocate([line], new Dictionary<int, decimal>(), [50, 50]));
    }

    [Fact]
    public void ServiceCannotEnterPhysicalQuantityTransferOrManufactureDepositRule()
    {
        var service = Service(40, "Assembly", 20m);
        service.IndividualManufacture = service.RequiresManufacturing = true;
        service.ReservedQuantity = service.DeductedQuantity = service.ReadyQuantity = 1;
        Assert.Equal(0, OrderSplitService.ReadyQuantity(service));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrderSplitQuantities.Transfer(service, 1));
        Assert.False(PaymentRules.RequiresDeposit(new Order { DeliverySnapshot = "{\"Method\":0}", OrderItems = [service] }));
    }

    [Theory]
    [InlineData(OrderStatus.Shipped)] [InlineData(OrderStatus.Delivered)]
    public void RevisedConfirmedOrderRequiresDepositEvenWithDeferredBalance(OrderStatus target)
    {
        var order = RevisedOrder();
        Assert.True(OrderLifecycleService.RechecksDeposit(order, target));
        var notice = OrderStatusPaymentNotice.Create(order, target, 100m, false, 30, false);
        Assert.NotNull(notice);
        Assert.Contains("60%", notice.Message);
        Assert.Contains("180,00", notice.Message);
        Assert.Contains("80,00", notice.Message);
        Assert.Contains("Нямате право", notice.Message);
        Assert.Null(OrderStatusPaymentNotice.Create(order, target, 180m, false, 30, true));
    }

    [Theory]
    [InlineData("ServiceAmounts[9873]", "12,50", true)]
    [InlineData("ServiceAmounts[9873]", "12.50", true)]
    [InlineData("ServiceAmounts[9873]]", "12.50", false)]
    [InlineData("ServiceAmounts[", "12.50", false)]
    [InlineData("ServiceAmounts[0]", "12.50", false)]
    [InlineData("ServiceAmounts[9873]", "1e2", false)]
    public async Task SplitBindingAcceptsPersistedItemIdsAndRejectsMalformedAmounts(string key, string value, bool valid)
    {
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        http.Request.ContentType = "application/x-www-form-urlencoded";
        http.Request.Form = new Microsoft.AspNetCore.Http.FormCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues> { [key] = value });
        var action = new Microsoft.AspNetCore.Mvc.ActionContext(http, new Microsoft.AspNetCore.Routing.RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
        var metadata = new Microsoft.AspNetCore.Mvc.ModelBinding.EmptyModelMetadataProvider().GetMetadataForType(typeof(Dictionary<int, decimal>));
        var binding = Microsoft.AspNetCore.Mvc.ModelBinding.DefaultModelBindingContext.CreateBindingContext(action,
            new Microsoft.AspNetCore.Mvc.ModelBinding.CompositeValueProvider(), metadata, null, "ServiceAmounts");
        await new OrderServiceAmountsBinder().BindModelAsync(binding);
        // MVC validates bound entries after this binder returns; successful values are
        // still Unvalidated here, so IsValid is not the binder's success signal.
        Assert.Equal(valid ? 0 : 1, action.ModelState.ErrorCount);
        Assert.Equal(value, action.ModelState[key]!.AttemptedValue);
        var result = Assert.IsType<Dictionary<int, decimal>>(binding.Result.Model);
        if (valid) Assert.Equal(12.50m, result[9873]); else Assert.Empty(result);
    }

    [Fact]
    public void DirectHandoverNoticeIncludesBothRevisedDepositAndFullBalance()
    {
        var notice = OrderStatusPaymentNotice.Create(RevisedOrder(), OrderStatus.Delivered, 100m, false, 0, true);
        Assert.NotNull(notice);
        Assert.Contains("80,00", notice.Message);
        Assert.Contains("200,00", notice.Message);
        Assert.Contains("причина за изключение", notice.Message);
    }

    [Fact]
    public void PreviouslyWaivedUneditedDepositIsNotReappliedAtDispatch()
    {
        var order = RevisedOrder(); order.DepositRecheckRequired = false;
        Assert.False(OrderLifecycleService.RechecksDeposit(order, OrderStatus.Shipped));
        Assert.Null(OrderStatusPaymentNotice.Create(order, OrderStatus.Shipped, 0m, false, 0, true));
        order.DepositRecheckRequired = true;
        Assert.Null(OrderStatusPaymentNotice.Create(order, OrderStatus.Confirmed, 0m, false, 0, true));
        Assert.Null(OrderStatusPaymentNotice.Create(order, OrderStatus.Shipped, 0m, true, 0, true));
        order.Status = OrderStatus.Shipped;
        Assert.False(OrderLifecycleService.RechecksDeposit(order, OrderStatus.Delivered));
    }

    private static Order RevisedOrder() => new() { Status = OrderStatus.Confirmed, DepositRecheckRequired = true, DepositRequired = true, DepositPercent = 60m, TotalAmount = 300m };
    private static OrderItem Service(int n, string name, decimal amount) => new() { N = n, ProductN = 77, ProductName = name, Sku = "AGREED-SERVICE", Quantity = 1, UnitPrice = amount,
        IsService = true, ServiceRole = ServiceProductRoles.Additional, CatalogUnitPrice = 99m, ExecutionComment = "Agreed exact scope" };
}
