using System.ComponentModel.DataAnnotations;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
namespace Algara.Web.ViewModels.Admin;
public sealed class PaymentForm
{
 public string Version { get; set; } = "";
 public Guid SubmissionId { get; set; } = Guid.NewGuid();
 public PaymentEntryKind Kind { get; set; }
 public bool ConfirmDebt { get; set; }
 [BindNever,ValidateNever] public long? UndoPaymentN { get; set; }
 [BindNever,ValidateNever] public string? UndoError { get; set; }
 [BindNever,ValidateNever] public string? UndoReason { get; set; }
 [Required] public string Amount { get; set; } = "";
 public int? MethodN { get; set; }
 [Required,StringLength(200)] public string Location { get; set; } = "";
 public DateOnly PaidOn { get; set; }
 [StringLength(1000)] public string? Note { get; set; }
 public long? ReversesN { get; set; }
 public int? SettlementDocumentN { get; set; }
 [BindNever,ValidateNever] public IReadOnlyList<PaymentSettlement> Settlements { get; set; } = [];

 [BindNever,ValidateNever] public decimal ReceiptLimit => Settlements.FirstOrDefault(s => !s.Credit)?.Available ?? (Order?.AmountDue ?? 0m) - Paid;

 public bool SelectSettlement(int? documentN)
 {
  var available = Settlements.Where(d => d.Available > 0 && !d.NeedsReview).ToArray();
  if (documentN.HasValue)
  {
   var selected = available.SingleOrDefault(d => d.DocumentN == documentN);
   if (selected == null) return false;
   Kind = selected.Credit ? PaymentEntryKind.Refund : PaymentEntryKind.Receipt;
   SettlementDocumentN = selected.DocumentN;
   return true;
  }
  if (available.Any(d => d.Credit)) Kind = PaymentEntryKind.Refund;
  var candidates = available.Where(d => d.Credit == (Kind == PaymentEntryKind.Refund)).ToArray();
  SettlementDocumentN = candidates.Length == 1 ? candidates[0].DocumentN : null;
  return true;
 }
 public IFormFile? Document { get; set; }
 [BindNever,ValidateNever] public Dictionary<long,string> Documents { get; set; } = [];
 [BindNever,ValidateNever] public long? AttachmentPaymentN { get; set; }
 [BindNever,ValidateNever] public Order Order { get; set; } = null!;
 [BindNever,ValidateNever] public List<PaymentMethod> Methods { get; set; } = [];
 [BindNever,ValidateNever] public decimal Paid { get; set; }
 [BindNever,ValidateNever] public decimal RequiredDeposit { get; set; }
 internal ReceiptConfirmation? Confirmation { get; set; }
 [BindNever,ValidateNever] public bool Tracked { get; set; }
 [BindNever,ValidateNever] public decimal? AdvanceRefundLimit { get; private set; }

 // A stale invoice link must not fall back to another payment or to a new receipt.
 public void PrepareAdvanceRefund(long paymentN, decimal available)
 {
  AdvanceRefundLimit = 0m;
  if (paymentN <= 0 || available <= 0 || Paid <= 0 || Methods.Count == 0) return;
  var original = Order.Payments.SingleOrDefault(p => p.N == paymentN && p.OrderN == Order.N &&
      p.Kind == PaymentEntryKind.Receipt && p.Amount > 0);
  if (original == null) return;
  var limit = Services.Payments.PaymentRules.ReversalLimit(Order, Paid, PaymentEntryKind.Refund, original);
  if (limit == 0) return;
  AdvanceRefundLimit = Math.Min(available, limit);
  Kind = PaymentEntryKind.Refund;
  ReversesN = paymentN;
  Amount = "";
 }
}
public sealed class PaymentReportRow
{
 public string? ProductName { get; set; }
 public int? PartnerN { get; set; }
 public int Lines { get; set; }
 public string? LastMethod { get; set; }
 public DateOnly? LastPaidOn { get; set; }
 public int N { get; set; }
 public bool Tracked { get; set; }
 public string? ContactName { get; set; }
 public string? ContactPhone { get; set; }
 public OrderStatus Status { get; set; }
 public decimal Total { get; set; }
 public decimal Credited { get; set; }
 public decimal Debited { get; set; }
 public decimal Paid { get; set; }
 public DateOnly? Due { get; set; }
 public DateOnly? Delivered { get; set; }
 public string PaymentState(DateOnly today) => Tracked
     ? Services.Payments.PaymentRules.State(Status, Total, Paid, Due, today) : "Legacy";
}
public sealed class PaymentReport
{
 public static string InitialState(string? state, bool submitted) => state ?? (submitted ? "All" : "Outstanding");
 public DateOnly Today { get; set; }
 public int PageSize { get; set; } = ReportPager.DefaultSize;
 public string? Search { get; set; }
 public string? State { get; set; }
 public int? PartnerN { get; set; }
 public int? MethodN { get; set; }
 public DateOnly? From { get; set; }
 public DateOnly? To { get; set; }
 public int Page { get; set; }
 public int Pages { get; set; }
 public int Count { get; set; }
 public decimal Total { get; set; }
 public decimal Paid { get; set; }
 public decimal Outstanding { get; set; }
 public decimal RefundDue { get; set; }
 public List<PaymentMethod> Methods { get; set; } = [];
 public List<PaymentReportRow> Rows { get; set; } = [];
}
public sealed class PaymentSettingsForm
{
 public string Version { get; set; } = "";
 [Required] public string DepositPercent { get; set; } = "50";
 [BindNever,ValidateNever] public List<PaymentMethod> Methods { get; set; } = [];
 [BindNever,ValidateNever] public PaymentMethod NewMethod { get; set; } = new();
}
public sealed class PartnerPaymentForm
{
 public int N { get; set; }
 public string Version { get; set; } = "";
 [Range(0,3650)] public int DeferredPaymentDays { get; set; }
 public bool DepositExempt { get; set; }
 [BindNever,ValidateNever] public string Name { get; set; } = "";
}
