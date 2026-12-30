using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.Services.Cart;
using Algara.Web.Services.Warehouse;
using Algara.Web.Services.Email;
using Algara.Web.Services.Shipping;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
namespace Algara.Web.Services.Checkout;

public sealed class OrderSplitService(ShopDbContext db, DeliveryQuoteService delivery, EmailDeliveryReadiness readiness,
 EmailOutboxFactory outbox, IDataProtectionProvider protection, TimeProvider clock, IHostEnvironment? environment = null)
{
 private readonly IDataProtector protector = protection.CreateProtector("Algara.OrderSplit.v1");
 private sealed record Ticket(string Fingerprint, DateTimeOffset Expires);
 public static bool AllowsSandbox(string? environmentName) => string.Equals(environmentName, Environments.Development, StringComparison.OrdinalIgnoreCase);
 // A direct sale can only be split after its erroneous handover was cancelled.
 // The new order has no same-submission receipt. Its payments can be advances.
 public static string? SplitChannel(string? channel) => channel == "DirectSale" ? "InStore" : channel;
 public static bool CanSplit(Order order) => order.SubmissionId != null && order.Status == OrderStatus.Confirmed && string.IsNullOrEmpty(order.WaybillNumber);
 public static int ReadyQuantity(OrderItem item) => item.IsService ? 0 : item.IndividualManufacture ? item.ReadyQuantity : Math.Max(item.ReservedQuantity, item.DeductedQuantity);
 public async Task<int?> RunAsync(int n, OrderSplitForm form, ClaimsPrincipal actor, bool submit, CancellationToken ct)
 {
  form.Error = null;
  form.FieldErrors.Clear();
  try { return await RunCoreAsync(n, form, actor, submit, ct); }
  catch (ServiceProductConfigurationException ex) { db.ChangeTracker.Clear(); form.Error = ex.Message; form.PreviewToken = null; return null; }
  catch (DbUpdateException) { db.ChangeTracker.Clear(); form.Error = "Поръчката е променена. Презаредете и изчислете отново."; return null; }
  catch (SqlException ex) when (ex.Number is 1205 or 1222 or 51004) { db.ChangeTracker.Clear(); form.Error = "Поръчката се обработва. Опитайте отново."; return null; }
 }
 private async Task<int?> RunCoreAsync(int n, OrderSplitForm form, ClaimsPrincipal actor, bool submit, CancellationToken ct)
 {
  int? Fail(string text) { form.Error = text; form.PreviewToken = null; return null; }
  if (submit && new[] { form.Remaining, form.Separated }.Any(d => d.Method == DeliveryMethod.OwnTransport && (string.IsNullOrWhiteSpace(d.Address) || d.Address.Any(char.IsControl)))) return Fail("Въведете адрес за всяка доставка със собствен транспорт.");
  string? site = null;
  await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
  await db.Database.ExecuteSqlRawAsync("""
   DECLARE @r int;
   EXEC @r=sys.sp_getapplock @Resource=N'Algara.AccessManagement',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
   IF @r<0 THROW 51004,'Order busy.',1;
   EXEC @r=sys.sp_getapplock @Resource=N'Algara:ProductCodes',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
   IF @r<0 THROW 51004,'Order busy.',1;
   """, ct);
  await using var identity = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>().UseSqlServer(db.Database.GetDbConnection()).Options);
  await identity.Database.UseTransactionAsync(tx.GetDbTransaction(), ct);
  var access = new StaffAccessService(identity);
  if (!await access.HasPermissionAsync(actor, PermissionCatalog.Orders.View, ct) || !await access.HasPermissionAsync(actor, PermissionCatalog.Orders.Split, ct)) return Fail("Нямате право за разделяне на поръчки.");
  db.ChangeTracker.Clear();
  var order = await db.Orders.Include(o=>o.OrderItems).ThenInclude(i=>i.Product).ThenInclude(p=>p.ShippingParcels).SingleOrDefaultAsync(o=>o.N==n, ct);
  if (order == null) return Fail("Поръчката не е намерена.");
  form.Order = order;
  var paid=await db.OrderPayments.Where(p=>p.OrderN==n).SumAsync(p=>(decimal?)p.Amount,ct)??0m;
  form.Paid=paid;
  if(paid>0 && (!await access.HasPermissionAsync(actor,PermissionCatalog.Payments.View,ct) || !await access.HasPermissionAsync(actor,PermissionCatalog.Payments.Record,ct))) return Fail("Разделяне на платена поръчка изисква преглед и отчитане на плащания.");
  if(!Algara.Web.Services.Payments.PaymentService.Parse(form.PaymentAmount,out var paymentAmount) || paymentAmount<0 || decimal.Round(paymentAmount,2)!=paymentAmount || paymentAmount>paid) return Fail("Проверете сумата за прехвърляне към отделената поръчка.");
  var email = AccountEmailRules.NormalizeEmail(order.ContactEmail);
  if (submit && email != null) { site = await readiness.GetPublicSiteUrlAsync(ct); if (site == null) return Fail("Настройте изпращането на имейли преди разделяне."); }
  if (!CanSplit(order) || Convert.ToBase64String(order.RowVersion)!=form.Version) return Fail("Разделяне е възможно само за непроменена потвърдена поръчка без товарителница.");
  if (string.IsNullOrWhiteSpace(form.Reason) || form.Reason.Length > 500 || form.Reason.Any(char.IsControl)) {
   form.FieldErrors[nameof(form.Reason)]="Посочете кратко основание за разделянето (до 500 знака).";
   return Fail("Посочете кратко основание за разделянето.");
  }
  var goods=order.OrderItems.Where(i=>!i.IsService).ToList();
  var services=OrderServiceLines.Services(order).ToList();
  if (form.Quantities.Keys.Any(id=>goods.All(i=>i.N!=id))) return Fail("Невалидни артикули.");
  foreach(var service in services) {
   var amount=form.ServiceAmounts.GetValueOrDefault(service.N);
   if(amount<0 || amount>service.UnitPrice || decimal.Round(amount,2)!=amount)
    form.FieldErrors[$"ServiceAmounts[{service.N}]"]="Въведете сума от нула до стойността на услугата, с най-много два десетични знака.";
  }
  var allocation=OrderSplitServices.Allocate(services,form.ServiceAmounts,form.ZeroServiceItems);
  if(allocation==null)return Fail("Проверете разпределението на услугите; общата стойност трябва да се запази.");
  var moved = new List<CartLine>(); var retained = new List<CartLine>();
  foreach(var item in goods.OrderBy(i=>i.N))
  {
   var quantity=form.Quantities.GetValueOrDefault(item.N);
   if(quantity<0 || quantity>item.Quantity || quantity>ReadyQuantity(item)) {
    form.FieldErrors[$"Quantities[{item.N}]"]="Изберете количество от нула до наличната част.";
    return Fail("Изберете само наличната част за отделяне и оставете артикули в първоначалната поръчка.");
   }
   if(quantity>0) moved.Add(new CartLine{Entry=new(item.ProductN,item.VariantN,quantity),Product=item.Product,UnitPrice=item.UnitPrice,IndividualManufacture=item.IndividualManufacture});
   if(quantity<item.Quantity) retained.Add(new CartLine{Entry=new(item.ProductN,item.VariantN,item.Quantity-quantity),Product=item.Product,UnitPrice=item.UnitPrice,IndividualManufacture=item.IndividualManufacture});
  }
  if(moved.Count==0 || retained.Count==0) return Fail("И двете поръчки трябва да съдържат поне един артикул.");
  var warehouseHeld = await WarehouseReservations.ReservedByLineAsync(db, order.N, ct);
  var activeWarehouse = await WarehouseCutover.ActiveCompanyAsync(db, ct) != null;
  if(activeWarehouse && goods.Any(i => form.Quantities.GetValueOrDefault(i.N) > warehouseHeld.GetValueOrDefault(i.N)))
   return Fail("Първо запазете отделяните бройки в склада от „Сверяване“.");
  if(!activeWarehouse && goods.Any(i => i.Quantity - form.Quantities.GetValueOrDefault(i.N) < warehouseHeld.GetValueOrDefault(i.N)))
   return Fail("Първо освободете складовата резервация за отделяните бройки от „Сверяване“.");
  var childNeedsDeposit = moved.Any(l => l.IndividualManufacture);
  var parentNeedsDeposit = Payments.PaymentRules.RequiresManufacture(
      goods.Where(i => i.Quantity > form.Quantities.GetValueOrDefault(i.N)));
  var leftCart=new CartSnapshot{Lines=retained};var rightCart=new CartSnapshot{Lines=moved};
  async Task<DeliveryQuoteResult> Quote(CartSnapshot cart, SplitDestination destination)
  {
   if(DeliveryQuoteService.IsOffice(destination.Method) && !string.IsNullOrWhiteSpace(destination.City))
   {
    var offices=await delivery.OfficesAsync(cart,destination.Method,destination.City,ct,destination.SettlementCode);
    if(offices.Success) destination.Offices=offices.Offices;
   }
   var separating = ReferenceEquals(cart, rightCart);
   // Both parts are confirmed. The allocation must cover each minimum below
   // unless explicitly waived. Do not subtract an unpaid advance from either COD.
   var payment = CheckoutPayment.RevisedCourier(order, separating ? paymentAmount : paid - paymentAmount,
       allocation.Sum(s => separating ? s.Separated : s.Remaining), manufacture: false);
   var result=await delivery.CalculateAsync(cart,destination.Method,destination.City,destination.PostalCode,destination.Address,
       destination.OfficeCode,ct,payment,destination.SettlementCode,destination.TransportFallbackToken);
   if (destination.Method != DeliveryMethod.OwnTransport || result.ErrorKey == "OwnTransportNotAllowed")
    destination.TransportFallbackToken = result.TransportFallbackToken;
   return result;
  }
  var left=await Quote(leftCart,form.Remaining); var right=await Quote(rightCart,form.Separated);
  if (left.ErrorKey == "CashOnDeliveryLimit" || right.ErrorKey == "CashOnDeliveryLimit")
   return Fail("Наложеният платеж надвишава лимита на Еконт. Съгласувайте банков превод с клиента.");
  if(left.Quote==null || right.Quote==null) return Fail("Доставката не може да бъде изчислена. Проверете допустимия транспорт, адресите и избраните офиси. ");
  left=new(left.Quote with { ServicesAmount=allocation.Sum(s=>s.Remaining) });
  right=new(right.Quote with { ServicesAmount=allocation.Sum(s=>s.Separated) });
  var registry=await OrderServiceLines.LoadRegistryAsync(db,ct);
  var leftDelivery=form.Remaining.Method==DeliveryMethod.Pickup ? null : OrderServiceLines.Create(registry,ServiceProductRoles.Delivery,null,left.Quote!.DeliveryAmount);
  var rightDelivery=form.Separated.Method==DeliveryMethod.Pickup ? null : OrderServiceLines.Create(registry,ServiceProductRoles.Delivery,null,right.Quote!.DeliveryAmount);
  var testQuote = left.Quote!.IsTest || right.Quote!.IsTest;
  if(testQuote && !AllowsSandbox(environment?.EnvironmentName)) return Fail("Тестова куриерска калкулация може да се използва за разделяне само в среда Development.");
  form.RemainingQuote=left.Quote;form.SeparatedQuote=right.Quote;
  var now=clock.GetUtcNow().UtcDateTime;
  var splitOn=OrderTime.Day(now);
  var choice = CheckoutPayment.Choice(order, includeStaff: true);
  var posActive = choice == CheckoutPayment.Receipt &&
    (form.Remaining.Method == DeliveryMethod.Pickup && Payments.CashPaymentLimit.Reached(left.Quote!.Total) ||
     form.Separated.Method == DeliveryMethod.Pickup && Payments.CashPaymentLimit.Reached(right.Quote!.Total)) &&
    await db.PaymentMethods.AnyAsync(m => m.N == 3 && m.IsActive, ct);
  form.RemainingPayment = CheckoutPayment.RevisedChoice(choice, form.Remaining.Method, left.Quote!.Total, posActive);
  form.SeparatedPayment = CheckoutPayment.RevisedChoice(choice, form.Separated.Method, right.Quote!.Total, posActive);
  if (SplitCashError(form.RemainingPayment, left.Quote.Total, form.SeparatedPayment, right.Quote.Total) is { } limit)
   return Fail(limit);
  var originalTiming=LeadTimes.Read(order);
  if(originalTiming!=null)
  {
   form.RemainingBy=LeadTimes.SplitDeadline(originalTiming,goods,form.Quantities,form.Remaining.Method,false,splitOn);
   form.SeparatedBy=LeadTimes.SplitDeadline(originalTiming,goods,form.Quantities,form.Separated.Method,true,splitOn);
  }
  var remainingDestination=RevisedDestination(order,form.Remaining,left.Quote,posActive);
  var separatedDestination=RevisedDestination(order,form.Separated,right.Quote,posActive);
  if(remainingDestination.Length>4000 || separatedDestination.Length>4000)
   return Fail("Данните за доставка са твърде дълги. Проверете адресите на двете поръчки.");
  var fingerprint=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {
   n,form.Version,Actor=actor.FindFirstValue(ClaimTypes.NameIdentifier),Session=actor.FindFirstValue("SessionId"),Stamp=actor.FindFirstValue("SecurityStamp"),form.Reason,
   PaymentAmount=paymentAmount,Paid=paid,form.PaymentException,form.RemainingBy,form.SeparatedBy,
   Quantities=form.Quantities.OrderBy(p=>p.Key),Services=form.ServiceAmounts.OrderBy(p=>p.Key),ZeroServices=form.ZeroServiceItems.Order(),
   LeftDelivery=leftDelivery==null?null:new {leftDelivery.ProductN,leftDelivery.ProductName,leftDelivery.Sku,leftDelivery.ServiceRole,leftDelivery.UnitPrice,leftDelivery.CatalogUnitPrice},
   RightDelivery=rightDelivery==null?null:new {rightDelivery.ProductN,rightDelivery.ProductName,rightDelivery.Sku,rightDelivery.ServiceRole,rightDelivery.UnitPrice,rightDelivery.CatalogUnitPrice},
   Left=remainingDestination,Right=separatedDestination,
   LeftCollection=left.Quote.CashOnDelivery,RightCollection=right.Quote.CashOnDelivery,
   LeftTotal=left.Quote.Total,RightTotal=right.Quote!.Total,form.RemainingPayment,form.SeparatedPayment
  }))));
  if(!submit){form.PreviewToken=protector.Protect(JsonSerializer.Serialize(new Ticket(fingerprint,clock.GetUtcNow().AddMinutes(15))));return null;}
  Ticket? ticket=null;
  try { if(form.PreviewToken?.Length is >0 and <20000) ticket=JsonSerializer.Deserialize<Ticket>(protector.Unprotect(form.PreviewToken)); }
  catch(Exception ex) when(ex is CryptographicException or JsonException) { }
  if(ticket?.Fingerprint!=fingerprint || ticket.Expires<=clock.GetUtcNow()) return Fail("Изчислете отново и потвърдете, че клиентът е приел двете нови суми.");
  if(!form.CustomerAgreed) {
   form.FieldErrors[nameof(form.CustomerAgreed)]="Потвърдете, че клиентът прие разделянето и двете нови крайни суми.";
   form.Error=form.FieldErrors[nameof(form.CustomerAgreed)];
   return null;
  }
  var guest=AccountEmailRules.Issue();
  var actorId=actor.FindFirstValue(ClaimTypes.NameIdentifier)!;
  var child=new Order{CreateById=actorId,InquiryN=order.InquiryN,InquiryOfferN=order.InquiryOfferN,SplitFromN=order.N,UserN=order.UserN,PartnerN=order.PartnerN,PartnerSnapshot=order.PartnerSnapshot,CreationChannel=SplitChannel(order.CreationChannel),CreatedByStaffId=order.CreatedByStaffId,SubmissionId=guest.Id,GuestTokenHash=guest.Hash,ContactName=order.ContactName,
   ContactEmail=order.ContactEmail,ContactPhone=order.ContactPhone,Comment=order.Comment,InvoiceDetails=order.InvoiceDetails,
   Status=OrderStatus.Confirmed,CreatedAt=now,ConfirmedAtUtc=order.ConfirmedAtUtc,TermsAcceptedAtUtc=order.TermsAcceptedAtUtc,
   DeliverySnapshot=separatedDestination};
  child.DepositPercent=order.DepositPercent;child.DepositExempt=order.DepositExempt;child.DeferredPaymentDays=order.DeferredPaymentDays;
  if(paymentAmount>right.Quote.Total || paid-paymentAmount>left.Quote.Total) return Fail("Разпределеното плащане надвишава стойността на една от поръчките.");
  var percent = order.DepositPercent ?? 50m;
  var insufficient = order.DepositExempt != true &&
      ((childNeedsDeposit && paymentAmount < CourierPayment.Minimum(right.Quote.Total, percent)) ||
       (parentNeedsDeposit && paid - paymentAmount < CourierPayment.Minimum(left.Quote.Total, percent)));
  if(insufficient && (string.IsNullOrWhiteSpace(form.PaymentException) || form.PaymentException.Length>1000 || !await access.HasPermissionAsync(actor,PermissionCatalog.Payments.Override,ct))) {
   form.FieldErrors[nameof(form.PaymentException)]="Недостатъчно капаро след разделянето. Нужно е право за изключение и причина до 1000 знака.";
   return Fail("Недостатъчно капаро след разделянето. Нужно е право за изключение и причина.");
  }
  var beforeTotal=order.TotalAmount;
  foreach(var item in goods)
  {
   var quantity=form.Quantities.GetValueOrDefault(item.N);if(quantity==0)continue;
   var separated = OrderSplitQuantities.Transfer(item,quantity);
   child.OrderItems.Add(separated);
   if(activeWarehouse) await WarehouseReservations.SplitAsync(db, item, separated, actorId, now, ct);
   if(item.Quantity==0){db.OrderItems.Remove(item);order.OrderItems.Remove(item);}
  }
  foreach(var service in allocation) {
   if(service.Separated>0 || service.MoveZero) child.OrderItems.Add(OrderSplitServices.Copy(service.Source,service.Separated));
   if(service.Remaining==0 && (service.Separated>0 || service.MoveZero)) {
    db.OrderItems.Remove(service.Source);order.OrderItems.Remove(service.Source);
   } else service.Source.UnitPrice=service.Remaining;
  }
  foreach(var oldDelivery in order.OrderItems.Where(OrderServiceLines.IsDelivery).ToArray()) {
   db.OrderItems.Remove(oldDelivery);order.OrderItems.Remove(oldDelivery);
  }
  if(leftDelivery!=null)order.OrderItems.Add(leftDelivery);
  if(rightDelivery!=null)child.OrderItems.Add(rightDelivery);
  var deliveryAddressChanged=Scheduling.VisitRules.DeliveryDestinationChanged(order.DeliverySnapshot,remainingDestination);
  order.DeliverySnapshot=remainingDestination;order.RecordUpdate(actorId, now);
  await Scheduling.OrderVisitChanges.ReconcileAsync(db,order,actorId,now,form.Reason,ct,deliveryAddressChanged);
  child.DepositRequired=Algara.Web.Services.Payments.PaymentRules.RequiresDeposit(child);
  order.DepositRequired=Algara.Web.Services.Payments.PaymentRules.RequiresDeposit(order);
  // Both resulting deposits were checked above, or explicitly waived for this split.
  order.DepositRecheckRequired=false;child.DepositRecheckRequired=false;
  db.Orders.Add(child);await db.SaveChangesAsync(ct);
  if(originalTiming!=null)
  {
   var timing=new LeadTimes(db);
   await timing.CaptureAsync(order,ct,originalTiming,splitOn);
   await timing.CaptureAsync(child,ct,originalTiming,splitOn);
   if(LeadTimes.Read(order)?.ExpectedBy!=form.RemainingBy || LeadTimes.Read(child)?.ExpectedBy!=form.SeparatedBy)
    return Fail("Сроковете са променени. Прегледайте и съгласувайте разделянето отново.");
  }
  if(order.TotalAmount!=left.Quote.Total || child.TotalAmount!=right.Quote.Total)
   return Fail("Сумите са променени. Прегледайте и съгласувайте разделянето отново.");
  if(paymentAmount>0) {
   foreach(var target in new[]{order,child}) db.OrderPayments.Add(new OrderPayment{OrderN=target.N,SubmissionId=Guid.NewGuid(),Kind=PaymentEntryKind.Allocation,Amount=target==child?paymentAmount:-paymentAmount,RelatedOrderN=target==child?order.N:child.N,Location="Разделяне / Split",MethodName="Разпределение / Allocation",PaidOn=Algara.Web.Services.Payments.PaymentRules.Today(clock),RecordedAtUtc=now,ActorId=actorId,ActorName=actor.Identity?.Name??"",Note=form.Reason});
  }
  var details=JsonSerializer.Serialize(new { Parent=order.N,Child=child.N,BeforeTotal=beforeTotal,RemainingTotal=order.TotalAmount,SeparatedTotal=child.TotalAmount,IsTest=testQuote,Services=form.ServiceAmounts,ZeroServices=form.ZeroServiceItems,PaymentAllocation=paymentAmount,PaymentException=insufficient?form.PaymentException:null,form.Reason });
  foreach(var target in new[]{order,child}) db.Set<OrderEvent>().Add(new OrderEvent{OrderN=target.N,Action="Split",Status=target.Status,ActorId=actorId,OccurredAtUtc=now,Details=details});
  if(email != null) identity.EmailOutboxMessages.Add(outbox.Create(email,(testQuote ? "[TEST] " : "")+"Алгара / Algara — Разделена поръчка / Order split #"+order.N,
   (testQuote ? "Тестова куриерска калкулация. / Test courier quote. " : "") +
   "Разделихме поръчката ви, както се уговорихме. Сумите по-долу са преди приспадане на плащанията." +
   "\nWe split your order as agreed. The totals below are before deducting any payments." +
   SplitSummary(order) + SplitSummary(child),site+"/Checkout/Access#"+guest.LinkValue,null,null,
   $"Преглед на новата поръчка / View new order #{child.N}"));
  await db.SaveChangesAsync(ct);await identity.SaveChangesAsync(ct);await tx.CommitAsync(ct);return child.N;
 }
 private static string SplitSummary(Order order) =>
  $"\n\nПоръчка / Order #{order.N} · Общо / Total {order.TotalAmount:N2} EUR" + LeadTimes.Read(order)?.EmailText(order);

 internal static string? SplitCashError(string? left, decimal remaining, string? right, decimal separated)
 {
  if (left == CheckoutPayment.Receipt && Payments.CashPaymentLimit.Reached(remaining)) return "За оставащата поръчка е необходим банков превод. Съгласувайте го с клиента.";
  if (right == CheckoutPayment.Receipt && Payments.CashPaymentLimit.Reached(separated)) return "За отделената поръчка е необходим банков превод. Съгласувайте го с клиента.";
  return null;
 }

 internal static string RevisedDestination(Order order, SplitDestination destination, DeliveryQuote quote, bool posActive = false)
 {
  var current = JsonNode.Parse(DestinationSnapshot(destination, quote))!.AsObject();
  var stored = OrderSnapshotJson.Read(order.DeliverySnapshot);
  // Splitting is not a new acceptance. Keep each recorded revision even without a payment plan.
  foreach (var key in new[] { "TermsPolicyVersion", "PrivacyPolicyVersion" })
   if (stored.Field(key) is { ValueKind: not JsonValueKind.Undefined } version)
    current[key] = JsonNode.Parse(version.GetRawText());
  var original = CheckoutPayment.Choice(order, includeStaff: true);
  var choice = CheckoutPayment.RevisedChoice(original, destination.Method, quote.Total, posActive);
  if (choice != null && (choice != CheckoutPayment.Receipt || CheckoutPayment.Choice(order) != null))
  {
   current["Payment"] = choice;
   current["PaymentPlan"] = "v1";
   var merchant = stored.Field("MerchantN");
   if (merchant.ValueKind == JsonValueKind.Number && merchant.TryGetInt32(out var id))
    current["MerchantN"] = id;
  }
  return DeliverySnapshotJson.Serialize(current);
 }

 public static string DestinationSnapshot(SplitDestination destination,DeliveryQuote quote)=>DeliverySnapshotJson.Serialize(new{
  destination.Method,Currency="EUR",Payment="OnReceipt",
  SettlementCode=destination.Method==DeliveryMethod.Pickup?null:destination.SettlementCode,
  City=destination.Method==DeliveryMethod.Pickup?null:quote.SettlementName ?? destination.City,
  PostalCode=destination.Method==DeliveryMethod.Pickup||DeliveryQuoteService.IsOffice(destination.Method)?null:destination.PostalCode,
  Address=destination.Method==DeliveryMethod.Pickup||DeliveryQuoteService.IsOffice(destination.Method)?null:destination.Address,
  AddressDetails=destination.Method==DeliveryMethod.Pickup||DeliveryQuoteService.IsOffice(destination.Method)?null:destination.AddressDetails,
  quote.Office,quote.IsTest,quote.RecipientPaysShipping
 });
 public static SplitDestination ReadDestination(string? snapshot)
 {
  if(snapshot==null)return new();
  var root=OrderSnapshotJson.Read(snapshot);
  // An unrecognized historical value must prompt for a choice instead of silently selecting pickup.
  return new()
  {
   Method=root.Method() ?? (DeliveryMethod)(-1),
   SettlementCode=root.Text("SettlementCode"), City=root.Text("City"), PostalCode=root.Text("PostalCode"), Address=root.Text("Address"),
   AddressDetails=root.Text("AddressDetails"), OfficeCode=root.Field("Office").Text("Code")
  };
 }
}
