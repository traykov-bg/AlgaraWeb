using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.Authorization;
using Algara.Web.Services;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Payments;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
namespace Algara.Web.Controllers;
[Microsoft.AspNetCore.Authorization.Authorize(Policy="Staff")]
[ResponseCache(Duration=0,Location=ResponseCacheLocation.None,NoStore=true)]
[Route("admin/payments")]
[RequirePermission("Payments.View","Orders.View")]
public sealed partial class AdminPaymentsController(ShopDbContext db,PaymentService service,TimeProvider clock) : Controller
{
 [HttpGet("")]
 public async Task<IActionResult> Index(string? search,string? state,int? partnerN,int? methodN,DateOnly? from,DateOnly? to,
     int page=1, int pageSize = ReportPager.DefaultSize)
 {
  var ct=HttpContext.RequestAborted; var today=PaymentRules.Today(clock);
  state = PaymentReport.InitialState(state, Request.Query.ContainsKey("state"));
  pageSize = ReportPager.Normalize(pageSize);
  var q=db.Orders.AsNoTracking().AsQueryable();
  if(!string.IsNullOrWhiteSpace(search)) {search=search.Trim();int.TryParse(search,out var n); q=q.Where(o=>o.N==n || (o.ContactName!=null && o.ContactName.Contains(search)) || (o.ContactPhone!=null && o.ContactPhone.Contains(search)));}
  if(partnerN.HasValue) q=q.Where(o=>o.PartnerN==partnerN);
  if(methodN.HasValue) q=q.Where(o=>o.Payments.Any(p=>p.MethodN==methodN));
  if(from.HasValue) q=q.Where(o=>o.PaymentDueOn>=from);
  if(to.HasValue) q=q.Where(o=>o.PaymentDueOn<=to);
  var rows=q.Select(o=>new PaymentReportRow
  {
   N = o.N, Tracked = o.DepositPercent != null || o.CreditedAmount > 0 || o.DebitedAmount > 0 || o.Payments.Any(), ContactName = o.ContactName,
   ContactPhone = o.ContactPhone, PartnerN = o.PartnerN, Status = o.Status, Total = o.TotalAmount + o.DebitedAmount - o.CreditedAmount,
   Credited = o.CreditedAmount, Debited = o.DebitedAmount,
   Paid = o.Payments.Sum(p => (decimal?)p.Amount) ?? 0m, Due = o.PaymentDueOn, Delivered = o.DeliveredOn,
   ProductName = o.OrderItems.OrderBy(i => i.IsService).ThenBy(i => i.N).Select(i => i.ProductName).FirstOrDefault(),
   Lines = o.OrderItems.Count(),
   LastMethod = o.Payments.OrderByDescending(p => p.PaidOn).ThenByDescending(p => p.N).Select(p => p.MethodName).FirstOrDefault(),
   LastPaidOn = o.Payments.Max(p => (DateOnly?)p.PaidOn)
  });
  rows=state switch {
   "Legacy"=>rows.Where(o=>!o.Tracked),
   "Unpaid"=>rows.Where(o=>o.Tracked && o.Status!=OrderStatus.Cancelled && o.Paid==0 && o.Total>0),
   "Partial"=>rows.Where(o=>o.Tracked && o.Status!=OrderStatus.Cancelled && o.Paid>0 && o.Paid<o.Total),
   "Paid"=>rows.Where(o=>o.Tracked && o.Status!=OrderStatus.Cancelled && o.Paid==o.Total),
   "Outstanding"=>rows.Where(o=>o.Tracked && o.Status!=OrderStatus.Cancelled && o.Paid<o.Total),
   "Overdue"=>rows.Where(o=>o.Tracked && o.Status!=OrderStatus.Cancelled && o.Paid<o.Total && o.Due<today),
   "RefundDue"=>rows.Where(o=>o.Status==OrderStatus.Cancelled && o.Paid>0),
   "Overpaid"=>rows.Where(o=>o.Tracked && o.Status!=OrderStatus.Cancelled && o.Paid>o.Total),
   _=>rows };
  var count=await rows.CountAsync(ct);var pages=ReportPager.PageCount(count, pageSize);page=Math.Clamp(page,1,pages);
  return View(new PaymentReport{Search=search,State=state,PartnerN=partnerN,MethodN=methodN,From=from,To=to,Page=page,Pages=pages,Count=count,
   PageSize = pageSize, Today = today,
   Total=await rows.SumAsync(o=>(decimal?)o.Total,ct)??0m,Paid=await rows.SumAsync(o=>(decimal?)o.Paid,ct)??0m,
   Outstanding=await rows.Where(o=>o.Tracked && o.Status!=OrderStatus.Cancelled && o.Total>o.Paid).SumAsync(o=>(decimal?)(o.Total-o.Paid),ct)??0m,
   RefundDue=await rows.Where(o=>o.Paid>(o.Status==OrderStatus.Cancelled?0m:o.Total))
       .SumAsync(o=>(decimal?)(o.Paid-(o.Status==OrderStatus.Cancelled?0m:o.Total)),ct)??0m,
   Rows=await rows.OrderByDescending(o=>o.N).Skip((page-1)*pageSize).Take(pageSize).ToListAsync(ct),Methods=await db.PaymentMethods.AsNoTracking().OrderBy(m=>m.Name).ToListAsync(ct)});
 }
 [HttpGet("entry")]
 public async Task<IActionResult> Entry(int orderN)
 {
  if (orderN > 0 && await db.Orders.AnyAsync(o => o.N == orderN, HttpContext.RequestAborted))
    return RedirectToAction(nameof(Order), "AdminPayments", new { n = orderN }, "payment-entry");
  TempData["Error"] = "Няма поръчка с този номер. / No order with that number.";
  return RedirectToAction(nameof(Index), new { state = "All", search = orderN.ToString() });
 }
 private async Task<bool> Fill(int n,PaymentForm f)
 {
  var o=await db.Orders.AsNoTracking().Include(o=>o.OrderItems).Include(o=>o.Payments).SingleOrDefaultAsync(o=>o.N==n);
  if(o==null)return false; f.Order=o;f.Methods=await db.PaymentMethods.AsNoTracking().Where(m=>m.IsActive).OrderBy(m=>m.Name).ToListAsync();f.Paid=o.Payments.Sum(p=>p.Amount);
  f.Settlements = await PaymentSettlementRules.ForOrderAsync(db, o, HttpContext.RequestAborted);
  f.Documents=await db.OrderPaymentDocuments.AsNoTracking().Where(d=>d.OrderPayment.OrderN==n)
   .Select(d=>new {d.OrderPaymentN,d.FileName}).ToDictionaryAsync(d=>d.OrderPaymentN,d=>d.FileName,HttpContext.RequestAborted);
  f.Tracked = o.DepositPercent.HasValue || o.CreditedAmount > 0 || o.DebitedAmount > 0 || o.Payments.Count > 0;
  f.Confirmation = null;
  if (o.Status == OrderStatus.Pending && f.ReceiptLimit > 0m)
  {
   // Use actual saved terms before filling display defaults on historical orders.
   var ct = HttpContext.RequestAborted;
   var access = HttpContext.RequestServices.GetRequiredService<StaffAccessService>();
   if (!(await OrderAutomation.SettingsAsync(db, ct)).AutoConfirm)
    f.Confirmation = new(ReceiptConfirmationState.Manual);
   else if (!await access.HasPermissionAsync(User, PermissionCatalog.Orders.ChangeStatus, ct))
    f.Confirmation = new(ReceiptConfirmationState.NoPermission);
   else
    f.Confirmation = await ReceiptConfirmation.CheckAsync(db, o, f.Paid, f.Paid, clock.GetUtcNow().UtcDateTime, ct);
  }
  var partner=o.DepositExempt.HasValue?null:await PaymentRules.PartnerAsync(db,o,HttpContext.RequestAborted);
  if(o.DepositPercent==null) {o.DepositPercent=await db.PaymentPolicies.Select(p=>p.DepositPercent).SingleAsync();o.DepositRequired=PaymentRules.RequiresDeposit(o);}
  f.RequiredDeposit=PaymentRules.Deposit(o,o.DepositExempt??partner?.DepositExempt??false);return true;
 }
 internal static void SuggestReceipt(PaymentForm f, OrderPaymentPlan plan)
 {
  if (f.Kind != PaymentEntryKind.Receipt || f.MethodN.HasValue || f.ReceiptLimit <= 0m || plan.Remaining <= 0m) return;
  var courier = Algara.Web.Services.Shipping.DeliveryQuoteService.Provider(plan.Method).HasValue;
  int method = plan.IsBank || plan.BankDue > 0m ? 2 : plan.IsPickupPos ? 3 : courier ? 4 : 1;
  if (!f.Methods.Any(m => m.N == method && m.IsActive)) return;
  f.MethodN = method;
  f.Location = method == 2 ? "Банкова сметка" : method == 3 ? "ПОС терминал в магазина" : courier ? "Куриер" :
     plan.Method == Algara.Web.Services.Shipping.DeliveryMethod.Pickup ? "Каса в магазина" : "При доставка";
  if (!plan.WaitingForReadiness)
   f.Amount = Math.Min(f.ReceiptLimit, plan.BankDue > 0m ? plan.BankDue : plan.Remaining)
       .ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
 }
 [HttpGet("orders/{n:int}")]
 public async Task<IActionResult> Order([FromRoute] int n, [FromQuery] long? refundPaymentN = null,
     [FromQuery] int? settlementDocumentN = null)
 {
  var f = new PaymentForm { PaidOn = PaymentRules.Today(clock) };
  if (!await Fill(n, f)) return NotFound();
  f.Version = Convert.ToBase64String(f.Order.RowVersion);
  if (Request.Query.ContainsKey(nameof(settlementDocumentN)))
  {
   if (settlementDocumentN is not > 0 || Request.Query[nameof(settlementDocumentN)].Count != 1 ||
       Request.Query.ContainsKey(nameof(refundPaymentN))) return BadRequest();
   var permissions = HttpContext.RequestServices.GetRequiredService<StaffAccessService>();
   if (!await permissions.HasPermissionAsync(User, PermissionCatalog.Sales.View, HttpContext.RequestAborted)) return Forbid();
   if (!f.SelectSettlement(settlementDocumentN)) return NotFound();
  }
  else f.SelectSettlement(null);
  if (!Request.Query.ContainsKey(nameof(refundPaymentN)))
  {
   if (f.Kind == PaymentEntryKind.Receipt && f.ReceiptLimit > 0m &&
       await OrderPaymentPlan.LoadAsync(db, f.Order, HttpContext.RequestAborted) is { } plan)
    SuggestReceipt(f, plan);
   return View(f);
  }
  if (refundPaymentN is not long paymentN || paymentN <= 0 ||
      Request.Query[nameof(refundPaymentN)].Count != 1) return BadRequest();

  var ct = HttpContext.RequestAborted;
  var access = HttpContext.RequestServices.GetRequiredService<StaffAccessService>();
  if (!await access.HasPermissionAsync(User, PermissionCatalog.Payments.Correct, ct) ||
      !await access.HasPermissionAsync(User, PermissionCatalog.Sales.Correct, ct)) return Forbid();

  var invoiceN = await db.InvoiceAdvances.Where(a => a.OrderN == n && a.PaymentN == paymentN)
      .Select(a => (int?)a.InvoiceN).SingleOrDefaultAsync(ct);
  var sales = HttpContext.RequestServices.GetRequiredService<SalesQueries>();
  var source = invoiceN.HasValue ? await sales.CreditInvoiceSourceAsync(true, invoiceN.Value, ct) : null;
  f.PrepareAdvanceRefund(paymentN, source != null && source.OrderN == n && source.PaymentN == paymentN
      ? source.Available : 0m);
  return View(f);
 }
 [HttpPost("orders/{n:int}"),ValidateAntiForgeryToken]
 [RequestSizeLimit(DocumentRequestLimit), RequestFormLimits(MultipartBodyLengthLimit = DocumentRequestLimit)]
 public async Task<IActionResult> Order([FromRoute] int n,PaymentForm f)
 {
  // An already posted final instalment remains idempotent even when the current balance is zero.
  if(f.SubmissionId!=Guid.Empty && await db.OrderPayments.AsNoTracking().AnyAsync(p=>p.SubmissionId==f.SubmissionId && p.OrderN==n && p.ActorId==User.FindFirstValue(ClaimTypes.NameIdentifier))) {
   var replayError=await service.RecordAsync(n,f,User,HttpContext.RequestAborted);
   if(replayError==null)return RedirectToAction(nameof(Order),new{n});
   ModelState.AddModelError("",replayError);if(!await Fill(n,f))return NotFound();return View(f);
  }
  if(!PaymentService.Parse(f.Amount,out var amount) || !PaymentRules.Money(amount))ModelState.AddModelError(nameof(f.Amount),"Въведете положителна сума с до два знака. / Enter a positive amount with up to two decimals.");
  if(f.PaidOn<new DateOnly(2000,1,1) || f.PaidOn>PaymentRules.Today(clock))ModelState.AddModelError(nameof(f.PaidOn),"Посочете действителна дата, не в бъдещето. / Enter a valid payment date.");
  if(f.Kind==PaymentEntryKind.Receipt && f.MethodN==null)ModelState.AddModelError(nameof(f.MethodN),"Изберете начин на плащане. / Select a method.");
  if(f.Kind is PaymentEntryKind.Correction or PaymentEntryKind.Refund) {
   if(string.IsNullOrWhiteSpace(f.Note))ModelState.AddModelError(nameof(f.Note),"Посочете причина. / Enter a reason.");
  }
  if(!await Fill(n,f))return NotFound();
  if(f.Kind is not (PaymentEntryKind.Receipt or PaymentEntryKind.Correction or PaymentEntryKind.Refund)) ModelState.AddModelError(nameof(f.Kind),"Невалидно действие. / Invalid action.");
  if(f.Kind!=PaymentEntryKind.Correction && !f.Methods.Any(m=>m.N==f.MethodN)) ModelState.AddModelError(nameof(f.MethodN),"Изберете активен начин. / Select an active method.");
  if (PaymentSettlementRules.Validate(f.Settlements, f.Kind, f.SettlementDocumentN, amount) is { } settlementError)
   ModelState.AddModelError(nameof(f.SettlementDocumentN), settlementError);
  if(f.Kind==PaymentEntryKind.Receipt && amount>f.ReceiptLimit) ModelState.AddModelError(nameof(f.Amount),"Сумата надвишава остатъка. / Amount exceeds balance.");
  if(f.Kind is PaymentEntryKind.Correction or PaymentEntryKind.Refund) {
   var original=f.Order.Payments.SingleOrDefault(p=>p.N==f.ReversesN && PaymentRules.CanReverse(f.Kind,p));
   if(original==null) ModelState.AddModelError(nameof(f.ReversesN),"Изберете допустим оригинален запис. / Select an eligible original entry.");
   else if (PaymentRules.ReversalError(f.Order, f.Paid, f.Kind, original, amount, f.ConfirmDebt) is { } error)
    ModelState.AddModelError(nameof(f.Amount), error);
  }
  if(ModelState.IsValid) {
   PreparedPrivateDocument? document=null;
   if(f.Document!=null) {
    var access=HttpContext.RequestServices.GetRequiredService<StaffAccessService>();
    var permission=PaymentService.DocumentPermission(f.Kind);
    if(permission==null || !await access.HasPermissionAsync(User,permission,HttpContext.RequestAborted))return Forbid();
    document=await PrepareDocumentAsync(f.Document,nameof(f.Document));
    if(document==null)return View(f);
   }
   var error=await service.RecordAsync(n,f,User,HttpContext.RequestAborted,document);
   if(error==null)
   {
    if (f.Confirmation is { } result)
     TempData[$"ReceiptConfirmation:{n}"] = JsonSerializer.Serialize(result);
    else TempData["Success"]="Плащането е записано. / Payment recorded.";
    return RedirectToAction(nameof(Order),new{n});
   }
   ModelState.AddModelError("",error);
  }
  if(!await Fill(n,f))return NotFound();return View(f);
 }
}

