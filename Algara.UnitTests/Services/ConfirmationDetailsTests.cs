using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Shipping;

namespace Algara.UnitTests.Services;

public sealed class ConfirmationDetailsTests
{
    private static Order Confirmed(string destination, decimal total = 100m, decimal delivery = 0m) => new()
    {
        N = 71, Status = OrderStatus.Confirmed, DeliverySnapshot = destination,
        TotalAmount = total, DeliveryAmount = delivery,
        OrderItems = [new() { N = 1, ProductN = 35, ProductName = "Стол „А“", VariantName = "Бук",
            Quantity = 2, UnitPrice = (total - delivery) / 2m, Sku = "ST-35" }]
    };

    private static ConfirmationDetails Map(Order order, decimal paid = 0m, bool split = false) =>
        ConfirmationDetails.From(order, OrderPaymentPlan.Calculate(order, paid, false, null), split, paid);

    [Fact]
    public void ReadsConfirmedLinesAndDatesWithoutLookingUpTheCurrentCatalogue()
    {
        var order = Confirmed("""
            {"Method":1,"Payment":"OnReceipt","PaymentPlan":"v1","City":"Пловдив","PostalCode":"4023",
             "Address":"ул. „Примерна“ 7","AddressDetails":"ет. 2","Internal":"скрито"}
            """);
        order.TimingSnapshot = JsonSerializer.Serialize(LeadTimes.Calculate(new(5, 2, 1, 0, false, []),
            DeliveryMethod.OwnTransport, [new(1, 35, null, 2, 1, 5, false)], new DateOnly(2027, 1, 4)));
        order.DepositRequired = true;
        order.DepositPercent = 50;
        order.OrderItems.Single().ExecutionComment = "лична бележка";
        order.OrderItems.Single().CatalogUnitPrice = 77m;
        var data = Map(order, 50m, true);
        var line = Assert.Single(data.Lines);
        Assert.Equal("Стол „А“ · Бук", line.Name);
        Assert.Contains("ST-35", line.Detail);
        Assert.Contains("1 бр. в наличност, 1 бр. за изработка до 11.01.2027", line.Detail);
        Assert.DoesNotContain("лична бележка", line.Detail);
        Assert.False(line.Individual);
        Assert.Equal(2, line.Quantity);
        Assert.Equal(50m, line.UnitPrice);
        Assert.Equal("До 13 януари 2027 г.", data.Deadline);
        Assert.Equal("4023 Пловдив, ул. „Примерна“ 7, ет. 2", data.Destination);
        Assert.Equal("Безплатно", data.DeliveryCost);
        Assert.Contains(data.NextSteps, s => s.Contains("Заявката за разделяне"));
        Assert.Contains(data.NextSteps, s => s.Contains("екипа за доставка"));
        Assert.Contains(data.NextSteps, s => s.Contains("Качване и монтаж"));
        Assert.Contains(new ConfirmationAmount("Платено капаро", 50m), data.Totals);
        Assert.Equal(50m, data.Balance);
    }

    [Fact]
    public void IncludesAcceptedSpecificationsAndServicesWithoutDuplicatingTheDeliveryOrProjectingDates()
    {
        var order = Confirmed("""{"Method":1,"Payment":"OnReceipt"}""", 145m, 15m);
        order.InquiryN = 3;
        order.InquiryOfferN = 4;
        var chair = order.OrderItems.Single();
        chair.UnitPrice = 50m;
        chair.IndividualManufacture = true;
        chair.ExecutionComment = "По чертеж № 42";
        order.OrderItems.Add(new() { N = 4, IsService = true, ServiceRole = ServiceProductRoles.Delivery,
            ProductName = "Вътрешно име", Quantity = 1, UnitPrice = 15m });
        order.OrderItems.Add(new() { N = 2, IsService = true, ServiceRole = ServiceProductRoles.Assembly,
            ProductName = "Монтаж", Quantity = 1, UnitPrice = 30m, ExecutionComment = "Вътрешна бележка" });
        order.OrderItems.Add(new() { N = 3, IsService = true, ServiceRole = ServiceProductRoles.Additional,
            ProductName = "Качване", Quantity = 1, UnitPrice = 0m });
        order.CreditedAmount = 8m;
        order.DebitedAmount = 2m;
        const string terms = "Срок от 6 седмици след одобрение на чертежа.";
        order.TimingSnapshot = JsonSerializer.Serialize(LeadTimes.Calculate(new(5, 2, 1, 0, false, []),
            DeliveryMethod.OwnTransport, [new(1, 35, null, 2, 0, 5, false)], new DateOnly(2027, 1, 4), terms));
        var data = Map(order, 80m, true);
        Assert.Equal(new[] { "Стол „А“ · Бук", "Монтаж", "Качване" }, data.Lines.Select(l => l.Name));
        Assert.True(data.Lines[0].Individual);
        Assert.Contains("По чертеж № 42", data.Lines[0].Detail);
        Assert.DoesNotContain("Вътрешна бележка", data.Lines[1].Detail);
        Assert.True(data.Lines[1].IsService);
        Assert.Equal("Според приетата оферта", data.Deadline);
        Assert.Equal(terms, data.NextSteps[^1]);
        Assert.DoesNotContain(data.NextSteps, s => s.Contains("разделяне") || s.Contains("не са заявени"));
        Assert.Equal(new decimal[] { 100, 30, 15, 2, -8, 139, 80 }, data.Totals.Select(t => t.Amount));
        Assert.Equal(59m, data.Balance);
    }

