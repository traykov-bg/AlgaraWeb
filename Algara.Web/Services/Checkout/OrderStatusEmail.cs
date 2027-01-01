using System.Text.Json;
using Algara.Data.Models;
using Algara.Identity.Models;
using Algara.Web.Services.Email;

namespace Algara.Web.Services.Checkout;

public static class OrderStatusEmail
{
    internal const string ViewOrder = "Преглед на поръчката / View order";

    private static string Deadline(DateTime utc) => OrderTime.InSofia(utc)
        .ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    public static string PendingNotice(Order order, OrderPaymentPlan? plan)
    {
        if (order.Status != OrderStatus.Pending || order.ExpiresAtUtc is not DateTime expiry || plan?.Paid > 0m)
            return "";
        return PendingText(expiry, plan?.UpfrontDue);
    }

    private static string PendingText(DateTime expiry, decimal? upfront)
    {
        var date = Deadline(expiry);
        var notice = $"\n\nАко до {date} ч. (София) поръчката остане непотвърдена и без отчетена сума, ще се анулира автоматично." +
            $"\nIf your order is still unconfirmed with no payment on record by {date} (Sofia time), it will be cancelled automatically.";
        return notice + (upfront switch
        {
            0m => "\nНе се изисква авансово плащане. Очаквайте потвърждение на поръчката. / No advance payment is required. Please wait for order confirmation.",
            > 0m => "\nАко вече сте превели сумата, свържете се с нас, преди да платите отново. / If you have already made a transfer, contact us before paying again.",
            _ => "\nСвържете се с нас при въпроси за потвърждението. / Please contact us with any questions about confirmation."
        });
    }

    internal static EmailOutboxMessage? ExpiryReminder(EmailOutboxFactory outbox, Order order,
        OrderPaymentAssessment terms, DateTime now)
    {
        if (order.Status != OrderStatus.Pending || !EmailOutboxFactory.IsMailbox(order.ContactEmail) ||
            order.ExpiresAtUtc is not DateTime expiry || expiry <= now || expiry <= DateTime.UtcNow) return null;
        var text = "Поръчката все още очаква потвърждение. / Your order is still awaiting confirmation." +
            PendingText(expiry, terms.KnownTerms ? terms.Required : null);
        try
        {
            return Message(outbox, order, text, reminder: true);
        }
        catch (ArgumentException) when (expiry <= DateTime.UtcNow)
        {
            // The final instant elapsed while sealing the outbox payload.
            return null;
        }
    }

    private static string CancellationReason(Order order)
    {
        var deadline = order.ExpiresAtUtc is DateTime expiry ? $" ({Deadline(expiry)}, Sofia)" : "";
        return $"Поръчката бе анулирана автоматично след изтичане на срока{deadline}. Към момента на анулиране тя беше непотвърдена и платената сума по нея беше нула." +
            $" / Your order was cancelled automatically after the deadline{deadline}. At cancellation, the order was unconfirmed and no funds remained on it.";
    }

    internal static EmailOutboxMessage BalanceRequest(EmailOutboxFactory outbox, Order order, OrderPaymentPlan payment)
    {
        var instruction = payment.Method == Shipping.DeliveryMethod.Pickup
            ? "Моля, преведете остатъка по банка преди вземане от магазина. / Please transfer the balance before collecting your order in store."
            : "Моля, преведете остатъка по банка преди изпращане. / Please transfer the balance before dispatch.";
        return Message(outbox, order, instruction + payment.EmailText(order));
    }

    public static EmailOutboxMessage? Create(EmailOutboxFactory outbox, Order order, bool expired = false,
        OrderPaymentPlan? payment = null, bool splitRequested = false, decimal? paid = null,
        StoreContactOptions? contact = null, IReadOnlyDictionary<int, byte[]>? images = null,
        ReturnTransportTariff? returnTariff = null)
    {
        if (!EmailOutboxFactory.IsMailbox(order.ContactEmail)) return null;
        var text = order.Status switch
        {
            OrderStatus.Confirmed => "Поръчката е потвърдена. / Your order has been confirmed.",
            OrderStatus.Shipped => "Поръчката е изпратена. / Your order has been dispatched.",
            OrderStatus.Cancelled when expired => CancellationReason(order),
            OrderStatus.Cancelled => "Поръчката е анулирана. / Your order has been cancelled.",
            _ => null
        };
        if (text != null && order.Status == OrderStatus.Shipped && !string.IsNullOrEmpty(order.WaybillNumber))
            text += "\nТоварителница / Waybill " + order.WaybillNumber;
        if (text == null) return null;
        if (order.Status == OrderStatus.Confirmed)
            text += LeadTimes.Read(order)?.EmailText(order, splitRequested);
        if (payment != null && order.Status is OrderStatus.Confirmed or OrderStatus.Shipped)
            text += payment.EmailText(order);
        OrderConfirmationAttachment? attachment = null;
        if (order.Status == OrderStatus.Confirmed)
        {
            // Freeze the exact edition, payment and delivery promises with this status transition.
            // A retry never re-reads the order, current catalogue or website.
            var terms = ConfirmationTerms.For(order, returnTariff);
            var details = ConfirmationDetails.From(order, payment, splitRequested, paid);
            var document = ConfirmationPdf.Create(order, details, terms, contact ?? new StoreContactOptions(), images);
            attachment = new(order.N, document);
            text += terms != null
                ? "\n\nВ приложения PDF ще намерите поръчката, Общите условия и формуляра за отказ." +
                  "\nThe attached PDF contains your order, the terms and conditions and a withdrawal form in Bulgarian."
                : "\n\nКъм писмото е приложено потвърждение на поръчката в PDF формат." +
                  "\nYour order confirmation is attached as a PDF in Bulgarian.";
        }
        return Message(outbox, order, text, attachment: attachment);
    }

    private static EmailOutboxMessage Message(EmailOutboxFactory outbox, Order order, string text, bool reminder = false,
        OrderConfirmationAttachment? attachment = null)
    {
        var test = false;
        if (order.DeliverySnapshot != null)
        {
            try
            {
                using var snapshot = JsonDocument.Parse(order.DeliverySnapshot);
                test = snapshot.RootElement.ValueKind == JsonValueKind.Object && snapshot.RootElement.TryGetProperty("IsTest", out var value) && value.ValueKind == JsonValueKind.True;
            }
            catch (JsonException) { /* Legacy snapshots must not prevent a status notification. */ }
        }
        if (test) text = "Тестова куриерска калкулация. / Test courier quote. " + text;
        var subject = (test ? "[TEST] " : "") + "Algara / Алгара — #" + order.N;
        if (reminder) subject += " · Напомняне / Reminder";
        return outbox.Create(order.ContactEmail!, subject, text, null, reminder ? order.ExpiresAtUtc : null, null,
            expiryReminderOrderN: reminder ? order.N : null, orderConfirmation: attachment);
    }
}
