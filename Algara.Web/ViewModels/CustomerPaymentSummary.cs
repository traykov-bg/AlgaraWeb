using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Shipping;

namespace Algara.Web.ViewModels;

// Only the order owner or a visitor with the private order link may see payment details.
public sealed class CustomerPaymentSummary
{
    public OrderPaymentPlan Plan { get; }
    public bool Pending { get; }
    public bool Delivered { get; }
    public int DeferredDays { get; }
    public DateOnly? DueOn { get; }
    public decimal? DepositPercent { get; }
    public bool HasBankDetails => !string.IsNullOrWhiteSpace(Plan.Recipient) &&
        !string.IsNullOrWhiteSpace(Plan.Iban) && !string.IsNullOrWhiteSpace(Plan.Reference);
    public bool SplitTransfer => Plan.Choice == CheckoutPayment.Split;

    public bool ShowTransfer => !Delivered && !Plan.WaitingForReadiness && Plan.BankDue > 0 && Plan.Remaining > 0;
    public bool ShowCollection => !Delivered && LaterAmount > 0 && (DeferredDays == 0 || Plan.IsBank);

    public string TransferKey => Plan.Choice == CheckoutPayment.Transfer
        ? Plan.Paid > 0 ? "PayBalance" : "PayFull"
        : Plan.UpfrontDue > 0 ? "PayDeposit" : "PayBalance";

    public string CollectionKey => Plan.IsBank ? "PayBalance" : Plan.Method switch
    {
        DeliveryMethod.Pickup when Plan.IsPickupPos => "StorePos",
        DeliveryMethod.Pickup => "CashDesk",
        DeliveryMethod.OwnTransport => "CashTeam",
        _ => "PayCourier"
    };

    // Distinguish the total outstanding from the amount to transfer at this stage.
    public decimal LaterAmount => Math.Max(0, Plan.Remaining - Plan.BankDue);

    // Keep the carrier's own charge distinct from the cash it collects for the shop.
    public decimal? SeparateCourierFee { get; }
    public bool CourierFeeIncluded { get; }
    public bool VerifyCourierBalance => SeparateCourierFee > LaterAmount;

    // Older orders may lack a payment plan. Only show information that was recorded.
    public static bool ShowLegacyTerms(Order order, bool hasDelivery) =>
        order.Status != OrderStatus.Cancelled &&
        (order.DeferredPaymentDays > 0 || order.PaymentDueOn.HasValue ||
         (order.DepositRequired && (order.DepositPercent.HasValue || order.DepositExempt == true)) ||
         (order.Status != OrderStatus.Delivered && (hasDelivery || order.DepositRequired || order.Status == OrderStatus.Pending)));

    internal CustomerPaymentSummary(Order order, OrderPaymentPlan plan)
    {
        Plan = plan;
        Pending = order.Status == OrderStatus.Pending;
        Delivered = order.Status == OrderStatus.Delivered;
        DeferredDays = order.DeferredPaymentDays.GetValueOrDefault();
        DueOn = order.PaymentDueOn;
        DepositPercent = order.DepositRequired ? order.DepositPercent : null;
        if (ShowCollection && !plan.IsBank && DeliveryQuoteService.Provider(plan.Method).HasValue && order.DeliveryAmount > 0m)
        {
            if (plan.RecipientPaysShipping) SeparateCourierFee = order.DeliveryAmount;
            else CourierFeeIncluded = true;
        }
    }

    public static async Task<CustomerPaymentSummary?> LoadAsync(ShopDbContext db, Order order, CancellationToken ct)
    {
        if (order.N <= 0 || order.Status == OrderStatus.Cancelled) return null;
        var plan = await OrderPaymentPlan.LoadAsync(db, order, ct);
        return plan == null ? null : new(order, plan);
    }
}