[Microsoft.AspNetCore.Authorization.Authorize(Policy="Staff")]
[ResponseCache(Duration=0,Location=ResponseCacheLocation.None,NoStore=true)]
[Route("admin/payment-settings")]
[RequirePermission("Settings.Manage")]
public sealed class AdminPaymentSettingsController(ShopDbContext db,PaymentService service) : Controller
{
 [HttpGet("")]
 public async Task<IActionResult> Index() {
  var p=await db.PaymentPolicies.AsNoTracking().SingleAsync();return View(new PaymentSettingsForm{Version=Convert.ToBase64String(p.RowVersion),DepositPercent=p.DepositPercent.ToString(System.Globalization.CultureInfo.InvariantCulture),Methods=await db.PaymentMethods.AsNoTracking().OrderBy(m=>m.N).ToListAsync()});
 }
 [HttpPost(""),ValidateAntiForgeryToken]
 public async Task<IActionResult> Index(PaymentSettingsForm f) {
  if(!PaymentService.Parse(f.DepositPercent,out var percent) || percent<=0 || percent>100 || decimal.Round(percent,2)!=percent)ModelState.AddModelError(nameof(f.DepositPercent),"Процентът трябва да е над 0 и до 100. / Percentage must be above 0 and at most 100.");
  if(ModelState.IsValid) {
   var error=await service.WriteAsync(User,PermissionCatalog.Settings.Manage,async()=>{
    var p=await db.PaymentPolicies.SingleAsync();if(Convert.ToBase64String(p.RowVersion)!=f.Version)return "Настройката е променена. Презаредете. / Reload changed settings.";
    var before=p.DepositPercent;p.DepositPercent=percent;Audit("Policy",1,new{Before=before,After=percent});return null;
   },HttpContext.RequestAborted);
   if(error==null)return RedirectToAction(nameof(Index));ModelState.AddModelError("",error);
  }
  f.Methods=await db.PaymentMethods.AsNoTracking().OrderBy(m=>m.N).ToListAsync();return View(f);
 }
 [HttpPost("method"),ValidateAntiForgeryToken]
 public async Task<IActionResult> Method(int n,string? name,string? englishName,bool active,string? version) {
  var error=await service.WriteAsync(User,PermissionCatalog.Settings.Manage,async()=>{
   if(!ModelState.IsValid || string.IsNullOrWhiteSpace(name)||name.Length>100||englishName?.Length>100)return "Въведете име до 100 знака. / Enter a name up to 100 characters.";
   var m=n==0?new PaymentMethod():await db.PaymentMethods.SingleOrDefaultAsync(m=>m.N==n);
   if(m==null || n!=0 && Convert.ToBase64String(m.RowVersion)!=version)return "Начинът е променен. Презаредете. / Reload changed method.";
   var before=new{m.Name,m.EnglishName,m.IsActive};m.Name=name.Trim();m.EnglishName=englishName?.Trim();m.IsActive=active;if(n==0)db.Add(m);
   await db.SaveChangesAsync();Audit("Method",m.N,new{Before=before,After=new{m.Name,m.EnglishName,m.IsActive}});return null;
  },HttpContext.RequestAborted);
  if(error==null)return RedirectToAction(nameof(Index));
  ModelState.AddModelError("MethodName"+n,error);
  var policy=await db.PaymentPolicies.AsNoTracking().SingleAsync();
  var form=new PaymentSettingsForm{Version=Convert.ToBase64String(policy.RowVersion),DepositPercent=policy.DepositPercent.ToString(System.Globalization.CultureInfo.InvariantCulture),Methods=await db.PaymentMethods.AsNoTracking().OrderBy(m=>m.N).ToListAsync()};
  var draft=n==0?form.NewMethod:form.Methods.SingleOrDefault(m=>m.N==n);
  if(draft!=null){draft.Name=name??"";draft.EnglishName=englishName;draft.IsActive=active;draft.RowVersion=Convert.TryFromBase64String(version??"",new byte[8],out var length)&&length==8?Convert.FromBase64String(version!):[];}
  return View("Index",form);
 }
 private void Audit(string type,int n,object details) => db.PartnerCatalogChanges.Add(new PartnerCatalogChange{EntityType="Payment"+type,EntityN=n,ActorId=User.FindFirstValue(ClaimTypes.NameIdentifier)!,ActorName=User.Identity?.Name??"",CreatedAtUtc=DateTime.UtcNow,AfterJson=JsonSerializer.Serialize(details)});
}

