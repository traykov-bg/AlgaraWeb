using Algara.Data.Models;
using Algara.Data.Data;
using Microsoft.EntityFrameworkCore;
namespace Algara.Web.Services.Payments;
public static partial class PaymentRules
{
 public static DateOnly Today(TimeProvider clock) => OrderTime.Day(clock.GetUtcNow().UtcDateTime);
 public static bool RequiresManufacture(IEnumerable<OrderItem> items) =>
  items.Any(i => !i.IsService && (i.IndividualManufacture || i.RequiresManufacturing));

 public static bool RequiresDeposit(Order order)
 {
  if(RequiresManufacture(order.OrderItems)) return true;
  // Retain the conservative check for unreadable historical delivery terms.
  return !string.IsNullOrEmpty(order.DeliverySnapshot) && OrderSnapshotJson.Read(order.DeliverySnapshot).Method() is null;
 }
 public static decimal Deposit(Order o, bool exempt) => o.DepositRequired && !exempt ? Shipping.CourierPayment.Minimum(o.TotalAmount, o.DepositPercent ?? 50m) : 0m;
 public static bool Money(decimal value) => value>0 && value<=999999999m && decimal.Round(value,2)==value;

 // A combined receipt is recorded once. Its distributed shares can only be refunded
 // on the orders which received the corresponding positive allocation.
 public static Dictionary<long, decimal> AppliedAmounts(IEnumerable<OrderPayment> payments)
 {
  var entries = payments.ToArray();
  var undone = CorrectionUndos(entries);
  var bySource = entries.Where(p => !undone.ContainsKey(p.N) &&
          !(p.Kind == PaymentEntryKind.Correction && p.ReversesN is long id && undone.ContainsKey(id)))
      .Where(p => p.ReversesN.HasValue || p.AllocatedFromN.HasValue && p.Amount < 0)
      .ToLookup(p => p.ReversesN ?? p.AllocatedFromN!.Value);
  return bySource.ToDictionary(g => g.Key, g => g.Sum(Applied));

  decimal Applied(OrderPayment entry)
  {
   if (entry.Kind != PaymentEntryKind.Refund || entry.Amount >= 0) return Math.Abs(entry.Amount);

   // A refund correction consumes the refund's own limit but restores that portion
   // of the receipt or positive allocation. Never release a sibling refund's share.
   var restored = bySource[entry.N].Where(c => c.OrderN == entry.OrderN &&
       c.Kind == PaymentEntryKind.Correction && c.Amount > 0).Sum(c => c.Amount);
   return Math.Max(0m, -entry.Amount - restored);
  }
 }

 public static bool CanReverse(PaymentEntryKind action, OrderPayment original) => action switch
 {
  PaymentEntryKind.Correction => original.Kind is PaymentEntryKind.Receipt or PaymentEntryKind.Refund,
  PaymentEntryKind.Refund => original.Amount > 0 && (original.Kind is PaymentEntryKind.Receipt or PaymentEntryKind.Allocation),
  _ => false
 };

 // After handover a refund settles an overpayment. A correction still repairs
 // the original ledger entry, independently of the current sale value.
 public static decimal ReversalLimit(Order order, decimal paid, PaymentEntryKind action, OrderPayment original,
     IReadOnlyDictionary<long, decimal>? applied = null)
 {
  if (original.OrderN != order.N || !CanReverse(action, original)) return 0m;
  var used = (applied ?? AppliedAmounts(order.Payments)).GetValueOrDefault(original.N);
  var remaining = Math.Abs(original.Amount) - used;
  var cap = paid;
  if (action == PaymentEntryKind.Refund && order.Status is OrderStatus.Shipped or OrderStatus.Delivered)
   cap = Math.Min(paid, paid - order.AmountDue);
  else if (original.Amount < 0)
   cap = order.Status == OrderStatus.Cancelled ? remaining : order.AmountDue - paid;
  return Math.Max(0m, Math.Min(remaining, cap));
 }

 public static decimal NewDebt(Order order, decimal paid, OrderPayment original, decimal amount) =>
     order.Status != OrderStatus.Cancelled && original.Amount > 0 && paid >= order.AmountDue
         ? Math.Max(0m, amount - (paid - order.AmountDue)) : 0m;

 public static string? ReversalError(Order order, decimal paid, PaymentEntryKind action, OrderPayment original,
     decimal amount, bool confirmDebt = false)
 {
  var limit = ReversalLimit(order, paid, action, original);
  if (amount <= limit)
  {
   var debt = NewDebt(order, paid, original, amount);
   if (action == PaymentEntryKind.Correction && debt > 0 && !confirmDebt)
    return $"Потвърдете новото задължение от {debt:N2} €, за да запишете корекцията. / Confirm the new balance due of {debt:N2} € to record this correction.";
   return null;
  }
  if (action != PaymentEntryKind.Refund)
   return "Сумата надвишава наличното за корекция. / Amount exceeds correction limit.";
  if (order.Status is OrderStatus.Shipped or OrderStatus.Delivered && paid <= order.AmountDue)
   return "Няма надплатена сума за връщане по поръчката. / There is no overpayment to refund.";
  return $"Сумата надвишава лимита за връщане по това плащане ({limit:N2} €). / Refund exceeds the limit for this payment ({limit:N2} €).";
 }

 public static async Task InitializeAsync(ShopDbContext db, Order order, CancellationToken ct)
 {
  order.DepositPercent=await db.PaymentPolicies.Where(p=>p.N==1).Select(p=>p.DepositPercent).SingleAsync(ct);
  order.DepositRequired=RequiresDeposit(order);
 }
 public static async Task<Partner?> PartnerAsync(ShopDbContext db, Order o, CancellationToken ct)
 {
  var partnerN=o.PartnerN;
  if(!partnerN.HasValue && o.UserN.HasValue) partnerN=await db.UnambiguousPartnerAsync(o.UserN.Value,ct);
  return partnerN.HasValue ? await db.CustomerPartners().SingleOrDefaultAsync(p=>p.N==partnerN && p.IsActive,ct) : null;
 }
 public static string State(Order o, decimal paid, DateOnly today) =>
     State(o.Status, o.AmountDue, paid, o.PaymentDueOn, today);
 public static string State(OrderStatus status, decimal total, decimal paid, DateOnly? due, DateOnly today) =>
     status == OrderStatus.Cancelled ? paid > 0 ? "RefundDue" : "Cancelled"
     : paid > total ? "Overpaid"
     : paid == total ? "Paid"
     : due < today ? "Overdue"
     : paid > 0 ? "Partial" : "Unpaid";
}
