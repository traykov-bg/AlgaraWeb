using Algara.Data.Data;
using System.Security.Claims;
using Algara.Data.Models;
using Algara.Data.Repositories;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Services;
using Algara.Web.Services.Cart;
using Algara.Web.Services.Checkout;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
namespace Algara.Web.Controllers;
public partial class AdminController
{
    [HttpGet("orders/create"), RequirePermission("Orders.View","Orders.Create","Partners.View")]
    [ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
    public async Task<IActionResult> OrderCreate([FromServices] CheckoutTokens tokens, [FromQuery] int? partnerN = null)
    {
        // An invalid or stale partner link must not start a retail order.
        if (!ModelState.IsValid || partnerN is <= 0 || partnerN == null && ModelState.ContainsKey(nameof(partnerN)))
            return BadRequest();
        var form=new StaffOrderForm { SubmissionToken=tokens.Issue(StaffOrderService.Owner(User)) };
        if (partnerN.HasValue) form.ChangePartner(partnerN.Value);
        await LoadStaffOrderAsync(form, initialize: !partnerN.HasValue);
        if (partnerN.HasValue)
        {
            if (form.Partner == null) return NotFound();
            form.FillSelectedContact();
        }
        return View(form);
    }
    [ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
    [HttpPost("orders/create"),ValidateAntiForgeryToken,EnableRateLimiting("DeliveryQuotes"),RequirePermission("Orders.View","Orders.Create","Partners.View")]
    public async Task<IActionResult> OrderCreate(StaffOrderForm form,string? command,[FromServices] StaffOrderService service)
    {
        var ct = HttpContext.RequestAborted;
        var choosePartner = command?.StartsWith("partner:", StringComparison.Ordinal) == true;
        string? inquiryCustomerId = null;
        if (form.InquiryN.HasValue)
        {
            var access = new StaffAccessService(_identityDb);
            if (!await access.HasPermissionAsync(User, PermissionCatalog.Inquiries.View, ct) ||
                !await access.HasPermissionAsync(User, PermissionCatalog.Inquiries.Manage, ct)) return Forbid();
            if (form.Storefront || form.CopiedFromOrderN.HasValue ||
                !choosePartner && command is not ("preview" or "submit" or "offices")) return BadRequest();
            var source = await _shopDb.Set<FurnitureInquiry>().Where(i => i.N == form.InquiryN)
                .Select(i => new { i.CustomerId }).SingleOrDefaultAsync(ct);
            if (source == null) return NotFound();
            inquiryCustomerId = source.CustomerId;
            if (choosePartner && inquiryCustomerId != null) return BadRequest();
        }
        if(form.Lines.Count>CartService.MaxLines || form.Services.Count>20) return BadRequest();
        var staffDraft = !form.Storefront && !form.InquiryN.HasValue;
        int? removedLine = null, removedService = null;
        if (form.Specifications.Count != 0 && (!staffDraft || form.Specifications.Count != form.Lines.Count)) return BadRequest();
        if (staffDraft && form.Specifications.Count == 0)
            form.Specifications = form.Lines.Select(_ => new StaffOrderSpecification()).ToList();
        if(command?.StartsWith("add:",StringComparison.Ordinal)==true)
        {
            var parts=command.Split(':');
            if(parts.Length==3 && int.TryParse(parts[1],out var productN) && int.TryParse(parts[2],out var variantN))
            {
                int? variant=variantN==0?null:variantN;
                var index = Enumerable.Range(0, form.Lines.Count).FirstOrDefault(i =>
                    form.Lines[i].ProductN == productN && form.Lines[i].VariantN == variant &&
                    (!staffDraft || !form.Specifications[i].IndividualManufacture), -1);
                if(index>=0 && form.Lines[index].Quantity<CartService.MaxQuantity)form.Lines[index]=form.Lines[index] with { Quantity=form.Lines[index].Quantity+1 };
                else if(index<0&&form.Lines.Count<CartService.MaxLines)
                {
                    form.Lines.Add(new(productN,variant,1));
                    if (staffDraft) form.Specifications.Add(new());
                }
                else form.Error = "Поръчката може да съдържа до 30 артикула и до 99 броя на ред.";
            }
        }
        else if(command?.StartsWith("remove:",StringComparison.Ordinal)==true && int.TryParse(command[7..],out var remove)&&remove>=0&&remove<form.Lines.Count)
        {
            form.Lines.RemoveAt(remove);
            removedLine = remove;
            if (staffDraft) form.Specifications.RemoveAt(remove);
        }
        else if (choosePartner)
        {
            if (!int.TryParse(command![8..], out var partner) || partner <= 0) return BadRequest();
            form.ChangePartner(partner);
        }
        else if(staffDraft && (command is "AddService" or "AddAssembly") && form.Services.Count<20)
        {
            var registry = await OrderServiceLines.LoadRegistryAsync(_shopDb, HttpContext.RequestAborted);
            var role = command == "AddAssembly" ? ServiceProductRoles.Assembly : ServiceProductRoles.Additional;
            if (registry.TryGetValue(role, out var product)) form.Services.Add(new(product.Name, product.Price, role));
            else form.Error = "Настройте активен служебен артикул за услугата.";
        }
        else if(command=="AddService" && form.Services.Count<20) form.Services.Add(new("",0));
        else if(command?.StartsWith("RemoveService:",StringComparison.Ordinal)==true && int.TryParse(command[14..],out var serviceIndex) && serviceIndex>=0 && serviceIndex<form.Services.Count)
        {
            form.Services.RemoveAt(serviceIndex);
            removedService = serviceIndex;
        }
        else if(command=="offices")
        {
            form.Cart=await service.ReadCartAsync(form);
            var delivery=HttpContext.RequestServices.GetRequiredService<Algara.Web.Services.Shipping.DeliveryQuoteService>();
            var result=await delivery.OfficesAsync(form.Cart,form.Destination.Method,form.Destination.City,HttpContext.RequestAborted);
            if(result.Success) { form.Destination.Offices=result.Offices; if(!result.Offices.Any(o=>o.Code==form.Destination.OfficeCode))form.Destination.OfficeCode=null; }
            else form.Error = !Algara.Web.Services.Shipping.DeliveryQuoteService.IsOffice(form.Destination.Method)
                ? "Изберете доставка до офис на Еконт или Спиди, а не до адрес."
                : !form.Cart.CanQuote ? "Проверете количеството и наличността на избраните артикули преди зареждане на офисите."
                : !Algara.Web.Services.Shipping.DeliveryQuoteService.AllowsCourier(form.Cart) ? "В избраните артикули има стока, която не позволява куриер."
                : $"Куриерът не върна офиси за {form.Destination.City}. Причина: {result.ErrorCode}. Проверете настройките за този куриер.";
        }
        else if(command is "preview" or "submit")
        {
            var standard = new HashSet<(int Product, int? Variant)>();
            for (var i = 0; i < form.Specifications.Count; i++)
            {
                if (form.Specifications[i].IndividualManufacture && string.IsNullOrWhiteSpace(form.Specifications[i].Comment))
                    ModelState.AddModelError($"Specifications[{i}].Comment", "Опишете индивидуалната изработка.");
                if (!form.Specifications[i].IndividualManufacture && !standard.Add((form.Lines[i].ProductN, form.Lines[i].VariantN)))
                    ModelState.AddModelError($"Lines[{i}].Quantity", "Този вариант вече е добавен. Обединете стандартните количества в един ред.");
            }
            if(!form.InquiryN.HasValue) {
                var registry=await OrderServiceLines.LoadRegistryAsync(_shopDb,HttpContext.RequestAborted);
                for(var i=0;i<form.Services.Count;i++) {
                    var item=form.Services[i];
                    if(item.ServiceRole is not (ServiceProductRoles.Assembly or ServiceProductRoles.Additional)) ModelState.AddModelError($"Services[{i}].ServiceRole","Изберете вид услуга.");
                    else if(!registry.ContainsKey(item.ServiceRole)) ModelState.AddModelError($"Services[{i}].ServiceRole","Липсва настроен служебен артикул за този вид услуга.");
                    if(string.IsNullOrWhiteSpace(item.Name) || item.Name.Length>100 || item.Name.Any(char.IsControl)) ModelState.AddModelError($"Services[{i}].Name","Въведете име на услугата до 100 знака.");
                    if(!AgreedOffer.Money(item.Amount,true)) ModelState.AddModelError($"Services[{i}].Amount","Въведете сума от 0 до 999999999 с до два знака след десетичната запетая.");
                }
            }
            if (form.PartnerN <= 0 || ModelState[nameof(form.PartnerN)]?.Errors.Count > 0 ||
                inquiryCustomerId == null && !string.IsNullOrWhiteSpace(form.PartnerSearch))
            {
                var message = inquiryCustomerId != null ? InquiryOrderCustomer.ChooseSite
                    : form.PartnerN > 0 ? "Изберете друг контрагент от резултатите или отменете смяната."
                    : "Потърсете контрагент по код, име или ЕИК и го изберете от резултатите.";
                ModelState.Remove(nameof(form.PartnerN));
                ModelState.AddModelError(nameof(form.PartnerN), message);
                form.Error = message;
            }
            if(ModelState.IsValid)
            {
                var n=await service.RunAsync(form,User,command=="submit",HttpContext.RequestAborted);
                if (n.HasValue)
                {
                    TempData["Success"] = "Служебната поръчка е записана и очаква потвърждение.";
                    if (!form.Storefront && Request.Headers["X-Algara-Editor"] == "staff-order")
                    {
                        Response.Headers.Location = Url.Action(nameof(OrderDetail), new { n });
                        return NoContent();
                    }
                    return RedirectToAction(form.Storefront ? nameof(StaffOrderReceipt) : nameof(OrderDetail), new { n });
                }
            }
            else { form.Error ??= "Проверете отбелязаните полета.";form.PreviewToken=null; }
        }
        if(command is not ("preview" or "submit"))form.PreviewToken=null;
        if (command != "preview") form.CustomerAgreed = false;
        if(command is not ("preview" or "submit")) form.RefreshDraftState(ModelState, removedLine, removedService);
        else
        {
            ModelState.Remove(nameof(form.PreviewToken));
            ModelState.Remove(nameof(form.CustomerAgreed));
            if (!form.Storefront && form.Error == StaffOrderForm.AgreementRequired)
            {
                ModelState.AddModelError(nameof(form.CustomerAgreed), form.Error);
                form.Error = null;
            }
        }
        // The signed preview must show the exact lines used to calculate it.
        if (form.Quote == null || form.PreviewToken == null)
            form.Cart = await service.ReadCartAsync(form);
        await LoadStaffOrderAsync(form, inquiryCustomerId);
        if (choosePartner) form.FillSelectedContact();
        if (!form.Storefront) return View(form);
        form.PartnerSearch = form.ProductSearch = null;
        ModelState.Remove(nameof(form.PartnerSearch));
        ModelState.Remove(nameof(form.ProductSearch));
        return View("StorefrontOrder", form);
    }
    [HttpGet("orders/{n:int}/copy"),RequirePermission("Orders.View","Orders.Create","Partners.View")]
    [ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
    public async Task<IActionResult> OrderCopy(int n,[FromServices] CheckoutTokens tokens,[FromServices] StaffOrderService service)
    {
        var ct=HttpContext.RequestAborted;
        var order=await _shopDb.Orders.AsNoTracking().Include(o=>o.OrderItems).SingleOrDefaultAsync(o=>o.N==n,ct);
        if(order==null)return NotFound();
        if(order.InquiryN.HasValue){TempData["Error"]="За индивидуална изработка създайте ново запитване и съгласувайте условията.";return RedirectToAction(nameof(OrderDetail),new{n});}
        var form=StaffOrderService.CopyForm(order,tokens.Issue(StaffOrderService.Owner(User)));
        if(form.PartnerN==0&&order.UserN.HasValue)
            form.PartnerN=await _shopDb.UnambiguousPartnerAsync(order.UserN.Value,ct)??0;
        await LoadStaffOrderAsync(form);
        if(form.Partner==null)
        {
            form.PartnerN=0;form.CustomerUserN=null;form.ActiveAccountCount=0;form.Customers.Clear();
            form.Error="Изберете активен контрагент за новата поръчка. Данните на получателя са пренесени.";
        }
        else if(form.CustomerUserN.HasValue&&!form.Customers.Any(c=>c.N==form.CustomerUserN))
        {
            form.CustomerUserN=null;
            form.Error="Акаунтът от първоначалната поръчка вече не е достъпен за избор. Проверете клиента за новата поръчка.";
        }
        form.Cart=await service.ReadCartAsync(form);
        return View("OrderCreate",form);
    }
    [HttpGet("orders/create/search"),RequirePermission("Orders.View","Orders.Create","Partners.View")]
    [ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
    public async Task<IActionResult> StaffOrderSearch(string? q,string kind)
    {
        q=q?.Trim();
        q ??= "";
        if(q.Length>100 || (kind=="partners" && q.Length<3))return Json(Array.Empty<object>());
        var ct=HttpContext.RequestAborted;
        if(kind=="partners")
        {
            var code = PartnerCatalogRules.SearchCode(q);
            var matches = await PartnerSelection.Matching(_shopDb.CustomerPartners().AsNoTracking().Where(p => p.IsActive), q)
                .OrderByDescending(p => p.Code == code).ThenByDescending(p => p.CompanyPartnerN == p.N)
                .ThenBy(p => p.Code).Take(20)
                .Select(p => new { p.N, p.Code, p.SiteName, CompanyName = p.Company != null && p.CompanyPartnerN != p.N ? p.Company.SiteName : null })
                .ToListAsync(ct);
            return Json(matches.Select(p => new { command = "partner:" + p.N,
                label = p.Code + " — " + p.SiteName + (p.CompanyName == null ? "" : " · " + p.CompanyName) }));
        }
        if(kind!="products")return BadRequest();
        var ids=await _shopDb.Products.AsNoTracking().Where(p=>p.IsActive&&!p.IsStaffOnly&&!p.IsService&&(p.Name.Contains(q)||p.Sku.Contains(q)||p.Variants.Any(v=>v.Sku.Contains(q))))
            .OrderBy(p=>p.Name).Select(p=>p.N).Take(20).ToListAsync(ct);
        var choices=new List<object>();var repo=new ProductRepository(_shopDb);
        var stock = await OrderStock.LoadAsync(_shopDb, ids, null, HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime, ct);
        foreach(var id in ids)
        {
            var p=await repo.GetByNAsync(id);if(p==null || !p.IsActive || p.IsStaffOnly || p.IsService)continue;
            if(p.OptionKind==ProductOptionKind.None)choices.Add(new {command=$"add:{p.N}:0",label=p.Name+" — "+p.Sku,stock=stock.Available(p, null)?.ToString()??"неизвестна"});
            else foreach(var v in p.GetSelectableVariants().OrderByDescending(v=>v.Sku.Contains(q,StringComparison.OrdinalIgnoreCase)))
                choices.Add(new {command=$"add:{p.N}:{v.N}",label=p.Name+" — "+v.Color?.Fabric?.GetName()+" / "+v.Color?.GetName()+" — "+v.Sku,stock=stock.Available(p, v.N)?.ToString()??"неизвестна"});
        }
        return Json(choices.Take(20));
    }
    [ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
    [HttpPost("/Checkout/Staff"),ValidateAntiForgeryToken,RequirePermission("Orders.View","Orders.Create","Partners.View")]
    public async Task<IActionResult> StaffCheckout([FromServices] CartService cart,[FromServices] CheckoutTokens tokens)
    {
        var snapshot=await cart.GetAsync();
        var form=new StaffOrderForm {Storefront=true,Cart=snapshot,Lines=snapshot.Lines.Select(l=>l.Entry).ToList(),SubmissionToken=tokens.Issue(StaffOrderService.Owner(User))};
        await LoadStaffOrderAsync(form, initialize: true);
        return View("StorefrontOrder", form);
    }
    [HttpGet("/Checkout/StaffOrder/{n:int}"),RequirePermission("Orders.View","Orders.Create","Partners.View")]
    public async Task<IActionResult> StaffOrderReceipt(int n)
    {
        var actor=User.FindFirstValue(ClaimTypes.NameIdentifier);
        var order=await _shopDb.Orders.AsNoTracking().Include(o=>o.OrderItems).SingleOrDefaultAsync(o=>o.N==n&&o.CreatedByStaffId==actor);
        return order==null?NotFound():View(order);
    }
    private async Task LoadStaffOrderAsync(StaffOrderForm form, string? inquiryCustomerId = null, bool initialize = false)
    {
        var ct=HttpContext.RequestAborted;
        if (!form.Storefront && !form.InquiryN.HasValue)
        {
            form.ServiceProducts = await OrderServiceLines.LoadRegistryAsync(_shopDb, ct);
            form.Stock = await OrderStock.LoadAsync(_shopDb, form.Lines.Select(l=>l.ProductN), null,
                HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime, ct);
        }
        form.EnabledCouriers=await _identityDb.CourierConfigurations.AsNoTracking().Where(c=>c.Enabled).Select(c=>c.Id).ToListAsync(ct);
        if (inquiryCustomerId != null)
        {
            var customer = form.InquiryCustomer ??= await InquiryOrderCustomer.LoadAsync(_shopDb, _identityDb, inquiryCustomerId, User, ct);
            form.CustomerUserN = customer.UserN;
            if (!customer.Partners.Any(p => p.N == form.PartnerN))
                form.PartnerN = customer.DefaultPartnerN;
            if (customer.Error != null) form.Error = customer.Error;
            return;
        }
        // The retail partner is a starting value only. A chosen partner survives draft edits and previews.
        if (initialize)
        {
            form.Partner = await RetailPartnerRegistry.ResolveAsync(_shopDb, ct);
            form.PartnerN = form.Partner?.N ?? 0;
            return;
        }
        form.Partner=await _shopDb.CustomerPartners().AsNoTracking().SingleOrDefaultAsync(p=>p.N==form.PartnerN&&p.IsActive,ct);
        if (form.Partner == null)
        {
            if (form.PartnerN > 0) form.Error ??= "Контрагентът не е активен или липсва. Изберете друг от резултатите.";
            form.PartnerN = 0;
            form.CustomerUserN = null;
            return;
        }
        var linkedIds=await _shopDb.ActivePartnerLinks().Where(l=>l.PartnerN==form.PartnerN).Select(l=>l.UserN).ToListAsync(ct);
        var activeIds = await _identityDb.Users.Where(u => linkedIds.Contains(u.N) && u.IsActive).Select(u => u.N).ToListAsync(ct);
        form.ActiveAccountCount = activeIds.Count;
        var access=new StaffAccessService(_identityDb);
        if(form.Partner is { AllowAccountLinks:true } &&
            await access.HasPermissionAsync(User,PermissionCatalog.Users.View,ct)&&await access.HasPermissionAsync(User,PermissionCatalog.Users.ViewDossier,ct))
        {
            var actorId=User.FindFirstValue(ClaimTypes.NameIdentifier);
            var actorRoles=await _identityDb.UserRoles.Where(r=>r.User.Id==actorId).Select(r=>r.Role.Name).ToListAsync(ct);
            foreach(var user in await _identityDb.Users.AsNoTracking().Where(u=>linkedIds.Contains(u.N)&&u.IsActive).OrderBy(u=>u.FirstName).ToListAsync(ct))
            {
                var roles=await _identityDb.UserRoles.Where(r=>r.UserN==user.N).Select(r=>r.Role.Name).ToListAsync(ct);
                if(StaffAccountManagementRules.CanManage(actorRoles,roles)) form.Customers.Add(new(user.N,(user.FirstName+" "+user.LastName).Trim()+" — "+user.Email,(user.FirstName+" "+user.LastName).Trim(),user.PhoneNumber,user.Email));
            }
        }
        if (form.ActiveAccountCount == form.Customers.Count) form.DefaultSingleCustomer(activeIds);
    }
}
