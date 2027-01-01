using Algara.Web.Services.Email;
using System.Data;
using System.Security.Claims;
using Algara.Identity.Data;
using Algara.Identity.Authorization;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Data.SqlClient;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Warehouse;
using Algara.Web.Services.Payments;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Checkout;

public sealed class OrderLifecycleService(ShopDbContext db, TimeProvider clock, EmailOutboxFactory outbox,
    Microsoft.Extensions.Options.IOptions<StoreContactOptions>? contact = null, IWebHostEnvironment? environment = null)
{
    public string? StockError { get; private set; }

    public static bool Allows(OrderStatus from, OrderStatus to) => (from, to) switch
    {
        (OrderStatus.Pending, OrderStatus.Confirmed or OrderStatus.Cancelled) => true,
        (OrderStatus.Confirmed, OrderStatus.Shipped or OrderStatus.Delivered or OrderStatus.Cancelled) => true,
        (OrderStatus.Shipped, OrderStatus.Delivered) => true,
        _ => false
    };

    public static bool RechecksDeposit(Order order, OrderStatus target) =>
        order.Status == OrderStatus.Confirmed && order.DepositRecheckRequired &&
        target is OrderStatus.Shipped or OrderStatus.Delivered;

    public static bool WaitingForManufacture(Order order) => order.OrderItems.Any(item =>
        !item.IsService && item.IndividualManufacture && item.ReadyQuantity < item.Quantity);

    public static bool CanMarkReady(Order order, OrderItem? item, int quantity)
    {
        if (item is not { IsService: false, IndividualManufacture: true } || quantity < 0 || quantity > item.Quantity)
            return false;
        // Legacy imports could already be shipped without a readiness check.
        if (order.Status == OrderStatus.Shipped && order.SubmissionId == null)
            return quantity > item.ReadyQuantity;
        return order.Status == OrderStatus.Confirmed &&
            (string.IsNullOrEmpty(order.WaybillNumber) || quantity > item.ReadyQuantity);
    }

    public async Task<bool> ChangeAsync(int n, OrderStatus status, string? version, ClaimsPrincipal actor, CancellationToken ct, string? waybill = null, string? paymentException = null, DateOnly? deliveredOn = null)
    {
        StockError = null;
        try { return await ChangeCoreAsync(n, status, version, actor, ct, waybill, paymentException: paymentException, deliveredOn: deliveredOn); }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); return false; }
        catch (SqlException ex) when (ex.Number is 1205 or 1222 or 51004) { db.ChangeTracker.Clear(); return false; }
    }

    public async Task<bool> ReadyAsync(int n,int itemN,int quantity,string version,string? note,ClaimsPrincipal actor,CancellationToken ct)
    {
        try { return await ChangeCoreAsync(n,OrderStatus.Confirmed,version,actor,ct,null,itemN,quantity,note); }
        catch(DbUpdateException) { db.ChangeTracker.Clear();return false; }
        catch(SqlException ex) when(ex.Number is 1205 or 1222 or 51004) { db.ChangeTracker.Clear();return false; }
    }
    public async Task<bool> RequestBalanceAsync(int n, string version, long expected, ClaimsPrincipal actor, CancellationToken ct)
    {
        if (expected <= 0) return false;
        try { return await ChangeCoreAsync(n, OrderStatus.Confirmed, version, actor, ct, requestBalance: expected); }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); return false; }
        catch (SqlException ex) when (ex.Number is 1205 or 1222 or 51004) { db.ChangeTracker.Clear(); return false; }
    }

    private async Task<bool> NotifyBalanceAsync(IdentityDbContext identity, int n, string? version, long expected,
        ClaimsPrincipal actor, CancellationToken ct)
    {
        var access = new StaffAccessService(identity);
        foreach (var permission in new[] { PermissionCatalog.Orders.View, PermissionCatalog.Orders.ChangeStatus, PermissionCatalog.Payments.View })
            if (!await access.HasPermissionAsync(actor, permission, ct)) return false;
        var order = await db.Orders.Include(o => o.OrderItems).SingleOrDefaultAsync(o => o.N == n, ct);
        if (order == null || order.Status != OrderStatus.Confirmed || Convert.ToBase64String(order.RowVersion) != version ||
            WaitingForManufacture(order) || !EmailOutboxFactory.IsMailbox(order.ContactEmail)) return false;
        var plan = await OrderPaymentPlan.LoadAsync(db, order, ct);
        if (plan is not { WaitingForReadiness: true } || expected != plan.Remaining * 100m) return false;

        order.DeliverySnapshot = OrderPaymentPlan.MarkRequested(order.DeliverySnapshot!);
        if (order.DeliverySnapshot.Length > 4000) return false;
        var updated = await OrderPaymentPlan.LoadAsync(db, order, ct);
        if (updated?.Iban == null || updated.BankDue != plan.Remaining) return false;
        var now = clock.GetUtcNow().UtcDateTime;
        var actorId = actor.FindFirstValue(ClaimTypes.NameIdentifier)!;
        order.RecordUpdate(actorId, now);
        db.Add(new OrderEvent { OrderN = n, Action = "BalanceRequested", Status = order.Status,
            OccurredAtUtc = now, ActorId = actorId });
        identity.EmailOutboxMessages.Add(OrderStatusEmail.BalanceRequest(outbox, order, updated));
        return true;
    }

    internal async Task<ReceiptConfirmation> ConfirmReceiptAsync(int n, string version, ClaimsPrincipal actor,
        ReceiptConfirmationAttempt attempt, CancellationToken ct)
    {
        var confirmed = await ChangeCoreAsync(n, OrderStatus.Confirmed, version, actor, ct, receipt: attempt);
        return confirmed ? new(ReceiptConfirmationState.Confirmed) : attempt.Result;
    }

    private async Task<bool> ChangeCoreAsync(int n, OrderStatus status, string? version, ClaimsPrincipal actor, CancellationToken ct, string? waybill = null,int? readyItem=null,int readyQuantity=0,string? readyNote=null,string? paymentException=null,DateOnly? deliveredOn=null,long? requestBalance=null,
        ReceiptConfirmationAttempt? receipt = null)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await db.Database.ExecuteSqlRawAsync("""
            DECLARE @r int;
            EXEC @r=sys.sp_getapplock @Resource=N'Algara.AccessManagement',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
            IF @r<0 THROW 51004,'Order busy.',1;
            EXEC @r=sys.sp_getapplock @Resource=N'Algara.Warehouse',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
            IF @r<0 THROW 51004,'Warehouse busy.',1;
            EXEC @r=sys.sp_getapplock @Resource=N'Algara.PartnerCatalog',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
            IF @r<0 THROW 51004,'Partner catalog busy.',1;
            EXEC @r=sys.sp_getapplock @Resource=N'Algara:ProductCodes',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
            IF @r<0 THROW 51004,'Order busy.',1;
            """, ct);
        await using var identity = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>().UseSqlServer(db.Database.GetDbConnection()).Options);
        await identity.Database.UseTransactionAsync(tx.GetDbTransaction(), ct);
        db.ChangeTracker.Clear();
        var changed = requestBalance.HasValue
            ? await NotifyBalanceAsync(identity, n, version, requestBalance.Value, actor, ct)
            : await ApplyAsync(identity, false, n, status, version, actor, ct, waybill, readyItem, readyQuantity, readyNote, paymentException, deliveredOn, receipt);
        if (!changed) return false;
        await db.SaveChangesAsync(ct);
        await identity.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    // The receipt and ordinary status paths share the same authorization, terms,
    // notification and transition checks. The caller owns both contexts' transaction.
    internal async Task<bool> ApplyAsync(IdentityDbContext identity, bool issuingReceipt, int n, OrderStatus status,
        string? version, ClaimsPrincipal actor, CancellationToken ct, string? waybill = null, int? readyItem = null,
        int readyQuantity = 0, string? readyNote = null, string? paymentException = null, DateOnly? deliveredOn = null,
        ReceiptConfirmationAttempt? receipt = null)
    {
        if (receipt != null && !(await OrderAutomation.SettingsAsync(db, ct)).AutoConfirm)
            return receipt.Decline(ReceiptConfirmationState.Manual);
        var access = new StaffAccessService(identity);
        if (!await access.HasPermissionAsync(actor, PermissionCatalog.Orders.View, ct) ||
            !await access.HasPermissionAsync(actor, issuingReceipt
                ? PermissionCatalog.Sales.Handover : PermissionCatalog.Orders.ChangeStatus, ct))
            return receipt?.Decline(ReceiptConfirmationState.NoPermission) ?? false;
        var order = await db.Orders.Include(o => o.OrderItems).SingleOrDefaultAsync(o => o.N == n, ct);
        if (order == null || Convert.ToBase64String(order.RowVersion) != version) return false;
        if (receipt != null && (status != OrderStatus.Confirmed || order.Status != OrderStatus.Pending ||
            issuingReceipt || readyItem.HasValue || paymentException != null || waybill != null)) return false;
        var companyN = await WarehouseCutover.ActiveCompanyAsync(db, ct);
        var firstHandoff = order.Status == OrderStatus.Confirmed && status is OrderStatus.Shipped or OrderStatus.Delivered;
        var internalIssue = firstHandoff && companyN.HasValue &&
            await OrderDocumentModes.GetAsync(db, ct) == OrderDocumentMode.OrdersOnly;
        if (!ValidHandover(order.Status, status, companyN.HasValue, issuingReceipt, internalIssue)) return false;
        var actorId = actor.FindFirstValue(ClaimTypes.NameIdentifier)!;
        if(readyItem.HasValue) {
            var item=order.OrderItems.SingleOrDefault(i=>i.N==readyItem);
            if(item == null || !CanMarkReady(order, item, readyQuantity) || string.IsNullOrWhiteSpace(readyNote) || readyNote.Length>1000) return false;
            var previous = item.ReadyQuantity;
            var readyAt = clock.GetUtcNow().UtcDateTime;
            item.ReadyQuantity = readyQuantity;
            if (previous != readyQuantity) order.RecordUpdate(actorId, readyAt);
            db.Add(new OrderEvent { OrderN=n,Action="ManufactureReady",ActorId=actorId,Status=order.Status,OccurredAtUtc=readyAt,
                Details=System.Text.Json.JsonSerializer.Serialize(new { ItemN=item.N,Previous=previous,Ready=readyQuantity,Note=readyNote }) });
            return true;
        }
        waybill = string.IsNullOrWhiteSpace(waybill) ? null : waybill.Trim();
        if (waybill != null && (waybill.Length > 100 || waybill.Any(char.IsControl))) return false;
        var trackingOnly = order.Status == status && status is OrderStatus.Confirmed or OrderStatus.Shipped;
        if (!trackingOnly && !Allows(order.Status, status)) return false;
        if (waybill != null && waybill != order.WaybillNumber && status is not (OrderStatus.Confirmed or OrderStatus.Shipped)) return false;
        if (trackingOnly && (waybill == null || waybill == order.WaybillNumber)) return true;
        if (!trackingOnly && status is OrderStatus.Shipped or OrderStatus.Delivered && WaitingForManufacture(order)) return false;
        if (waybill != null) order.WaybillNumber = waybill;
        var now = clock.GetUtcNow().UtcDateTime;
        var paid=await db.OrderPayments.Where(p=>p.OrderN==n).SumAsync(p=>(decimal?)p.Amount,ct)??0m;
        if (receipt != null)
        {
            if (order.ExpiresAtUtc <= now)
                await db.Entry(order).Collection(o => o.Payments).LoadAsync(ct);
            if (!await receipt.EligibleAsync(db, order, paid, ct)) return false;
        }
        if (order.Status == OrderStatus.Pending && order.ExpiresAtUtc <= now && paid<=0) return false;
        var recheckDeposit = !trackingOnly && RechecksDeposit(order, status);
        var bankBeforeDispatch = !trackingOnly && status == OrderStatus.Shipped &&
            CheckoutPayment.Bank(CheckoutPayment.Choice(order)) && paid < order.AmountDue;
        if (bankBeforeDispatch || recheckDeposit && paid < Algara.Web.Services.Payments.PaymentRules.Deposit(order, order.DepositExempt == true))
        {
            if (string.IsNullOrWhiteSpace(paymentException) || paymentException.Length > 1000 ||
                !await access.HasPermissionAsync(actor, PermissionCatalog.Payments.Override, ct)) return false;
            db.Add(new OrderEvent { OrderN = n, Action = "PaymentException", Status = status,
                ActorId = actorId, OccurredAtUtc = now,
                Details = System.Text.Json.JsonSerializer.Serialize(new { Reason = paymentException.Trim(), Stage = bankBeforeDispatch ? "BankTransferDispatch" : "RevisedOrderDispatchDeposit" }) });
        }
        if(!trackingOnly && status is OrderStatus.Confirmed or OrderStatus.Delivered)
        {
            if(order.DepositPercent==null) await Algara.Web.Services.Payments.PaymentRules.InitializeAsync(db,order,ct);
            if(status==OrderStatus.Confirmed || !order.DeferredPaymentDays.HasValue) {
                var partner=await Algara.Web.Services.Payments.PaymentRules.PartnerAsync(db,order,ct);
                order.DepositExempt=partner?.DepositExempt??false;
                order.DeferredPaymentDays=partner?.DeferredPaymentDays??0;
                db.Add(new OrderEvent{OrderN=n,Action="PaymentTermsConfirmed",Status=status,ActorId=actorId,OccurredAtUtc=now,Details=System.Text.Json.JsonSerializer.Serialize(new { PartnerN=partner?.N,PartnerCode=partner?.Code,PartnerName=partner?.SiteName,order.DepositPercent,order.DepositRequired,order.DepositExempt,order.DeferredPaymentDays })});
            }
            var insufficient=status==OrderStatus.Confirmed
                ? paid < (CheckoutPayment.Choice(order) == CheckoutPayment.Transfer ? order.AmountDue :
                    Algara.Web.Services.Payments.PaymentRules.Deposit(order,order.DepositExempt==true))
                : paid < order.AmountDue && (CheckoutPayment.Bank(CheckoutPayment.Choice(order)) || order.DeferredPaymentDays.GetValueOrDefault()==0);
            if(insufficient) {
                if(string.IsNullOrWhiteSpace(paymentException) || paymentException.Length>1000 || !await access.HasPermissionAsync(actor,PermissionCatalog.Payments.Override,ct)) return false;
                db.Add(new OrderEvent{OrderN=n,Action="PaymentException",Status=status,ActorId=actorId,OccurredAtUtc=now,Details=System.Text.Json.JsonSerializer.Serialize(new { Reason=paymentException.Trim(),Stage=status.ToString() })});
            }
            if(status==OrderStatus.Delivered) {
                var today=Algara.Web.Services.Payments.PaymentRules.Today(clock);
                if(!deliveredOn.HasValue || deliveredOn>today || deliveredOn<OrderTime.Day(order.CreatedAt)) return false;
                order.DeliveredOn=deliveredOn;
                order.PaymentDueOn=deliveredOn.Value.AddDays(order.DeferredPaymentDays.GetValueOrDefault());
            }
        }
        if (!companyN.HasValue && !trackingOnly && (firstHandoff || status is OrderStatus.Confirmed or OrderStatus.Cancelled) &&
            !await CatalogueOrderStock.ApplyAsync(db, order, status, now, ct))
            return receipt?.Decline(ReceiptConfirmationState.StockUnavailable) ?? false;
        db.Set<OrderEvent>().Add(new OrderEvent
        {
            OrderN = order.N, Action = trackingOnly ? "WaybillUpdated" : "StatusChanged", ActorId = actorId,
            Status = status, OccurredAtUtc = now,
            Details = receipt == null ? null : System.Text.Json.JsonSerializer.Serialize(new { AutoConfirmed = true, receipt.PaymentN })
        });
        order.Status = status;
        if (companyN.HasValue && !trackingOnly && status == OrderStatus.Confirmed &&
            !await WarehouseReservations.AllocateAsync(db, companyN.Value, order, true, actorId, now, ct))
            return receipt?.Decline(ReceiptConfirmationState.StockUnavailable) ?? false;
        if (internalIssue)
        {
            var actorName = await identity.Users.Where(u => u.Id == actorId).Select(u => u.DisplayName).SingleAsync(ct);
            try { await OrderIssueService.WithdrawAsync(db, order, actorId, actorName, now, ct); }
            catch (OrderIssueException e) { StockError = e.Message; db.ChangeTracker.Clear(); return false; }
        }
        else if (firstHandoff || status == OrderStatus.Cancelled)
            await WarehouseReservations.ReleaseOrderAsync(db, order, actorId, now, ct);
        if (status == OrderStatus.Cancelled)
            await Scheduling.OrderVisitChanges.ReconcileAsync(db, order, actorId, now, null, ct);
        if (recheckDeposit || status == OrderStatus.Cancelled) order.DepositRecheckRequired = false;
        order.RecordUpdate(actorId, now);
        var splitRequested = false;
        if (!trackingOnly && status == OrderStatus.Confirmed)
        {
            order.ConfirmedAtUtc = now;
            await new LeadTimes(db).CaptureAsync(order, ct);
            splitRequested = await OrderSplitRequests.ReconcileAsync(db, order, actorId, now, ct);
        }
        var instructions = !trackingOnly && status is OrderStatus.Confirmed or OrderStatus.Shipped
            ? await OrderPaymentPlan.LoadAsync(db, order, ct) : null;
        var images = !trackingOnly && status == OrderStatus.Confirmed && EmailOutboxFactory.IsMailbox(order.ContactEmail)
            ? await ConfirmationThumbnails.LoadAsync(db, order, environment, ct) : null;
        var returnTariff = !trackingOnly && status == OrderStatus.Confirmed && EmailOutboxFactory.IsMailbox(order.ContactEmail)
            ? await ConfirmationTerms.LoadTariffAsync(identity, order, ct) : null;
        var message = trackingOnly ? null : OrderStatusEmail.Create(outbox, order, payment: instructions,
            splitRequested: splitRequested, paid: paid, contact: contact?.Value, images: images, returnTariff: returnTariff);
        if (message != null) identity.EmailOutboxMessages.Add(message);
        return true;
    }

    public static bool ValidHandover(OrderStatus from, OrderStatus to, bool warehouseActive, bool issuingReceipt, bool ordersOnly = false) =>
        issuingReceipt == (warehouseActive && !ordersOnly && from == OrderStatus.Confirmed && to is OrderStatus.Shipped or OrderStatus.Delivered);
}
