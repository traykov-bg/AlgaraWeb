using System.Data;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.Services.Checkout;
using Algara.Web.ViewModels.Admin;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.ChangeTracking;
namespace Algara.Web.Services.Payments;
public sealed partial class PaymentService(ShopDbContext db, TimeProvider clock,
    OrderLifecycleService lifecycle, ILogger<PaymentService> logger)
{
 public static bool Parse(string? text,out decimal value) => decimal.TryParse(text?.Trim().Replace(',', '.'),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out value);
 public async Task<string?> WriteAsync(ClaimsPrincipal actor,string permission,Func<Task<string?>> write,CancellationToken ct)
 {
  try {
   await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
   await db.Database.ExecuteSqlRawAsync("""
    DECLARE @r int;
    EXEC @r=sys.sp_getapplock @Resource=N'Algara.AccessManagement',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
    IF @r<0 THROW 51004,'Payments busy.',1;
    """,ct);
   await using var identity=new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>().UseSqlServer(db.Database.GetDbConnection()).Options);
   await identity.Database.UseTransactionAsync(tx.GetDbTransaction(),ct);
   if(!await new StaffAccessService(identity).HasPermissionAsync(actor,permission,ct)) return "Нямате актуално право за това действие. / Permission denied.";
   db.ChangeTracker.Clear();
   var error=await write(); if(error!=null)return error;
   await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);return null;
  } catch(DbUpdateException) { db.ChangeTracker.Clear(); return "Записът е променен или вече съществува. Презаредете. / Reload and try again."; }
  catch(SqlException ex) when(ex.Number is 1205 or 1222 or 51004) { db.ChangeTracker.Clear();return "Обработва се друга промяна. Опитайте отново. / Please retry."; }
 }
 // A new payment invalidates old order forms without changing who last edited the order.
 // SQL Server advances rowversion even for a write of the existing status.
 public static void AdvanceOrderVersion(EntityEntry<Order> order) =>
  order.Property(o => o.Status).IsModified = true;

 // Neither a reduction nor a refund reversal can be posted to a frozen deposit
 // period. After handover the payment no longer adjusts the deposit.
 internal static IQueryable<SalesReportSource> ClosedDepositSources(IQueryable<SalesReportSource> sources,
     IQueryable<SalesReport> reports, IQueryable<Document> documents, OrderPayment change, OrderPayment original)
 {
  var month = new DateOnly(change.PaidOn.Year, change.PaidOn.Month, 1);
  var receiptN = original.Kind == PaymentEntryKind.Refund ? original.ReversesN : original.N;
  return sources.Where(s => s.OrderN == change.OrderN && s.PaymentN == receiptN &&
      s.Kind == "Deposit" && !s.Report.IsSingle &&
      reports.Any(r => !r.IsSingle && r.Period == month && r.CompanyN == s.Report.CompanyN) &&
      !documents.Any(d => !d.IsCancelled && d.OrderN == s.OrderN &&
          d.DocumentTypeN == DocumentType.Receipt && d.Direction == DocumentDirection.Outgoing &&
          (change.RecordedAtUtc > (d.OriginalCreatedAtUtc ?? d.CreatedAtUtc) ||
           change.SubmissionId == (d.OriginalSubmissionId ?? d.SubmissionId) ||
           change.PaidOn > (d.OriginalCreatedAtUtc.HasValue ? d.PostedOn : d.DocumentDate))));
 }

 public async Task<string?> RecordAsync(int n,PaymentForm f,ClaimsPrincipal actor,CancellationToken ct,PreparedPrivateDocument? document=null)
 {
  f.Confirmation = null;
  Order? pending = null;
  ReceiptConfirmationAttempt? attempt = null;
  var writeError = await WriteAsync(actor,f.Kind==PaymentEntryKind.Receipt?PermissionCatalog.Payments.Record:PermissionCatalog.Payments.Correct,async()=> {
  if(!await CanViewPaymentsAsync(actor,ct)) return "Нямате право за преглед. / Permission denied.";
  var actorId=actor.FindFirstValue(ClaimTypes.NameIdentifier)!;
  var previous=await db.OrderPayments.SingleOrDefaultAsync(p=>p.SubmissionId==f.SubmissionId,ct);
  if(previous!=null) return previous.OrderN==n && previous.ActorId==actorId && previous.Kind==f.Kind &&
      (!f.SettlementDocumentN.HasValue || previous.SettlementDocumentN==f.SettlementDocumentN)
      ? null : "Невалиден идентификатор. / Invalid submission.";
  var o=await db.Orders.Include(o=>o.Payments).SingleOrDefaultAsync(o=>o.N==n,ct);
  if(o==null || Convert.ToBase64String(o.RowVersion)!=f.Version) return "Поръчката е променена. Презаредете. / Order changed; reload.";
  if(f.SubmissionId==Guid.Empty || !Parse(f.Amount,out var amount) || !PaymentRules.Money(amount)) return "Невалидна сума. / Invalid amount.";
  if(f.PaidOn<new DateOnly(2000,1,1) || f.PaidOn>PaymentRules.Today(clock) || string.IsNullOrWhiteSpace(f.Location) || f.Location.Length>200 || f.Note?.Length>1000) return "Проверете датата и мястото. / Check date and location.";
  var paid=o.Payments.Sum(p=>p.Amount);
  var papers = await PaymentSettlementRules.ForOrderAsync(db, o, ct);
  var sale = papers.SingleOrDefault(d => !d.Credit);
  string methodName; int? methodN;
  OrderPayment? original = null;
  if(f.Kind==PaymentEntryKind.Receipt) {
   if(o.Status==OrderStatus.Cancelled || amount>(sale?.Available ?? o.AmountDue-paid)) return "Сумата надвишава остатъка или поръчката е отказана. / Amount exceeds balance or order is cancelled.";
   var method=await db.PaymentMethods.SingleOrDefaultAsync(m=>m.N==f.MethodN && m.IsActive,ct);
   if(method==null)return "Изберете активен начин на плащане. / Select an active payment method.";
   if(await CashReceiptRules.OrderErrorAsync(db,method.N,amount,[o.N],ct) is { } limit) return limit;
   methodName=method.Name;methodN=method.N;
  } else {
   if(f.Kind is not (PaymentEntryKind.Correction or PaymentEntryKind.Refund) || string.IsNullOrWhiteSpace(f.Note)) return "Посочете вид и причина за обратния запис. / A reversal needs a reason.";
   original=o.Payments.SingleOrDefault(p=>p.N==f.ReversesN && PaymentRules.CanReverse(f.Kind,p));
   if(original==null) return "Изберете допустим оригинален запис. / Select an eligible original entry.";
   if (PaymentRules.ReversalError(o, paid, f.Kind, original, amount, f.ConfirmDebt) is { } error) return error;
   amount=f.Kind==PaymentEntryKind.Correction && original.Amount<0?amount:-amount;
   methodName=original.MethodName;methodN=original.MethodN;
   if(f.Kind==PaymentEntryKind.Refund) {
    var refundMethod=await db.PaymentMethods.SingleOrDefaultAsync(m=>m.N==f.MethodN && m.IsActive,ct);
    if(refundMethod==null)return "Изберете начин на възстановяване. / Select refund method.";
    methodName=refundMethod.Name;methodN=refundMethod.N;
   }

  }
  if (PaymentSettlementRules.Validate(papers, f.Kind, f.SettlementDocumentN, Math.Abs(amount)) is { } targetError)
   return targetError;
  var now=clock.GetUtcNow().UtcDateTime;
  var payment=new OrderPayment{OrderN=n,SubmissionId=f.SubmissionId,Kind=f.Kind,Amount=amount,MethodN=methodN,MethodName=methodName,Location=f.Location.Trim(),PaidOn=f.PaidOn,RecordedAtUtc=now,ActorId=actorId,ActorName=actor.Identity?.Name??actorId,Note=f.Note?.Trim(),ReversesN=f.Kind==PaymentEntryKind.Receipt?null:f.ReversesN};
  payment.SettlementDocumentN = f.Kind switch
  {
   PaymentEntryKind.Correction => original!.SettlementDocumentN,
   PaymentEntryKind.Receipt => sale?.DocumentN,
   _ => f.SettlementDocumentN
  };
  if (original != null &&
      await ClosedDepositSources(db.SalesReportSources, db.SalesReports, db.Documents, payment, original).AnyAsync(ct))
   return "За избраната дата месечният отчет е приключен. Проверете датата и отчетеното капаро със счетоводството. / The monthly sales report is closed. Check the date and reported deposit with accounting.";
  db.OrderPayments.Add(payment);
  if(document!=null) db.OrderPaymentDocuments.Add(CreateDocument(payment,document,actorId,now));
  AdvanceOrderVersion(db.Entry(o));
  db.Set<OrderEvent>().Add(new OrderEvent{OrderN=n,Action="PaymentRecorded",ActorId=actorId,OccurredAtUtc=now,Status=o.Status,Details=JsonSerializer.Serialize(new { f.Kind,f.SubmissionId,HasDocument=document!=null })});
  if (ReceiptConfirmation.IsCandidate(o, payment))
  {
   pending = o;
   attempt = new ReceiptConfirmationAttempt(payment, paid);
  }
  return null;
  },ct);

  if (writeError != null || pending == null || attempt == null) return writeError;
  // The money and attachment are already committed. Only this submission may
  // try the normal transition, guarded by its exact post-payment row version.
  // A disconnect or a failed stock check must never invite a second receipt.
  try
  {
   f.Confirmation = await lifecycle.ConfirmReceiptAsync(n, Convert.ToBase64String(pending.RowVersion),
       actor, attempt, CancellationToken.None);
  }
  catch (Exception ex)
  {
   logger.LogWarning(ex, "Review order {OrderN} after recorded receipt {PaymentN}", n, attempt.PaymentN);
   f.Confirmation = new(ReceiptConfirmationState.Review);
  }
  finally { db.ChangeTracker.Clear(); }
  return null;
 }
}
