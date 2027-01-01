using System.Data;
using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Security.Cryptography;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Identity.Services;
using Algara.Web.Services.Cart;
using Algara.Web.Services.Email;
using Algara.Web.Services.Shipping;
using Algara.Web.ViewModels;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Algara.Web.Services.Checkout;

public sealed record CheckoutResult(Order? Order = null, string? GuestSecret = null, string? ErrorKey = null)
{
    public override string ToString() => $"CheckoutResult: {Order?.N}, {ErrorKey}";
}

public sealed partial class CheckoutService(ShopDbContext db, CartService cart, DeliveryQuoteService delivery,
    CheckoutTokens tokens, EmailDeliveryReadiness readiness, EmailOutboxFactory outbox, TimeProvider clock)
{
    public static string Owner(ClaimsPrincipal actor) => actor.Identity?.IsAuthenticated == true ? actor.FindFirstValue(ClaimTypes.NameIdentifier) ?? "invalid" : "guest";

    // Bind the form at first render. A fresh delivery quote must not refresh old acceptance.
    internal static string SubmissionOwner(ClaimsPrincipal actor) => $"checkout:{PolicyVersions.Checkout}:{Owner(actor)}";

    public async Task<CheckoutResult> SubmitAsync(CheckoutForm form, ClaimsPrincipal actor, CancellationToken ct)
    {
        try { return await SubmitCoreAsync(form, actor, ct); }
        finally { form.Password = form.ConfirmPassword = null; }
    }

    private async Task<CheckoutResult> SubmitCoreAsync(CheckoutForm form, ClaimsPrincipal actor, CancellationToken ct)
    {
        var ticket = tokens.Read(form.SubmissionToken, SubmissionOwner(actor));
        if (ticket == null) return new(ErrorKey: "Expired");
        if (!CheckoutPayment.Supported(form.Payment)) return new(ErrorKey: "InvalidDetails");
        if (!Validator.TryValidateObject(form, new ValidationContext(form), null, true) || !form.TermsAccepted || AccountEmailRules.NormalizeEmail(form.Email) == null ||
            string.IsNullOrWhiteSpace(form.FirstName) || string.IsNullOrWhiteSpace(form.LastName) || string.IsNullOrWhiteSpace(form.Phone) ||
            (form.InvoiceRequested && string.IsNullOrWhiteSpace(form.InvoiceDetails))) return new(ErrorKey: "InvalidDetails");
        if (form.Method == DeliveryMethod.OwnTransport && (string.IsNullOrWhiteSpace(form.Address) || form.Address.Any(char.IsControl)))
            return new(ErrorKey: "InvalidDetails");
        if (form.CreateAccount && (Owner(actor) != "guest" || !AccountEmailRules.ValidPassword(form.Password) || form.Password != form.ConfirmPassword))
            return new(ErrorKey: "InvalidPassword");
        var accepted = await db.Orders.AsNoTracking().Include(o => o.OrderItems).SingleOrDefaultAsync(o => o.SubmissionId == ticket.Id, ct);
        if (accepted != null) return new(accepted, ticket.GuestSecret);
        var site = await readiness.GetPublicSiteUrlAsync(ct);
        if (site == null) return new(ErrorKey: "EmailUnavailable");
        var preview = await cart.GetAsync();
        var result = await PreviewAsync(preview, form, actor, true, ct);
        if (result.Quote == null || result.Fingerprint is not { } fingerprint) return new(ErrorKey: result.ErrorKey);
        if (result.Quote.IsTest && !delivery.AllowsTestQuotes) return new(ErrorKey: "TestNotOrder");
        if (!tokens.Matches(form.QuoteToken, ticket, fingerprint)) return new(ErrorKey: "Changed");
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await db.Database.ExecuteSqlRawAsync("""
                DECLARE @r int;
                EXEC @r=sys.sp_getapplock @Resource=N'Algara.AccessManagement',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
                IF @r<0 THROW 51004,'Checkout busy.',1;
                EXEC @r=sys.sp_getapplock @Resource=N'Algara:ProductCodes',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
                IF @r<0 THROW 51004,'Checkout busy.',1;
                """, ct);
            db.ChangeTracker.Clear();
            var existing = await db.Orders.Include(o => o.OrderItems).SingleOrDefaultAsync(o => o.SubmissionId == ticket.Id, ct);
            if (existing != null) return new(existing, ticket.GuestSecret);
            await using var identity = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>().UseSqlServer(db.Database.GetDbConnection()).Options);
            await identity.Database.UseTransactionAsync(tx.GetDbTransaction(), ct);
            var tariffId = await PolicyVersions.CurrentTariffIdAsync(identity, ct);
            if (ticket.ReturnTariffId != tariffId) return new(ErrorKey: "TermsChanged");
            int? userN = null;
            Partner? partner = null;
            if (Owner(actor) != "guest")
            {
                var user = await StaffAccessService.FindAuthenticatedUserAsync(identity, actor, ct);
                if (user == null) return new(ErrorKey: "Expired");
                userN = user.N;
                var memberships = CustomerOrderAccess.SiteMemberships(db).Where(link => link.UserN == user.N);
                if (form.SiteN is int selectedSite)
                    memberships = memberships.Where(link => link.PartnerN == selectedSite);
                var links = await CustomerOrderAccess.IsStaffAsync(identity, user.N, ct) ? [] :
                    await memberships.AsNoTracking().Include(link => link.Partner).ThenInclude(p => p.Company).Take(2).ToListAsync(ct);
                if (links.Count == 1)
                    partner = links[0].Partner;
                else if (links.Count > 1 || form.SiteN.HasValue)
                    return new(ErrorKey: "SelectCompanySite");
            }
            else if (form.SiteN.HasValue) return new(ErrorKey: "SelectCompanySite");
            var snapshot = await cart.GetAsync();
            // Recheck all quote inputs inside the inventory transaction, without network waits under locks.
            if (!snapshot.CanQuote || snapshot.Lines.Any(l => l.IndividualManufacture)) return new(ErrorKey: "Changed");
            var policy = (await CheckoutPayment.PolicyAsync(db, snapshot, form.Method, partner, ct))
                .ForTotal(result.Quote.Total);
            if (policy.CashError(form.Payment) is { } cashError) return new(ErrorKey: cashError);
            var estimate = await new LeadTimes(db).EstimateAsync(snapshot, form.Method, ct);
            // This preference doesn't change pricing. Check eligibility against the
            // same quantities that must match the signed quote at submission.
            if (form.RequestSplit && !estimate.CanSplit) return new(ErrorKey: "Changed");
            if (policy != result.Policy || fingerprint != CheckoutTokens.Fingerprint(snapshot, form, result.Quote,
                System.Text.Json.JsonSerializer.Serialize(new { policy, estimate }))) return new(ErrorKey: "Changed");
            if (form.CreateAccount)
            {
                var account = await new AccountEmailService(db, outbox, readiness, clock).RegisterCheckoutAsync(identity,
                    new RegistrationData { Email = form.Email, Password = form.Password!, FirstName = form.FirstName, LastName = form.LastName,
                        PhoneNumber = form.Phone, TermsAccepted = true, ReturnTariffId = tariffId }, site, ct);
                if (account == null) return new(ErrorKey: "AccountExists");
                userN = account.N;
            }
            AccountEmailRules.TryParse(ticket.GuestSecret, out _, out var secret);
            var now = clock.GetUtcNow().UtcDateTime;
            var actorId = Owner(actor);
            var order = new Order
            {
                CreateById = actorId, UserN = userN, PartnerN = partner?.N,
                PartnerSnapshot = partner == null ? null : OrderPartnerSnapshot.Create(partner),
                SubmissionId = ticket.Id, GuestTokenHash = Convert.ToHexString(SHA256.HashData(secret)),
                ContactName = form.FirstName.Trim() + " " + form.LastName.Trim(), ContactEmail = AccountEmailRules.NormalizeEmail(form.Email), ContactPhone = form.Phone.Trim(),
                Comment = form.Comment?.Trim(), InvoiceDetails = form.InvoiceRequested ? form.InvoiceDetails?.Trim() : null,
                CreatedAt = now, ExpiresAtUtc = (await OrderAutomation.SettingsAsync(db, ct)).Deadline(now), TermsAcceptedAtUtc = now,
                DeliveryAmount = result.Quote.DeliveryAmount, TotalAmount = result.Quote.Total,
                DeliverySnapshot = DeliverySnapshotJson.Serialize(new
                {
                    form.Method, Currency = "EUR", form.Payment, PaymentPlan = "v1", MerchantN = policy.MerchantN,
                    TermsPolicyVersion = PolicyVersions.TermsFor(tariffId), PrivacyPolicyVersion = PolicyVersions.Privacy,
                    SettlementCode = form.Method == DeliveryMethod.Pickup ? null : form.SettlementCode,
                    City = result.Quote.SettlementName,
                    PostalCode = form.Method == DeliveryMethod.Pickup || DeliveryQuoteService.IsOffice(form.Method) ? null : form.PostalCode?.Trim(),
                    Address = form.Method == DeliveryMethod.Pickup || DeliveryQuoteService.IsOffice(form.Method) ? null : form.Address?.Trim(),
                    AddressDetails = form.Method == DeliveryMethod.Pickup || DeliveryQuoteService.IsOffice(form.Method) ? null : form.AddressDetails?.Trim(),
                    result.Quote.Office, result.Quote.RecipientPaysShipping, result.Quote.IsTest
                })
            };
            foreach (var line in snapshot.Lines)
            {
                var stock = await new StockReservationReader(db, clock).ReadAsync(line.Entry.ProductN, line.Entry.VariantN);
                var quantity = Math.Min(line.Entry.Quantity, stock.Free(line.Variant == null ? line.Product!.StockQuantity : line.Variant.StockQuantity));
                if (line.Entry.Quantity - quantity != line.ManufactureQuantity) return new(ErrorKey: "Changed");
                order.OrderItems.Add(new OrderItem { ProductN = line.Entry.ProductN, VariantN = line.Entry.VariantN, Quantity = line.Entry.Quantity,
                    UnitPrice = line.UnitPrice!.Value, ProductName = line.Name, VariantName = line.VariantName, Sku = line.Sku,
                    ReservedQuantity = quantity, RequiresManufacturing = quantity < line.Entry.Quantity });
            }
            if(form.Method!=DeliveryMethod.Pickup)
            {
                var registry=await OrderServiceLines.LoadRegistryAsync(db,ct);
                order.OrderItems.Add(OrderServiceLines.Create(registry,ServiceProductRoles.Delivery,null,result.Quote.DeliveryAmount));
            }
            await Algara.Web.Services.Payments.PaymentRules.InitializeAsync(db,order,ct);
            if (order.DepositRequired != policy.Required || order.DepositPercent != policy.Percent ||
                order.DeliverySnapshot.Length > 4000) return new(ErrorKey: "Changed");
            order.TimingSnapshot = System.Text.Json.JsonSerializer.Serialize(estimate);
            db.Orders.Add(order);
            db.Set<OrderEvent>().Add(new OrderEvent { Order = order, Action = "Submitted", ActorId = actorId, Status = OrderStatus.Pending, OccurredAtUtc = now });
            if (form.RequestSplit)
                db.Set<OrderEvent>().Add(new OrderEvent
                {
                    Order = order, Action = OrderSplitRequests.Requested, ActorId = actorId,
                    Status = OrderStatus.Pending, OccurredAtUtc = now
                });
            await db.SaveChangesAsync(ct);
            var plan = await OrderPaymentPlan.LoadAsync(db, order, ct);
            identity.EmailOutboxMessages.Add(outbox.Create(order.ContactEmail!, (result.Quote.IsTest ? "[TEST] " : "") + "Algara / Алгара — #" + order.N,
                (result.Quote.IsTest ? "Тестова доставка с Еконт. / Econt test delivery. " : "") +
                "Поръчката е получена и очаква потвърждение. / Your order was received and awaits confirmation." +
                estimate.EmailText(order, form.RequestSplit) + plan?.EmailText(order) + OrderStatusEmail.PendingNotice(order, plan),
                site + "/Checkout/Access#" + ticket.GuestSecret, null, null, OrderStatusEmail.ViewOrder));
            await identity.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return new(order, ticket.GuestSecret);
        }
        catch (ServiceProductConfigurationException) { db.ChangeTracker.Clear(); return new(ErrorKey: "ServiceUnavailable"); }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); return new(ErrorKey: "Retry"); }
        catch (SqlException ex) when (ex.Number is 1205 or 1222 or 51004) { db.ChangeTracker.Clear(); return new(ErrorKey: "Retry"); }
        finally { form.Password = form.ConfirmPassword = null; }
    }
}