[Microsoft.AspNetCore.Authorization.Authorize(Policy="Staff")]
[ResponseCache(Duration=0,Location=ResponseCacheLocation.None,NoStore=true)]
[Route("admin/partners/{n:int}/payment-terms")]
[RequirePermission("Partners.View","Users.EditProfile")]
public sealed class AdminPartnerPaymentTermsController(ShopDbContext db,PaymentService service) : Controller
{
 [HttpGet("")]
 public async Task<IActionResult> Index(int n) {var p=await db.CustomerPartners().AsNoTracking().SingleOrDefaultAsync(p=>p.N==n);return p==null?NotFound():View(new PartnerPaymentForm{N=n,Name=p.SiteName,Version=Convert.ToBase64String(p.RowVersion),DepositExempt=p.DepositExempt,DeferredPaymentDays=p.DeferredPaymentDays});}
 [HttpPost(""),ValidateAntiForgeryToken]
 public async Task<IActionResult> Index([FromRoute] int n,PartnerPaymentForm f,[FromForm] bool popup=false) {
  if(n!=f.N)return BadRequest();
  if(ModelState.IsValid) {
   var error=await service.WriteAsync(User,PermissionCatalog.Users.EditProfile,async()=>{
    await using var identity=new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>().UseSqlServer(db.Database.GetDbConnection()).Options);
    await identity.Database.UseTransactionAsync(db.Database.CurrentTransaction!.GetDbTransaction());
    if(!await new StaffAccessService(identity).HasPermissionAsync(User,PermissionCatalog.Partners.View))return "Нямате право за преглед на контрагента. / Permission denied.";
    var p=await db.CustomerPartners().SingleOrDefaultAsync(p=>p.N==n);
    if(p==null || Convert.ToBase64String(p.RowVersion)!=f.Version)return "Контрагентът е променен. Презаредете. / Reload changed partner.";
    var before=JsonSerializer.Serialize(new{p.DepositExempt,p.DeferredPaymentDays});p.DepositExempt=f.DepositExempt;p.DeferredPaymentDays=f.DeferredPaymentDays;
    db.PartnerCatalogChanges.Add(new PartnerCatalogChange{EntityType="Partner",EntityN=n,ActorId=User.FindFirstValue(ClaimTypes.NameIdentifier)!,ActorName=User.Identity?.Name??"",CreatedAtUtc=DateTime.UtcNow,BeforeJson=before,AfterJson=JsonSerializer.Serialize(new{p.DepositExempt,p.DeferredPaymentDays})});return null;
   },HttpContext.RequestAborted);
   if(error==null)
   {
    // Return the version written by this transaction. A second read could
    // accidentally give the parent edit form a concurrent editor's version.
    if(popup) return PartialView("_Saved",db.Partners.Local.Single(p=>p.N==n));
    TempData["ClientSettingsSaved"]=true;
    return RedirectToAction(nameof(Index),new{n});
   }
   ModelState.AddModelError("",error);
  }
  var name=await db.CustomerPartners().Where(p=>p.N==n).Select(p=>p.SiteName).SingleOrDefaultAsync();
  if(name==null)return NotFound();
  f.Name=name;return View(f);
 }
}