    [Theory]
    [InlineData(true, "Наложен платеж 100,00 €.", true)]
    [InlineData(false, "Наложен платеж 108,79 €.", false)]
    public void DistinguishesRecipientAndSenderPaidCourierFees(bool recipientPays, string collection, bool separate)
    {
        var order = Confirmed(JsonSerializer.Serialize(new
        {
            Method = DeliveryMethod.EcontOffice, Office = new { Name = "Център", Address = "ул. „Примерна“ 4" },
            City = "София", Payment = "OnReceipt", PaymentPlan = "v1", RecipientPaysShipping = recipientPays, IsTest = true
        }), 108.79m, 8.79m);
        var data = Map(order);
        Assert.True(data.IsTest);
        Assert.Equal("Еконт до офис", data.DeliveryTitle);
        Assert.Equal("София, Център, ул. „Примерна“ 4", data.Destination);
        Assert.Equal("8,79 €", data.DeliveryCost);
        Assert.Equal(108.79m, data.Balance);
        var step = Assert.Single(data.NextSteps);
        Assert.Contains(collection, step);
        Assert.Equal(separate, step.Contains("отделно на куриера 8,79 €"));
    }

    [Fact]
    public void AShortCourierBalanceOrDeferredPaymentDoesNotPromptASecondPayment()
    {
        var order = Confirmed("""{"Method":5,"Payment":"OnReceipt","PaymentPlan":"v1","RecipientPaysShipping":true}""",
            108.79m, 8.79m);
        var data = Map(order, 106m);
        Assert.Equal(2.79m, data.Balance);
        Assert.Contains("уточним сумата за куриера", Assert.Single(data.NextSteps));
        order.DeferredPaymentDays = 30;
        Assert.Contains("отсрочено плащане за 30 дни", Assert.Single(Map(order).NextSteps));
        Assert.Contains("Не се дължи доплащане", Assert.Single(Map(order, 108.79m).NextSteps));
    }

    [Theory]
    [InlineData("StorePos", "ПОС терминала")]
    [InlineData("OnReceipt", "при вземане от магазина")]
    [InlineData("BankSplit", "Изчакайте известието")]
    [InlineData("BankTransfer", "банковите данни")]
    public void FollowsTheConfirmedPickupPaymentChoice(string choice, string expected)
    {
        var order = Confirmed(JsonSerializer.Serialize(new { Method = 0, Payment = choice, PaymentPlan = "v1" }));
        var data = Map(order, 20m);
        Assert.Contains("Освобождение", data.Destination);
        Assert.Contains("Пловдив", data.Destination);
        Assert.Contains(data.NextSteps, step => step.Contains(expected));
        Assert.DoesNotContain(data.NextSteps, step => step.Contains("IBAN"));
        Assert.Equal(80m, data.Balance);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"Method":99,"IsTest":true}""")]
    [InlineData("""{"Method":3,"Payment":"OnReceipt"}""")]
    public void OlderOrdersKeepActualPaymentsWithoutInventingTermsOrFreeShipping(string snapshot)
    {
        var order = Confirmed(snapshot);
        order.OrderItems.Single().UnitPrice = 40m; // incomplete legacy breakdown
        var data = Map(order, 25m);
        Assert.Equal(75m, data.Balance);
        Assert.Equal("", data.DeliveryCost);
        Assert.DoesNotContain(data.Totals, row => row.Label == "Доставка");
        Assert.Contains(new ConfirmationAmount("Платено", 25m), data.Totals);
        Assert.Contains("уточнение на плащането", Assert.Single(data.NextSteps));
        Assert.Equal(snapshot.Contains("IsTest"), data.IsTest);
        Assert.Equal("Срокът ще се уточни", data.Deadline);
    }
}
