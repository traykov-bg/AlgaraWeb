using Algara.Data.Models;
using Algara.Data.Data;
using Microsoft.EntityFrameworkCore;
namespace Algara.Web.Services.Payments;
public static class PaymentRules
{
 public static DateOnly Today(TimeProvider clock) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Europe/Sofia")).DateTime);
 public static bool RequiresDeposit(Order order)
 {
  if(order.OrderItems.Any(i => !i.IsService && (i.IndividualManufacture || i.RequiresManufacturing))) return true;
  if(string.IsNullOrEmpty(order.DeliverySnapshot)) return false;
  return OrderSnapshotJson.Read(order.DeliverySnapshot).Method() is null or Shipping.DeliveryMethod.OwnTransport;
 }
 public static decimal Deposit(Order o, bool exempt) => o.DepositRequired && !exempt ? Math.Ceiling(o.TotalAmount * (o.DepositPercent ?? 50m))/100m : 0m;
 public static bool Money(decimal value) => value>0 && value<=999999999m && decimal.Round(value,2)==value;

 // A combined receipt is recorded once. Its distributed shares can only be refunded
 // on the orders which received the corresponding positive allocation.
 public static Dictionary<long, decimal> AppliedAmounts(IEnumerable<OrderPayment> payments) =>
     payments.Where(p => p.ReversesN.HasValue || p.AllocatedFromN.HasValue && p.Amount < 0)
         .GroupBy(p => p.ReversesN ?? p.AllocatedFromN!.Value)
         .ToDictionary(g => g.Key, g => g.Sum(p => Math.Abs(p.Amount)));

 public static bool CanReverse(PaymentEntryKind action, OrderPayment original) => action switch
 {
  PaymentEntryKind.Correction => original.Kind is PaymentEntryKind.Receipt or PaymentEntryKind.Refund,
  PaymentEntryKind.Refund => original.Amount > 0 && (original.Kind is PaymentEntryKind.Receipt or PaymentEntryKind.Allocation),
  _ => false
 };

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
