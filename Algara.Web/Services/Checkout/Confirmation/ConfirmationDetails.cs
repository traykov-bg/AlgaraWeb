using System.Globalization;
using System.Resources;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.Localization;
using Algara.Web.Services.Payments;
using Algara.Web.Services.Shipping;
using Algara.Web.ViewModels;

namespace Algara.Web.Services.Checkout;

internal sealed record ConfirmationLine(string Name, string Detail, int Quantity, decimal UnitPrice,
    bool IsService, bool Individual, int ItemNumber);

internal sealed record ConfirmationAmount(string Label, decimal Amount);

// Use the saved order and confirmed payment terms. Catalogue names, prices and availability can change.
internal sealed record ConfirmationDetails(string DeliveryTitle, string Destination, string Deadline,
    string DeliveryCost, string[] NextSteps, bool IsTest, ConfirmationLine[] Lines,
    ConfirmationAmount[] Totals, decimal Balance)
{
    private static readonly CultureInfo Bulgarian = CultureInfo.GetCultureInfo("bg-BG");
    private static readonly ResourceManager Store = new("Algara.Web.Resources.Localization.InformationResources",
        typeof(InformationResources).Assembly);

    internal static ConfirmationDetails From(Order order, OrderPaymentPlan? plan, bool splitRequested,
        decimal? paid)
    {
        var delivery = ProfileOrderDelivery.Read(order.DeliverySnapshot);
        var timing = LeadTimes.Read(order);
        var offer = order.InquiryN > 0 && order.InquiryOfferN > 0;
        var lines = order.OrderItems.Where(i => !OrderServiceLines.IsDelivery(i)).OrderBy(i => i.N)
            .Select(i => Describe(i, timing, offer)).ToArray();
        var freight = order.OrderItems.Where(OrderServiceLines.IsDelivery).ToArray();
        decimal? fee = freight.Length > 0 ? freight.Sum(i => i.Quantity * i.UnitPrice)
            : ReceivedOrderViewModel.ShouldShowSeparateDelivery(order, delivery) ? order.DeliveryAmount : null;
        var received = plan?.Paid ?? paid;
        var balance = Math.Max(0m, order.AmountDue - received.GetValueOrDefault());
        var method = delivery?.Method;
        var title = method switch
        {
            DeliveryMethod.Pickup => "Вземане от магазина",
            DeliveryMethod.OwnTransport => "Доставка от Алгара",
            DeliveryMethod.EcontOffice => "Еконт до офис",
            DeliveryMethod.EcontAddress => "Еконт до адрес",
            DeliveryMethod.SpeedyOffice => "Спиди до офис",
            DeliveryMethod.SpeedyAddress => "Спиди до адрес",
            _ => "Получаване на поръчката"
        };
        var deadline = timing?.OfferTerms != null ? "Според приетата оферта"
            : timing?.ExpectedBy is { } date ? "До " + date.ToString("d MMMM yyyy", Bulgarian) + " г."
            : "Срокът ще се уточни";
        var cost = fee switch { null => "", 0m => "Безплатно", _ => Euros(fee.Value) };
        var steps = new List<string>();
        if (splitRequested && timing?.CanSplit == true)
            steps.Add("Заявката за разделяне остава в сила. Срокът е за цялата поръчка, докато уточним с Вас датите и сумите за двете части.");
        if (method == DeliveryMethod.OwnTransport)
            steps.Add("Ще се свържем с Вас, за да уговорим деня и часа на доставката.");
        if (method == DeliveryMethod.Pickup)
            steps.Add("Ще се свържем с Вас, когато поръчката е готова за вземане.");
        steps.Add(Payment(order, plan, balance));
        if (method == DeliveryMethod.OwnTransport && !lines.Any(l => l.IsService))
            steps.Add("Качване и монтаж не са заявени.");
        if (timing?.OfferTerms is { Length: > 0 } terms) steps.Add(terms);
        var test = OrderSnapshotJson.Read(order.DeliverySnapshot).Field("IsTest").ValueKind == JsonValueKind.True;
        return new(title, Address(delivery), deadline, cost, steps.ToArray(), test, lines,
            Amounts(order, lines, fee, received, plan?.Deposit, method == DeliveryMethod.Pickup), balance);
    }

    private static ConfirmationLine Describe(OrderItem item, LeadEstimate? timing, bool offer)
    {
        var product = !string.IsNullOrWhiteSpace(item.ProductName) ? item.ProductName
            : item.IsService ? "Услуга" : $"Артикул № {item.ProductN}";
        var name = Join(" · ", product, item.VariantName);
        if (item.IsService) return new(name, "Услуга", item.Quantity, item.UnitPrice, true, false, item.N);

        var line = timing?.Lines.FirstOrDefault(l => l.ItemN == item.N && l.ProductN == item.ProductN &&
            l.VariantN == item.VariantN && l.Quantity == item.Quantity);
        var status = item.IndividualManufacture ? "Индивидуална изработка" : "";
        if (line != null && !item.IndividualManufacture)
            status = line.ReadyQuantity == item.Quantity ? "В наличност"
                : line.ReadyQuantity == 0 ? "Стандартен модел за изработка"
                : $"{line.ReadyQuantity} бр. в наличност, {line.Quantity - line.ReadyQuantity} бр. за изработка";
        if (line?.ReadyBy is { } by) status += " до " + by.ToString("dd.MM.yyyy", Bulgarian) + " г.";
        // The customer receipt shows specifications only on agreed inquiry goods.
        var detail = Join(" · ", string.IsNullOrWhiteSpace(item.Sku) ? null : "Код " + item.Sku,
            status, offer ? item.ExecutionComment : null);
        return new(name, detail, item.Quantity, item.UnitPrice, false, item.IndividualManufacture, item.N);
    }

    private static string Address(ProfileOrderDelivery? delivery)
    {
        if (delivery?.Method is not { } method) return "";
        if (method == DeliveryMethod.Pickup)
            return Join(", ", Store.GetString("Street", Bulgarian), Store.GetString("City", Bulgarian));
        var location = Join(" ", delivery.PostalCode, delivery.City);
        if (DeliveryQuoteService.IsOffice(method))
            return Join(", ", location, delivery.Office?.Name, delivery.Office?.Address ?? delivery.ResolvedAddress);
        return Join(", ", location, delivery.Address ?? delivery.ResolvedAddress, delivery.AddressDetails);
    }

    private static ConfirmationAmount[] Amounts(Order order, ConfirmationLine[] lines, decimal? fee,
        decimal? paid, decimal? deposit, bool pickup)
    {
        var totals = new List<ConfirmationAmount>();
        if (lines.Any(l => !l.IsService))
            totals.Add(new("Стоки", lines.Where(l => !l.IsService).Sum(l => l.Quantity * l.UnitPrice)));
        if (lines.Any(l => l.IsService))
            totals.Add(new("Услуги", lines.Where(l => l.IsService).Sum(l => l.Quantity * l.UnitPrice)));
        if (fee.HasValue) totals.Add(new(pickup ? "Вземане от магазина" : "Доставка", fee.Value));
        if (order.DebitedAmount > 0) totals.Add(new("Увеличение", order.DebitedAmount));
        if (order.CreditedAmount > 0) totals.Add(new("Намаление", -order.CreditedAmount));
        totals.Add(new("Общо с ДДС", order.AmountDue));
        if (paid.HasValue)
            totals.Add(new(paid > 0m && paid == deposit && paid < order.AmountDue ? "Платено капаро" : "Платено", paid.Value));
        return totals.ToArray();
    }

    private static string Payment(Order order, OrderPaymentPlan? plan, decimal balance)
    {
        if (balance == 0m) return "Не се дължи доплащане.";
        if (plan?.IsBank != true && order.DeferredPaymentDays > 0)
            return $"За остатъка важи уговореното отсрочено плащане за {order.DeferredPaymentDays} дни.";
        if (plan == null)
            return "За уточнение на плащането се свържете с нас преди превод.";
        if (plan.IsBank)
        {
            if (plan.WaitingForReadiness)
                return "Изчакайте известието ни за готовност, преди да преведете остатъка по банка.";
            if (plan.Iban == null || plan.Recipient == null)
                return "Свържете се с нас за банковите данни преди превод.";
            return $"Преведете остатъка по банка на {plan.Recipient}. IBAN {plan.Iban}. Основание „{plan.Reference}“.";
        }
        if (plan.IsPickupPos) return "Платете остатъка с карта на ПОС терминала в магазина.";
        if (CashPaymentLimit.Reached(order.AmountDue))
            return "Свържете се с нас, за да уточним безкасовото плащане.";
        if (plan.Method == DeliveryMethod.Pickup) return "Платете остатъка при вземане от магазина.";
        if (plan.Method == DeliveryMethod.OwnTransport)
            return "При получаване платете остатъка на екипа за доставка.";

        var payment = new CustomerPaymentSummary(order, plan);
        if (payment.VerifyCourierBalance)
            return "Свържете се с нас преди получаване, за да уточним сумата за куриера.";
        var collection = plan.CourierCollection(order.DeliveryAmount);
        return Join(" ", collection > 0m ? $"Наложен платеж {Euros(collection)}." : null,
            payment.SeparateCourierFee is { } fee ? $"Платете отделно на куриера {Euros(fee)} за доставката." : null);
    }

    private static string Euros(decimal amount) => amount.ToString("N2", Bulgarian).Replace('\u00A0', ' ') + " €";

    private static string Join(string separator, params string?[] parts) =>
        string.Join(separator, parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));
}
