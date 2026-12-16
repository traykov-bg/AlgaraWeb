using Algara.Data.Models;
using Algara.Web.Services;
using Algara.Web.Services.Shipping;

namespace Algara.UnitTests.Services;

public class AdminOrderReadTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("""{"Method":"1"}""")]
    [InlineData("""{"Method":6}""")]
    [InlineData("""{"Method":1.2}""")]
    [InlineData("""{"Method":null}""")]
    public void Missing_or_ambiguous_delivery_is_never_assumed_to_be_pickup(string? json)
    {
        Assert.Null(OrderSnapshotJson.Read(json).Method());
        Assert.Equal("Без данни", AdminOrderRead.Label(OrderSnapshotJson.Read(json).Method()));
        if (json != null)
        {
            var old = Algara.Web.Services.Checkout.OrderSplitService.ReadDestination(json);
            Assert.False(Enum.IsDefined(old.Method));
            Assert.True(Algara.Web.Services.Payments.PaymentRules.RequiresDeposit(new Order { DeliverySnapshot = json }));
        }
    }

    [Theory]
    [InlineData(0, "Вземане от магазина")]
    [InlineData(1, "Собствен транспорт")]
    [InlineData(2, "Еконт до офис")]
    [InlineData(3, "Еконт до адрес")]
    [InlineData(4, "Спиди до офис")]
    [InlineData(5, "Спиди до адрес")]
    public void Filter_and_summary_share_the_numeric_delivery_method(int value, string label)
    {
        var delivery = OrderSnapshotJson.Read($$"""{"Method":{{value}},"City":"Пловдив","Office":{"Name":"Център"} }""");
        Assert.Equal((DeliveryMethod)value, delivery.Method());
        Assert.Equal(label, AdminOrderRead.Label(delivery.Method()));
        Assert.Equal("Пловдив", delivery.Text("City"));
        Assert.Equal("Център", delivery.Field("Office").Text("Name"));
    }

    [Theory]
    [InlineData(OrderStatus.Confirmed, 0, false, "Без история", null)]
    [InlineData(OrderStatus.Confirmed, 0, true, "Остатък", 100)]
    [InlineData(OrderStatus.Confirmed, 16, true, "Остатък", 84)]
    [InlineData(OrderStatus.Delivered, 100, true, "Платена", null)]
    [InlineData(OrderStatus.Delivered, 112, true, "Надплатено", 12)]
    [InlineData(OrderStatus.Cancelled, 16, true, "За връщане", 16)]
    [InlineData(OrderStatus.Cancelled, 0, true, "Няма остатък", null)]
    public void Balance_describes_what_is_left_to_collect_or_return(OrderStatus status, int paid, bool tracked, string label, int? amount)
    {
        var result = AdminOrderRead.Balance(new Order { Status = status, TotalAmount = 100m }, paid, tracked);
        Assert.Equal(label, result.Label);
        Assert.Equal((decimal?)amount, result.Amount);
    }
}
