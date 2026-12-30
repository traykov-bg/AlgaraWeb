using Algara.Data.Models;
using Algara.Web.Authorization;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Shipping;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
namespace Algara.Web.Controllers;
public partial class AdminController
{
 [HttpGet("orders/{n}/split"), RequirePermission("Orders.View","Orders.Split")]
 public async Task<IActionResult> OrderSplit(int n,[FromServices]DeliveryQuoteService delivery)
 {
  var order=await _shopDb.Orders.AsNoTracking().Include(o=>o.OrderItems).SingleOrDefaultAsync(o=>o.N==n);
  if(order==null)return NotFound();
  if(!OrderSplitService.CanSplit(order)){TempData["Error"]="Разделяне е възможно само за потвърдена поръчка без товарителница.";return RedirectToAction(nameof(OrderDetail),new{n});}
  var options=await delivery.ConfiguredOptionsAsync(HttpContext.RequestAborted);
  ViewData["EcontSandbox"]=options.EcontSandbox;
  return View(new OrderSplitForm{EnabledCouriers=options.EnabledCouriers,AllowOwnTransport=options.AllowOwnTransport,Paid=await _shopDb.OrderPayments.Where(p=>p.OrderN==n).SumAsync(p=>(decimal?)p.Amount)??0m,Order=order,Version=Convert.ToBase64String(order.RowVersion),Remaining=OrderSplitService.ReadDestination(order.DeliverySnapshot),Separated=OrderSplitService.ReadDestination(order.DeliverySnapshot)});
 }
 [HttpPost("orders/{n}/split"),ValidateAntiForgeryToken,EnableRateLimiting("DeliveryQuotes"),RequirePermission("Orders.View","Orders.Split")]
 public async Task<IActionResult> OrderSplit(int n,OrderSplitForm form,string? command,[FromServices]OrderSplitService split,[FromServices]DeliveryQuoteService delivery)
 {
  form.Order=(await _shopDb.Orders.AsNoTracking().Include(o=>o.OrderItems).SingleOrDefaultAsync(o=>o.N==n))!;
  if(form.Order==null)return NotFound();
  form.Paid=await _shopDb.OrderPayments.Where(p=>p.OrderN==n).SumAsync(p=>(decimal?)p.Amount)??0m;
  if(!Algara.Web.Services.Payments.PaymentService.Parse(form.PaymentAmount,out var amount) || amount<0 || decimal.Round(amount,2)!=amount || amount>form.Paid)ModelState.AddModelError(nameof(form.PaymentAmount),"Въведете сума между нула и общото платено с до два знака.");
  if(ModelState.IsValid)
  {
   var child=await split.RunAsync(n,form,User,command=="submit",HttpContext.RequestAborted);
   if(child!=null){TempData["Success"]=$"Поръчката е разделена. Нова поръчка #{child}.";return RedirectToAction(nameof(OrderDetail),new{n=child});}
   foreach(var error in form.FieldErrors)ModelState.AddModelError(error.Key,error.Value);
  }
  else {form.Error="Проверете въведените данни.";form.PreviewToken=null;}
  var options=await delivery.ConfiguredOptionsAsync(HttpContext.RequestAborted);
  ViewData["EcontSandbox"]=options.EcontSandbox;
  form.EnabledCouriers=options.EnabledCouriers;
  form.AllowOwnTransport=options.AllowOwnTransport;
  ModelState.Remove(nameof(form.PreviewToken));
  // Agreement applies only to the exact preview; a new preview always requires a fresh check.
  form.CustomerAgreed=false;ModelState.SetModelValue(nameof(form.CustomerAgreed),new Microsoft.AspNetCore.Mvc.ModelBinding.ValueProviderResult("false"));
  return View(form);
 }
}
