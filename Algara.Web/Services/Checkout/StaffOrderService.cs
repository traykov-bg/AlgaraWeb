using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Data.Repositories;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.Services.Cart;
using Algara.Web.Services.Email;
using Algara.Web.Services.Inquiries;
using Algara.Web.Services.Shipping;
using Algara.Web.ViewModels;
using Algara.Web.ViewModels.Admin;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
namespace Algara.Web.Services.Checkout;

public sealed partial class StaffOrderService(ShopDbContext db, DeliveryQuoteService delivery, CheckoutTokens tokens,
    EmailDeliveryReadiness readiness, EmailOutboxFactory outbox, TimeProvider clock, IHostEnvironment? environment = null)
{
    public static string Owner(ClaimsPrincipal actor) => "staff-order:" + CheckoutService.Owner(actor) + ":" + actor.FindFirstValue("SessionId") + ":" + actor.FindFirstValue("SecurityStamp");
    public static StaffOrderForm CopyForm(Order order,string submissionToken)
    {
        var groups = order.OrderItems.Where(i => !i.IsService).OrderBy(i => i.N)
            .GroupBy(i => new { i.ProductN, i.VariantN, i.IndividualManufacture, Specification = i.IndividualManufacture ? i.ExecutionComment : null })
            .ToList();
        return new()
        {
            CopiedFromOrderN=order.N,SubmissionToken=submissionToken,
            PartnerN=order.PartnerN??0,CustomerUserN=order.UserN,
            ContactName=order.ContactName??"",Phone=order.ContactPhone??"",Email=order.ContactEmail,
            Channel=order.CreationChannel=="InStore"?"InStore":"Phone",
            Reason=$"Копие на поръчка № {order.N}",Comment=order.Comment,InvoiceDetails=order.InvoiceDetails,
            Destination=OrderSplitService.ReadDestination(order.DeliverySnapshot),
            Services=order.OrderItems.Where(i=>i.IsService && i.ServiceRole!=ServiceProductRoles.Delivery).OrderBy(i=>i.N)
                .Select(i=>new AgreedService(i.ProductName??"",i.UnitPrice*i.Quantity,i.ServiceRole??ServiceProductRoles.Additional)).ToList(),
            Lines=groups.Select(g=>new CartEntry(g.Key.ProductN,g.Key.VariantN,g.Sum(i=>i.Quantity))).ToList(),
            Specifications=groups.Select(g=>new StaffOrderSpecification { IndividualManufacture=g.Key.IndividualManufacture,
                Comment=string.Join(Environment.NewLine, g.Select(i=>i.ExecutionComment).Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct()) }).ToList()
        };
    }

    public static bool ValidLines(StaffOrderForm form)
    {
        if (form.Lines.Count is < 1 or > CartService.MaxLines ||
            form.Lines.Any(l => l.ProductN <= 0 || l.VariantN is <= 0 || l.Quantity is < 1 or > CartService.MaxQuantity)) return false;
        if (form.Specifications.Count == 0) return form.InquiryN.HasValue || AccountCartStore.ValidIdentities(form.Lines);
        if (form.InquiryN.HasValue || form.Storefront || form.Specifications.Count != form.Lines.Count ||
            form.Specifications.Any(s => s.Comment?.Length > 6000 || s.IndividualManufacture && string.IsNullOrWhiteSpace(s.Comment))) return false;
        // Distinct specifications may share a variant. Only the standard rows consume stock.
        return AccountCartStore.ValidIdentities(form.Lines.Where((_, i) => !form.Specifications[i].IndividualManufacture).ToList());
    }
    public static bool Valid(StaffOrderForm form) =>
        ValidDetails(form) && ValidLines(form) && AgreedOffer.ValidServices(form.Services);

    private static bool ValidDetails(StaffOrderForm form)
    {
        if (string.IsNullOrWhiteSpace(form.Email)) form.Email=null;
        return Validator.TryValidateObject(form, new ValidationContext(form), null, true) &&
        Validator.TryValidateObject(form.Destination, new ValidationContext(form.Destination), null, true) &&
        form.Channel is "Phone" or "InStore" && Enum.IsDefined(form.Destination.Method) &&
        !string.IsNullOrWhiteSpace(form.ContactName) && !string.IsNullOrWhiteSpace(form.Phone) && !string.IsNullOrWhiteSpace(form.Reason) &&
        !form.ContactName.Any(char.IsControl) && !form.Phone.Any(char.IsControl) && !form.Reason.Any(c => char.IsControl(c) && c is not ('\r' or '\n')) &&
        (string.IsNullOrWhiteSpace(form.Email) || AccountEmailRules.NormalizeEmail(form.Email) != null);
    }

    public async Task<CartSnapshot> ReadCartAsync(IReadOnlyList<CartEntry> entries)
    {
        if (entries.Count > CartService.MaxLines || !AccountCartStore.ValidIdentities(entries)) return new();
        return await new CartService(new ProductRepository(db), new FormCart(entries), clock, new StockReservationReader(db,clock)).GetAsync();
    }
    private sealed class FormCart(IReadOnlyList<CartEntry> entries) : ICartStore
    {
        public IReadOnlyList<CartEntry> Read() => entries;
        public void Write(IReadOnlyList<CartEntry> value) => throw new NotSupportedException();
    }
    public static string Fingerprint(StaffOrderForm form, CartSnapshot cart, DeliveryQuote quote, string partnerSnapshot, string? linkVersion)
    {
        var destination = form.Destination;
        var priced = CheckoutTokens.Fingerprint(cart,new CheckoutForm { Method=destination.Method,SettlementCode=destination.SettlementCode,City=destination.City,
            PostalCode=destination.PostalCode,Address=destination.Address,OfficeCode=destination.OfficeCode },quote);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {
            priced, form.BankRequired, form.StorePos, Services=form.InquiryN.HasValue?form.AgreedServices:form.Services, form.InquiryN,form.InquiryOfferN,form.InquiryVersion,quote.ServicesAmount,form.Storefront,form.CopiedFromOrderN,form.Channel,form.PartnerN,form.CustomerUserN,form.ContactName,form.Email,form.Phone,form.Reason,
            form.Comment,form.InvoiceDetails,form.Specifications,destination.AddressDetails,partnerSnapshot,linkVersion
        }))));
    }
    public Task<int?> RunAsync(StaffOrderForm form, ClaimsPrincipal actor, bool submit, CancellationToken ct) =>
        RunAsync(form, actor, submit, null, ct);

    private async Task<int?> RunAsync(StaffOrderForm form, ClaimsPrincipal actor, bool submit, int? proformaN, CancellationToken ct)
    {
        form.Error=null; form.Quote=null;
        try { return await RunCoreAsync(form,actor,submit,proformaN,ct); }
        catch(ServiceProductConfigurationException ex) { db.ChangeTracker.Clear();form.Error=ex.Message;form.PreviewToken=null;return null; }
        catch(DbUpdateException) { db.ChangeTracker.Clear();form.Error="Данните са променени. Изчислете отново.";form.PreviewToken=null;return null; }
        catch(SqlException ex) when(ex.Number is 1205 or 1222 or 51004) { db.ChangeTracker.Clear();form.Error="Поръчката се обработва. Опитайте отново.";form.PreviewToken=null;return null; }
    }
    private async Task<int?> RunCoreAsync(StaffOrderForm form, ClaimsPrincipal actor, bool submit, int? proformaN, CancellationToken ct)
    {
        int? Fail(string message) { form.Error=message;form.PreviewToken=null;return null; }
        var ticket=tokens.Read(form.SubmissionToken,proformaN.HasValue ? ProformaOwner(actor, proformaN.Value) : Owner(actor));
        if(ticket==null) return Fail("Формата е изтекла. Отворете нова служебна поръчка.");
        if(form.InquiryN.HasValue) form.Cart=await ReadCartAsync(form);
        // Proforma lines are never supplied by the browser. Rebuild them below from the locked source.
        if(!(proformaN.HasValue ? ValidDetails(form) : Valid(form))) return Fail("Проверете клиента, контакта, основанието и артикулите.");
        if(submit && form.Destination.Method==DeliveryMethod.OwnTransport &&
            (string.IsNullOrWhiteSpace(form.Destination.Address) || form.Destination.Address.Any(char.IsControl))) return Fail("Въведете адрес за доставка.");
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await db.Database.ExecuteSqlRawAsync("""
            DECLARE @r int;
            EXEC @r=sys.sp_getapplock @Resource=N'Algara.AccessManagement',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
            IF @r<0 THROW 51004,'Order busy.',1;
            EXEC @r=sys.sp_getapplock @Resource=N'Algara.PartnerCatalog',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
            IF @r<0 THROW 51004,'Order busy.',1;
            EXEC @r=sys.sp_getapplock @Resource=N'Algara:ProductCodes',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
            IF @r<0 THROW 51004,'Order busy.',1;
            """,ct);
        await using var identity=new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>().UseSqlServer(db.Database.GetDbConnection()).Options);
        await identity.Database.UseTransactionAsync(tx.GetDbTransaction(),ct);
        var access=new StaffAccessService(identity);
        foreach(var permission in new[]{PermissionCatalog.Orders.View,PermissionCatalog.Orders.Create,PermissionCatalog.Partners.View})
            if(!await access.HasPermissionAsync(actor,permission,ct)) return Fail("Нямате право за служебно създаване на поръчки.");
        if (proformaN.HasValue && !await access.HasPermissionAsync(actor, PermissionCatalog.Sales.View, ct))
            return Fail("Нямате право за подготовка на поръчка по проформа.");
        db.ChangeTracker.Clear();
        var existing=await db.Orders.AsNoTracking().SingleOrDefaultAsync(o=>o.SubmissionId==ticket.Id,ct);
        if(existing!=null) return existing.CreatedByStaffId==CheckoutService.Owner(actor)?existing.N:Fail("Невалидна поръчка.");
        FurnitureInquiry? inquiry = null;
        InquiryOffer? acceptedOffer = null;
        if(form.InquiryN.HasValue) {
            foreach(var permission in new[]{PermissionCatalog.Inquiries.View,PermissionCatalog.Inquiries.Manage})
                if(!await access.HasPermissionAsync(actor,permission,ct)) return Fail("Нямате право за поръчка по оферта.");
            inquiry=await db.Set<FurnitureInquiry>().Include(i=>i.Offers).SingleOrDefaultAsync(i=>i.N==form.InquiryN,ct);
            if(inquiry?.Status!=InquiryStatus.Accepted || inquiry.OrderN.HasValue || Convert.ToBase64String(inquiry.RowVersion)!=form.InquiryVersion)
                return Fail("Офертата е променена или вече има поръчка. Презаредете запитването.");
            acceptedOffer=inquiry.Offers.OrderByDescending(o=>o.N).FirstOrDefault();
            if(acceptedOffer==null || acceptedOffer.N!=form.InquiryOfferN || acceptedOffer.LinesJson==null || form.Storefront || form.CopiedFromOrderN.HasValue)
                return Fail("Запишете и потвърдете оферта с артикули преди създаване на поръчката.");
        }
        if(form.CopiedFromOrderN.HasValue&&await db.Orders.AnyAsync(o=>o.N==form.CopiedFromOrderN&&o.InquiryN!=null,ct))
            return Fail("Индивидуална изработка се договаря с нова оферта; не се копира като стандартна поръчка.");
        if(form.CopiedFromOrderN.HasValue&&!await db.Orders.AnyAsync(o=>o.N==form.CopiedFromOrderN,ct))
            return Fail("Първоначалната поръчка не е намерена. Отворете нова служебна поръчка.");
        string? linkVersion = null;
        if (inquiry?.CustomerId is { } customerId)
        {
            // Recheck the author and current sites inside the order transaction, even after a signed preview.
            var customer = await InquiryOrderCustomer.LoadAsync(db, identity, customerId, actor, ct);
            form.InquiryCustomer = customer;
            if (customer.Validate(form.CustomerUserN, form.PartnerN) is { } problem) return Fail(problem);
            var selected = customer.Partners.Single(p => p.N == form.PartnerN);
            if (selected.LinkVersion != null) linkVersion = Convert.ToBase64String(selected.LinkVersion);
        }
        var partner=await db.CustomerPartners().AsNoTracking().Include(p=>p.Company).SingleOrDefaultAsync(p=>p.N==form.PartnerN&&p.IsActive,ct);
        if(partner==null) return Fail("Изберете активен контрагент.");
        if (inquiry?.CustomerId == null)
        {
            var linkedIds=await db.ActivePartnerLinks().Where(l=>l.PartnerN==partner.N).Select(l=>l.UserN).ToListAsync(ct);
            var activeIds=await identity.Users.Where(u=>linkedIds.Contains(u.N)&&u.IsActive).Select(u=>u.N).ToListAsync(ct);
            // The account on a proforma was selected explicitly on its review page.
            if (!proformaN.HasValue) form.DefaultSingleCustomer(activeIds);
            if(activeIds.Count>0 && (!form.CustomerUserN.HasValue || !activeIds.Contains(form.CustomerUserN.Value)))
                return Fail("Изберете активен акаунт на контрагента. Поръчка без акаунт не е разрешена за този контрагент.");
        }
        if(inquiry?.CustomerId == null && form.CustomerUserN.HasValue)
        {
            if(!await access.HasPermissionAsync(actor,PermissionCatalog.Users.View,ct) || !await access.HasPermissionAsync(actor,PermissionCatalog.Users.ViewDossier,ct)) return Fail("Нямате право за избор на клиентски акаунт.");
            var target=await identity.Users.AsNoTracking().SingleOrDefaultAsync(u=>u.N==form.CustomerUserN&&u.IsActive,ct);
            var link=await db.ActivePartnerLinks().AsNoTracking().SingleOrDefaultAsync(l=>l.UserN==form.CustomerUserN&&l.PartnerN==partner.N,ct);
            if(target==null || link==null || !partner.AllowAccountLinks) return Fail("Акаунтът няма проверена връзка с този контрагент.");
            var actorRoles=await identity.UserRoles.Where(r=>r.User.Id==CheckoutService.Owner(actor)).Select(r=>r.Role.Name).ToListAsync(ct);
            var targetRoles=await identity.UserRoles.Where(r=>r.UserN==target.N).Select(r=>r.Role.Name).ToListAsync(ct);
            if(!StaffAccountManagementRules.CanManage(actorRoles,targetRoles)) return Fail("Нямате право да обслужвате този акаунт.");
            linkVersion=Convert.ToBase64String(link.RowVersion);
        }
        if (proformaN is int sourceN)
        {
            var n = await SaveProformaOrderAsync(sourceN, partner, form, ticket, identity, actor, ct);
            if (n.HasValue) await tx.CommitAsync(ct);
            return n;
        }
        var partnerSnapshot=OrderPartnerSnapshot.Create(partner);
        form.Cart=await ReadCartAsync(form);
        if(!form.Cart.CanQuote) return Fail("Проверете вариантите, цените и наличностите на артикулите.");
        var d=form.Destination;
        if(DeliveryQuoteService.IsOffice(d.Method)&&!string.IsNullOrWhiteSpace(d.City))
        {
            var offices=await delivery.OfficesAsync(form.Cart,d.Method,d.City,ct,d.SettlementCode);
            if(offices.Success)d.Offices=offices.Offices;
        }
        if (d.Method == DeliveryMethod.Pickup && acceptedOffer?.DeliveryAmount is > 0)
            return Fail("Договорената доставка не е нула. Променете и съгласувайте офертата за вземане от магазин.");
        var serviceInputs=acceptedOffer==null?form.Services:form.AgreedServices;
        var serviceRows=await BuildServiceRowsAsync(serviceInputs,acceptedOffer!=null,ct);
        var servicesAmount = serviceRows.Sum(x => x.UnitPrice);
        var goodsRows = await BuildGoodsRowsAsync(form);
        var manufacture = Payments.PaymentRules.RequiresManufacture(goodsRows);
        var courierPolicy = DeliveryQuoteService.Provider(d.Method).HasValue
            ? await CheckoutPayment.PolicyAsync(db, manufacture, d.Method, partner, ct) : null;
        form.StorePos = false;
        form.BankRequired = Payments.CashPaymentLimit.Reached(
            form.Cart.GoodsSubtotal + servicesAmount + (acceptedOffer?.DeliveryAmount ?? 0m));
        Task<DeliveryQuoteResult> QuoteAsync() => delivery.CalculateAsync(form.Cart,d.Method,d.City,d.PostalCode,d.Address,d.OfficeCode,ct,
            payment: courierPolicy?.Courier(form.BankRequired ? CheckoutPayment.Transfer : CheckoutPayment.Receipt,
                servicesAmount, acceptedOffer?.DeliveryAmount) ?? default,
            settlementCode:d.SettlementCode, transportFallbackToken:d.TransportFallbackToken);
        var result = await QuoteAsync();
        if (!form.BankRequired && result.Quote is { } first &&
            Payments.CashPaymentLimit.Reached(first.GoodsAmount + servicesAmount + (acceptedOffer?.DeliveryAmount ?? first.DeliveryAmount)))
        {
            form.BankRequired = true;
            if (DeliveryQuoteService.Provider(d.Method).HasValue) result = await QuoteAsync();
        }
        if (d.Method != DeliveryMethod.OwnTransport || result.ErrorKey == "OwnTransportNotAllowed")
            d.TransportFallbackToken = result.TransportFallbackToken;
        var resolvedServices=serviceRows.Select(i=>new AgreedService(i.ProductName!,i.UnitPrice,i.ServiceRole!,i.ProductN)).ToList();
        if(acceptedOffer==null) form.Services=resolvedServices; else form.AgreedServices=resolvedServices;
        if(result.Quote!=null) result=new(result.Quote with {
            DeliveryAmount=acceptedOffer?.DeliveryAmount??result.Quote.DeliveryAmount,
            ServicesAmount=servicesAmount });
        if (result.ErrorKey == "CashOnDeliveryLimit")
            return Fail("Сумата надвишава лимита на Еконт за наложен платеж. Съгласувайте плащането с клиента.");
        if(result.Quote==null) return Fail("Доставката не може да бъде изчислена. Проверете транспорта, адреса и офиса.");
        var merchantN = (int?)null;
        if (form.BankRequired)
        {
            var policy = (courierPolicy ?? await CheckoutPayment.PolicyAsync(db, manufacture, d.Method, partner, ct))
                .ForTotal(result.Quote.Total);
            form.StorePos = policy.StorePosAvailable;
            form.BankRequired = !form.StorePos;
            if (form.BankRequired && !policy.BankAvailable) return Fail("За тази стойност е необходим банков превод. Проверете банковата сметка и активните начини на плащане.");
            merchantN = policy.MerchantN;
        }
        else if (acceptedOffer != null) merchantN = (await TransferAccount.MerchantAsync(db, ct))?.N;
        OrderItem? deliveryRow=null;
        if(d.Method!=DeliveryMethod.Pickup) {
            var registry=await OrderServiceLines.LoadRegistryAsync(db,ct);
            deliveryRow=OrderServiceLines.Create(registry,ServiceProductRoles.Delivery,null,result.Quote.DeliveryAmount);
        }
        form.Quote=result.Quote;
        if(result.Quote.IsTest && !OrderSplitService.AllowsSandbox(environment?.EnvironmentName)) return Fail("Тестова куриерска цена е разрешена само в среда Development.");
        var fingerprint=Fingerprint(form,form.Cart,result.Quote,partnerSnapshot,linkVersion);
        if(!submit) { form.PreviewToken=tokens.Quote(ticket,fingerprint);return null; }
        if (!tokens.Matches(form.PreviewToken, ticket, fingerprint))
            return Fail("Изчислете отново и потвърдете съгласуваните с клиента данни и крайна сума.");
        if (!form.CustomerAgreed)
        {
            // The quote still matches. Let the employee confirm it without losing the signed preview.
            form.Error = StaffOrderForm.AgreementRequired;
            return null;
        }
        var email=AccountEmailRules.NormalizeEmail(form.Email);
        var site=email==null?null:await readiness.GetPublicSiteUrlAsync(ct);
        if(email!=null&&site==null) return Fail("Настройте изпращането на имейли преди запис на поръчка с имейл.");
        AccountEmailRules.TryParse(ticket.GuestSecret,out _,out var secret);
        var now=clock.GetUtcNow().UtcDateTime;
        var actorId=CheckoutService.Owner(actor);
        OfferAcceptance? acceptance = null;
        if (inquiry != null && acceptedOffer != null)
        {
            // An offer can be reissued and then agreed by phone. Ignore intervening staff notes.
            var decision = await db.Set<InquiryEvent>().AsNoTracking()
                .Where(e => e.InquiryN == inquiry.N && (e.Action == "Accept" || e.Action == "Complete" || e.Action == "Offer"))
                .OrderByDescending(e => e.N).FirstOrDefaultAsync(ct);
            acceptance = OfferAcceptance.Read(inquiry, acceptedOffer, decision, form.CustomerUserN);
        }
        var order=new Order { InquiryN=inquiry?.N,InquiryOfferN=acceptedOffer?.N,PartnerN=partner.N,PartnerSnapshot=partnerSnapshot,UserN=form.CustomerUserN,
            TermsAcceptedAtUtc=acceptance?.AtUtc,
            CreateById=actorId,CreatedByStaffId=actorId,CreationChannel=form.Channel,SubmissionId=ticket.Id,
            GuestTokenHash=email==null?null:Convert.ToHexString(SHA256.HashData(secret)),
            ContactName=form.ContactName.Trim(),ContactEmail=email,ContactPhone=form.Phone.Trim(),
            Comment=form.Comment?.Trim(),InvoiceDetails=form.InvoiceDetails?.Trim(),CreatedAt=now,
            DeliverySnapshot = DeliverySnapshotJson.Serialize(new
            {
                d.Method, Currency = "EUR",
                TermsPolicyVersion = acceptance?.Terms, PrivacyPolicyVersion = acceptance?.Privacy,
                Payment = form.StorePos ? CheckoutPayment.StorePos : form.BankRequired ? CheckoutPayment.Transfer : CheckoutPayment.Receipt,
                PaymentPlan = form.BankRequired || form.StorePos ? "v1" : null, MerchantN = merchantN,
                SettlementCode = d.Method == DeliveryMethod.Pickup ? null : d.SettlementCode,
                City = result.Quote.SettlementName,
                PostalCode = d.Method == DeliveryMethod.Pickup ? null : d.PostalCode,
                Address = d.Method == DeliveryMethod.Pickup || DeliveryQuoteService.IsOffice(d.Method) ? null : d.Address,
                AddressDetails = d.Method == DeliveryMethod.Pickup || DeliveryQuoteService.IsOffice(d.Method) ? null : d.AddressDetails,
                result.Quote.Office, result.Quote.RecipientPaysShipping, result.Quote.IsTest
            }),DeliveryAmount=result.Quote.DeliveryAmount,TotalAmount=result.Quote.Total };
        foreach (var row in goodsRows) order.OrderItems.Add(row);
        foreach(var serviceRow in serviceRows) order.OrderItems.Add(serviceRow);
        if(deliveryRow!=null) order.OrderItems.Add(deliveryRow);
        if(inquiry!=null && acceptedOffer!=null) {
            // The final destination and total are a new, explicitly phone/on-site agreed version.
            var finalized=new InquiryOffer { InquiryN=inquiry.N,LinesJson=acceptedOffer.LinesJson,ServicesJson=JsonSerializer.Serialize(resolvedServices,new JsonSerializerOptions { Encoder=System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All) }),
                DeliveryAmount=result.Quote.DeliveryAmount,Price=result.Quote.Total,Terms=acceptedOffer.Terms,Description=acceptedOffer.Description,
                AtUtc=now,ActorId=order.CreatedByStaffId! };
            db.Add(finalized);await db.SaveChangesAsync(ct);order.InquiryOfferN=finalized.N;
        }
        await new LeadTimes(db).CaptureAsync(order, ct);
        await RegisterStaffOrderAsync(order, new { form.Channel,form.Reason,form.InquiryN,order.InquiryOfferN,form.CopiedFromOrderN,form.PartnerN,form.CustomerUserN,result.Quote.IsTest,
            AcceptedOfferN = acceptance?.OfferN, AcceptanceEventN = acceptance?.EventN, CustomerAgreedAtUtc=now }, ct);
        // Only the first successful storefront submission consumes the staff member's cart.
        // Duplicate submissions return above, and failures roll this change back with the order.
        if(form.Storefront)await AccountCartStore.ClearAsync(db,order.CreatedByStaffId!,now,ct);
        await db.SaveChangesAsync(ct);
        if(inquiry!=null) {
            inquiry.OrderN=order.N;inquiry.Status=InquiryStatus.Converted;inquiry.UpdatedAtUtc=now;
            db.Add(new InquiryEvent { InquiryN=inquiry.N,ActorId=order.CreatedByStaffId,ActorName=await identity.Users.Where(u=>u.Id==order.CreatedByStaffId).Select(u=>(u.FirstName+" "+u.LastName).Trim()).SingleAsync(ct),
                AtUtc=now,Status=InquiryStatus.Converted,Action="Converted",Note=$"Order #{order.N}; Offer #{order.InquiryOfferN}; {form.Reason}" });
            await db.SaveChangesAsync(ct);
        }
        if(email!=null)
        {
            var plan = await OrderPaymentPlan.LoadAsync(db, order, ct);
            identity.EmailOutboxMessages.Add(outbox.Create(email,(result.Quote.IsTest?"[TEST] ":"")+"Algara / Алгара — #"+order.N,
                (result.Quote.IsTest?"Тестова куриерска цена. / Test courier quote. ":"")+"Поръчката е записана и очаква потвърждение. / Your order has been recorded and awaits confirmation." +
                LeadTimes.Read(order)?.EmailText(order) + plan?.EmailText(order) + OrderStatusEmail.PendingNotice(order, plan),
                site+"/Checkout/Access#"+ticket.GuestSecret,null,null,OrderStatusEmail.ViewOrder));
            await identity.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return order.N;
    }

    // Price and save the very same allocation. Accepted offers can contain
    // repeated standard rows and have no catalogue availability on the cart line.
    private async Task<List<OrderItem>> BuildGoodsRowsAsync(StaffOrderForm form)
    {
        var rows = new List<OrderItem>();
        var reservations = new StockReservationReader(db, clock);
        foreach (var (line, index) in form.Cart.Lines.Select((line, index) => (line, index)))
        {
            var agreed = form.InquiryN.HasValue ? form.AgreedLines[index] : null;
            var specification = form.Specifications.ElementAtOrDefault(index);
            var quantity = line.IndividualManufacture ? 0 : line.AvailableQuantity;
            if (agreed != null && !line.IndividualManufacture)
            {
                var stock = await reservations.ReadAsync(line.Entry.ProductN, line.Entry.VariantN);
                var free = stock.Free(line.Variant == null ? line.Product!.StockQuantity : line.Variant.StockQuantity);
                var reserved = rows.Where(i => i.ProductN == line.Entry.ProductN && i.VariantN == line.Entry.VariantN)
                    .Sum(i => i.ReservedQuantity);
                quantity = Math.Min(line.Entry.Quantity, Math.Max(0, free - reserved));
            }
            rows.Add(new OrderItem
            {
                ProductN = line.Entry.ProductN, VariantN = line.Entry.VariantN, Quantity = line.Entry.Quantity,
                UnitPrice = line.UnitPrice!.Value, ProductName = agreed?.Name ?? line.Name,
                VariantName = agreed?.VariantName ?? line.VariantName, Sku = agreed?.Sku ?? line.Sku,
                CatalogUnitPrice = agreed?.CatalogUnitPrice ?? (line.IndividualManufacture ? line.UnitPrice : null),
                ExecutionComment = agreed?.Comment ?? specification?.Comment?.Trim(),
                IndividualManufacture = line.IndividualManufacture, ReservedQuantity = quantity,
                RequiresManufacturing = quantity < line.Entry.Quantity
            });
        }
        return rows;
    }

    private async Task RegisterStaffOrderAsync(Order order, object details, CancellationToken ct)
    {
        order.ExpiresAtUtc = (await OrderAutomation.SettingsAsync(db, ct)).Deadline(order.CreatedAt);
        db.Orders.Add(order);
        await Payments.PaymentRules.InitializeAsync(db, order, ct);
        db.Set<OrderEvent>().Add(new OrderEvent
        {
            Order = order, Action = "StaffCreated", ActorId = order.CreatedByStaffId!,
            Status = OrderStatus.Pending, OccurredAtUtc = order.CreatedAt, Details = JsonSerializer.Serialize(details)
        });
    }
}
