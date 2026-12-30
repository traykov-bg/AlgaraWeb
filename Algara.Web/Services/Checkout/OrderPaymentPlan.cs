using System.Text.Json;
using System.Text.Json.Nodes;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.Services.Shipping;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Checkout;

public sealed record OrderPaymentPlan(DeliveryMethod Method, string Choice, decimal Paid, decimal Due,
    decimal Remaining, decimal Deposit, decimal UpfrontDue, decimal BankDue, bool WaitingForReadiness,
    string? Recipient, string? Iban, string Reference, bool Exempt)
{
    public string? Bank { get; init; }
    public string? Bic { get; init; }
    public bool RecipientPaysShipping { get; init; }
    public decimal CourierCollection(decimal delivery) => IsBank ? 0m :
        Math.Max(0m, Remaining - UpfrontDue - (RecipientPaysShipping ? delivery : 0m));
    public bool IsBank => CheckoutPayment.Bank(Choice);
    public bool IsPickupPos => Method == DeliveryMethod.Pickup && Choice == CheckoutPayment.StorePos;

    public static async Task<OrderPaymentPlan?> LoadAsync(ShopDbContext db, Order order, CancellationToken ct)
    {
        if (order.Status == OrderStatus.Cancelled || CheckoutPayment.Choice(order) == null) return null;
        var paid = await db.OrderPayments.Where(p => p.OrderN == order.N).SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;
        var exempt = order.DepositExempt ?? (await PaymentRules.PartnerAsync(db, order, ct))?.DepositExempt == true;
        var account = await TransferAccount.MerchantAsync(db, ct);
        return Calculate(order, paid, exempt, account);
    }

    internal static OrderPaymentPlan? Calculate(Order order, decimal paid, bool exempt, Partner? account)
    {
        var snapshot = OrderSnapshotJson.Read(order.DeliverySnapshot);
        if (order.Status == OrderStatus.Cancelled || snapshot.Method() is not { } method ||
            CheckoutPayment.Choice(order) is not { } choice) return null;
        var due = Math.Max(0m, order.AmountDue);
        var remaining = Math.Max(0m, due - paid);
        var deposit = Math.Min(due, PaymentRules.Deposit(order, exempt));
        var upfront = order.Status == OrderStatus.Pending
            ? Math.Max(0m, (choice == CheckoutPayment.Transfer ? due : deposit) - paid) : 0m;
        var wait = order.Status == OrderStatus.Confirmed && choice == CheckoutPayment.Split && remaining > 0m &&
            snapshot.Field("BalanceRequested").ValueKind != JsonValueKind.True;
        var transfer = order.Status == OrderStatus.Pending ? upfront :
            CheckoutPayment.Bank(choice) && !wait ? remaining : 0m;
        // Never direct an existing order to another company's bank account.
        var merchant = snapshot.Field("MerchantN");
        var sameCompany = merchant.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ||
            merchant.ValueKind == JsonValueKind.Number && merchant.TryGetInt32(out var id) && id == account?.N;
        var show = transfer > 0m && sameCompany && TransferAccount.Valid(account?.TransferRecipient, account?.TransferIban);
        return new(method, choice, paid, due, remaining, deposit, upfront, transfer, wait,
            show ? account!.TransferRecipient : null, show ? account!.TransferIban : null,
            $"Поръчка {order.N}", exempt && order.DepositRequired)
        {
            RecipientPaysShipping = snapshot.Field("RecipientPaysShipping").ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => deposit == 0m && !CheckoutPayment.Bank(choice)
            },
            Bank = show ? account!.TransferBank : null, Bic = show ? account!.TransferBic : null
        };
    }

    internal static string MarkRequested(string snapshot)
    {
        var details = JsonNode.Parse(snapshot)!.AsObject();
        details["BalanceRequested"] = true;
        return DeliverySnapshotJson.Serialize(details);
    }

    internal string EmailText()
    {
        string Eur(decimal amount) => amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " EUR";
        string text = $"\nОбщо / Total {Eur(Due)}. Платено / Paid {Eur(Paid)}.";
        if (Remaining == 0) return text + " Няма доплащане. / Paid in full.";
        if (BankDue > 0m)
        {
            text += $"\n{(UpfrontDue > 0 && Deposit > 0 && Choice != CheckoutPayment.Transfer ? "Капаро / Deposit" : "Банков превод / Bank transfer")} {Eur(BankDue)}.";
            text += Iban == null ? " Свържете се с нас за банковите данни. / Contact us for bank details." :
                $"\nПолучател / Beneficiary {Recipient}\nIBAN {Iban}" +
                (Bank != null ? $"\nБанка / Bank {Bank}" : "") + (Bic != null ? $"\nBIC {Bic}" : "") +
                $"\nОснование / Reference {Reference}";
        }
        var rest = Remaining - BankDue;
        if (rest > 0)
        {
            var how = IsBank ? "по банка при готовност / by transfer when ready" :
                IsPickupPos ? "с карта на ПОС терминал в магазина / by card at the in-store POS terminal" :
                Method == DeliveryMethod.Pickup ? "на място в магазина / in store" :
                Method == DeliveryMethod.OwnTransport ? "на екипа / to the delivery team" :
                "при куриера / to the courier";
            text += $"\nОстатък / Balance {Eur(rest)} · {how}.";
        }
        return text;
    }
}
