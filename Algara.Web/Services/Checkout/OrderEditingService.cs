using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Data.Repositories;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.Services.Cart;
using Algara.Web.Services.Warehouse;
using Algara.Web.Services.Email;
using Algara.Web.Services.Inquiries;
using Algara.Web.Services.Payments;
using Algara.Web.Services.Shipping;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Algara.Web.Services.Checkout;

public sealed class OrderEditingService(ShopDbContext db, DeliveryQuoteService delivery,
    IDataProtectionProvider protection, TimeProvider clock, IHostEnvironment? environment = null)
{
    private readonly IDataProtector protector = protection.CreateProtector("Algara.OrderEditing.v1");
    private static readonly JsonSerializerOptions JsonOptions = new() { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };
    private sealed record Ticket(string Fingerprint, DateTimeOffset Expires);
    private sealed record Candidate(OrderEditLine Input, OrderItem Target, Product Product, ProductVariant? Variant, int Index);
    private sealed record StockChange(Product Product, ProductVariant? Variant, int? Stock);

    public static bool CanEdit(Order order) => order.Status is OrderStatus.Pending or OrderStatus.Confirmed;
    public static string MoneyText(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);
    public static bool TryAmount(string? input, bool zero, out decimal value) =>
        PaymentService.Parse(input, out value) && AgreedOffer.Money(value, zero);

    public static OrderEditForm FromOrder(Order order) => new()
    {
        Details = OrderEditDetails.FromOrder(order),
        Order = order, Version = Convert.ToBase64String(order.RowVersion), DeliveryAmount = MoneyText(order.DeliveryAmount),
        Lines = order.OrderItems.Where(i => !OrderServiceLines.IsDelivery(i)).OrderBy(i => i.IsService).ThenBy(i => i.N)
            .Select(i => new OrderEditLine { ItemN = i.N, ProductN = i.ProductN, VariantN = i.VariantN, Quantity = i.Quantity,
                Name = i.ProductName ?? "", VariantLabel = string.Join(" / ", new[] { i.VariantName, i.Sku }.Where(s => !string.IsNullOrWhiteSpace(s))),
                UnitPrice = MoneyText(i.UnitPrice), IsService = i.IsService, ServiceRole = i.ServiceRole,
                Comment = i.ExecutionComment, IndividualManufacture = i.IndividualManufacture }).ToList()
    };

    // Quantity additions have not been manufactured yet. Changing the specification invalidates prior readiness.
    public static int RetainedReady(OrderItem? existing, int quantity, string? comment) =>
        existing?.IndividualManufacture == true && string.Equals(existing.ExecutionComment?.Trim() ?? "", comment?.Trim() ?? "", StringComparison.Ordinal)
            ? Math.Min(existing.ReadyQuantity, quantity) : 0;

    public async Task<IReadOnlyList<OrderEditError>> RunAsync(int n, OrderEditForm form, ClaimsPrincipal actor, bool submit, CancellationToken ct)
    {
        form.PreviewTotal = null;
        try { return await RunCoreAsync(n, form, actor, submit, ct); }
        catch (ServiceProductConfigurationException) { db.ChangeTracker.Clear(); form.PreviewToken = null; return [new("", "ServiceConfiguration")]; }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); form.PreviewToken = null; return [new("", "Changed")]; }
        catch (SqlException ex) when (ex.Number is 1205 or 1222 or 51004)
        { db.ChangeTracker.Clear(); form.PreviewToken = null; return [new("", "Busy")]; }
    }

    private async Task<IReadOnlyList<OrderEditError>> RunCoreAsync(int n, OrderEditForm form, ClaimsPrincipal actor, bool submit, CancellationToken ct)
    {
        List<OrderEditError> errors = [];
        IReadOnlyList<OrderEditError> Fail(string key, string field = "") { form.PreviewToken = null; return [new(field, key)]; }
        if (form.Lines == null || form.Lines.Count is < 1 or > 50) return Fail("LineLimit", nameof(form.Lines));
        if (string.IsNullOrWhiteSpace(form.Reason) || form.Reason.Length > 1000 || form.Reason.Any(c => char.IsControl(c) && c is not ('\r' or '\n')))
            return Fail("ReasonRequired", nameof(form.Reason));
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
        if (!await access.HasPermissionAsync(actor, PermissionCatalog.Orders.View, ct) ||
            !await access.HasPermissionAsync(actor, PermissionCatalog.Orders.Edit, ct)) return Fail("NoPermission");
        db.ChangeTracker.Clear();
        var order = await db.Orders.Include(o => o.OrderItems).SingleOrDefaultAsync(o => o.N == n, ct);
        if (order == null || Convert.ToBase64String(order.RowVersion) != form.Version) return Fail("Changed");
        form.Order = order;
        if (!CanEdit(order)) return Fail("NotEditable");
        if (!string.IsNullOrEmpty(order.WaybillNumber)) return Fail("WaybillExists");
        if (!ValidDetails(form.Details, order)) return Fail("InvalidContact");
        var now = clock.GetUtcNow().UtcDateTime;
        var paid = await db.OrderPayments.Where(p => p.OrderN == n).SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;
        if (order.Status == OrderStatus.Pending && order.ExpiresAtUtc <= now && paid <= 0m) return Fail("Expired");
        var registry = await OrderServiceLines.LoadRegistryAsync(db, ct);
        var originals = order.OrderItems.ToDictionary(i => i.N);
        var seen = new HashSet<int>();
        var candidates = new List<Candidate>();
        var products = new Dictionary<int, Product?>();
        var repo = new ProductRepository(db);
        for (var index = 0; index < form.Lines.Count; index++)
        {
            var input = form.Lines[index];
            string Field(string property) => $"Lines[{index}].{property}";
            OrderItem? old = null;
            if (input.ItemN.HasValue && (!seen.Add(input.ItemN.Value) || !originals.TryGetValue(input.ItemN.Value, out old) || OrderServiceLines.IsDelivery(old)))
            { errors.Add(new(Field(nameof(input.Name)), "InvalidLine")); continue; }
            if (old != null && (input.ProductN != old.ProductN || input.VariantN != old.VariantN || input.IsService != old.IsService || input.ServiceRole != old.ServiceRole))
            { errors.Add(new(Field(nameof(input.Name)), "InvalidLine")); continue; }
            if (!TryAmount(input.UnitPrice, input.IsService, out var price)) errors.Add(new(Field(nameof(input.UnitPrice)), "InvalidAmount"));
            if (input.Quantity is < 1 or > CartService.MaxQuantity || input.IsService && input.Quantity != 1)
                errors.Add(new(Field(nameof(input.Quantity)), "InvalidQuantity"));
            if (input.Comment?.Length > 6000) errors.Add(new(Field(nameof(input.Comment)), "InvalidComment"));
            if (input.IsService)
            {
                if (input.ServiceRole is not (ServiceProductRoles.Assembly or ServiceProductRoles.Additional))
                { errors.Add(new(Field(nameof(input.Name)), "InvalidLine")); continue; }
                if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 100 || input.Name.Any(char.IsControl))
                { errors.Add(new(Field(nameof(input.Name)), "ServiceNameRequired")); continue; }
                Product? serviceProduct;
                if (old == null)
                {
                    if (!registry.TryGetValue(input.ServiceRole, out serviceProduct) || input.ProductN != serviceProduct.N)
                    { errors.Add(new(Field(nameof(input.Name)), "ServiceConfiguration")); continue; }
                }
                else serviceProduct = await db.Products.SingleOrDefaultAsync(p => p.N == old.ProductN && p.IsService, ct);
                if (serviceProduct == null) { errors.Add(new(Field(nameof(input.Name)), "InvalidLine")); continue; }
                candidates.Add(new(input, new OrderItem { N = old?.N ?? 0, ProductN = serviceProduct.N, Quantity = 1,
                    IsService = true, ServiceRole = input.ServiceRole, ProductName = input.Name.Trim(), Sku = old?.Sku ?? serviceProduct.Sku,
                    CatalogUnitPrice = old?.CatalogUnitPrice ?? serviceProduct.Price, UnitPrice = price, ExecutionComment = input.Comment?.Trim() }, serviceProduct, null, index));
                continue;
            }
            if (!products.TryGetValue(input.ProductN, out var product)) products[input.ProductN] = product = await repo.GetByNAsync(input.ProductN);
            var selected = InquiryOfferBuilder.Selection(product, input.VariantN, input.Quantity, clock.GetLocalNow().DateTime);
            if (selected == null && input.IndividualManufacture && old?.IndividualManufacture != true)
            { errors.Add(new(Field(nameof(input.Name)), "UnavailableProduct")); continue; }
            // A catalogue change must not invalidate previously agreed quantities.
            if (product?.OrderMode == ProductOrderMode.InquiryOnly && (old == null || input.Quantity > old.Quantity))
            { errors.Add(new(Field(nameof(input.Quantity)), "InquiryRequired")); continue; }
            // Existing agreements survive catalog deactivation. Adding units still requires a currently selectable product.
            if (selected == null && old != null && input.Quantity <= old.Quantity && product?.IsService == false &&
                (!old.VariantN.HasValue || product.Variants.Any(v => v.N == old.VariantN && v.ProductN == old.ProductN)))
                selected = new AgreedOfferLine { ProductN = old.ProductN, VariantN = old.VariantN, Quantity = input.Quantity,
                    Name = old.ProductName, VariantName = old.VariantName, Sku = old.Sku, UnitPrice = old.UnitPrice,
                    CatalogUnitPrice = old.CatalogUnitPrice ?? old.UnitPrice, IndividualManufacture = old.IndividualManufacture };
            if (product?.IsService != false || selected == null)
            { errors.Add(new(Field(nameof(input.Name)), "UnavailableProduct")); continue; }
            var variant = input.VariantN.HasValue ? product.Variants.Single(v => v.N == input.VariantN) : null;
            // A saved build keeps its independent readiness and may never turn into warehouse stock.
            var custom = input.IndividualManufacture || (old?.IndividualManufacture ?? selected.IndividualManufacture);
            var comment = input.Comment?.Trim();
            if (custom && string.IsNullOrWhiteSpace(comment)) errors.Add(new(Field(nameof(input.Comment)), "SpecificationRequired"));
            input.Name = old?.ProductName ?? selected.Name ?? product.Name;
            input.VariantLabel = string.Join(" / ", new[] { old?.VariantName ?? selected.VariantName, old?.Sku ?? selected.Sku }.Where(s => !string.IsNullOrWhiteSpace(s)));
            input.IndividualManufacture = custom;
            candidates.Add(new(input, new OrderItem { N = old?.N ?? 0, ProductN = product.N, VariantN = input.VariantN,
                Quantity = input.Quantity, ProductName = input.Name, VariantName = old?.VariantName ?? selected.VariantName, Sku = old?.Sku ?? selected.Sku,
                CatalogUnitPrice = old?.CatalogUnitPrice ?? selected.CatalogUnitPrice, UnitPrice = price, IndividualManufacture = custom,
                ExecutionComment = comment, ReadyQuantity = RetainedReady(old, input.Quantity, comment) }, product, variant, index));
        }
        if (form.Lines.Count(l => !l.IsService) is < 1 or > 30 || form.Lines.Count(l => l.IsService) > 20) errors.Add(new(nameof(form.Lines), "LineLimit"));
        if (errors.Count > 0) { form.PreviewToken = null; return errors; }
        if (!await WarehouseReservations.CanEditAsync(db, order, candidates.Select(c => c.Target), ct))
            return Fail("WarehouseReservation");
        var companyN = await WarehouseCutover.ActiveCompanyAsync(db, ct);
        var stockChanges = companyN.HasValue
            ? await AllocateWarehouseAsync(companyN.Value, order, candidates, errors, now, ct)
            : await AllocateStockAsync(order, candidates, errors, now, ct);
        if (errors.Count > 0) { form.PreviewToken = null; return errors; }
        var cart = new CartSnapshot { Lines = candidates.Where(c => !c.Target.IsService).Select(c => new CartLine
        { Entry = new(c.Target.ProductN, c.Target.VariantN, c.Target.Quantity), Product = c.Product, Variant = c.Variant,
            UnitPrice = c.Target.UnitPrice, IndividualManufacture = c.Target.IndividualManufacture }).ToList() };
        var destination = form.Details.Destination;
        var changed = DestinationChanged(OrderSplitService.ReadDestination(order.DeliverySnapshot), destination);
        if (changed && destination.Method == DeliveryMethod.OwnTransport &&
            (string.IsNullOrWhiteSpace(destination.Address) || destination.Address.Any(char.IsControl)))
            return Fail("AddressRequired", "Details.Destination.Address");
        decimal deliveryAmount = 0;
        if (!changed && DeliveryQuoteService.Provider(destination.Method) == null && !TryAmount(form.DeliveryAmount, true, out deliveryAmount))
            return Fail("InvalidAmount", nameof(form.DeliveryAmount));
        if (destination.Method == DeliveryMethod.Pickup)
        {
            if (!changed && deliveryAmount != 0) return Fail("PickupZero", nameof(form.DeliveryAmount));
            deliveryAmount = 0;
            form.DeliveryAmount = MoneyText(0);
        }
        DeliveryQuote? quote = null;
        if (changed || DeliveryQuoteService.Provider(destination.Method).HasValue)
        {
            if (DeliveryQuoteService.IsOffice(destination.Method) && string.IsNullOrWhiteSpace(destination.OfficeCode))
            {
                var offices = await delivery.OfficesAsync(cart, destination.Method, destination.City, ct, destination.SettlementCode);
                destination.TransportFallbackToken = null;
                if (!offices.Success) return Fail("DeliveryUnavailable", "Details.Destination.OfficeCode");
                destination.Offices = offices.Offices;
                return Fail("ChooseOffice", "Details.Destination.OfficeCode");
            }
            var manufacture = PaymentRules.RequiresManufacture(candidates.Select(c => c.Target));
            var exempt = order.DepositExempt ?? (manufacture && DeliveryQuoteService.Provider(destination.Method).HasValue &&
                (await PaymentRules.PartnerAsync(db, order, ct))?.DepositExempt == true);
            var payment = CheckoutPayment.RevisedCourier(order, paid,
                candidates.Where(c => c.Target.IsService).Sum(c => c.Target.Quantity * c.Target.UnitPrice),
                manufacture, exempt);
            var quoted = await delivery.CalculateAsync(cart, destination.Method, destination.City, destination.PostalCode, destination.Address, destination.OfficeCode,
                ct, payment, destination.SettlementCode, destination.TransportFallbackToken);
            if (destination.Method != DeliveryMethod.OwnTransport || quoted.ErrorKey == "OwnTransportNotAllowed")
                destination.TransportFallbackToken = quoted.TransportFallbackToken;
            if (quoted.ErrorKey == "CashOnDeliveryLimit") return Fail("CashPaymentLimit");
            if (quoted.Quote == null) return Fail("DeliveryUnavailable", nameof(form.DeliveryAmount));
            quote = quoted.Quote;
            if (quote.IsTest && !OrderSplitService.AllowsSandbox(environment?.EnvironmentName)) return Fail("TestDeliveryUnavailable");
            deliveryAmount = quote.DeliveryAmount;
            form.DeliveryAmount = MoneyText(deliveryAmount);
        }
        else if (destination.Method != DeliveryMethod.Pickup && destination.Method != DeliveryMethod.OwnTransport) return Fail("DeliveryUnavailable");
        // Keep the agreed own-transport price until the destination changes.
        var deliverySnapshot = quote == null ? order.DeliverySnapshot : UpdateDestination(order.DeliverySnapshot, destination, quote);
        if (deliverySnapshot != null && CheckoutPayment.Choice(order) == CheckoutPayment.Split &&
            OrderSnapshotJson.Read(deliverySnapshot).Field("BalanceRequested").ValueKind == JsonValueKind.True)
        {
            var updated = JsonNode.Parse(deliverySnapshot)!.AsObject();
            updated.Remove("BalanceRequested");
            deliverySnapshot = DeliverySnapshotJson.Serialize(updated);
        }
        var oldDelivery = order.OrderItems.SingleOrDefault(OrderServiceLines.IsDelivery);
        OrderItem? deliveryLine = null;
        if (destination.Method != DeliveryMethod.Pickup || (!changed && oldDelivery != null))
        {
            if (oldDelivery != null)
            {
                deliveryLine = new() { N = oldDelivery.N, IsService = true, ServiceRole = ServiceProductRoles.Delivery,
                    ProductN = oldDelivery.ProductN, ProductName = oldDelivery.ProductName, Sku = oldDelivery.Sku,
                    CatalogUnitPrice = oldDelivery.CatalogUnitPrice, Quantity = 1, UnitPrice = deliveryAmount };
            }
            else deliveryLine = OrderServiceLines.Create(registry, ServiceProductRoles.Delivery, null, deliveryAmount);
        }
        var total = candidates.Sum(c => c.Target.Quantity * c.Target.UnitPrice) + (deliveryLine?.UnitPrice ?? 0m);
        if (!AgreedOffer.Money(total)) return Fail("InvalidTotal");
        var originalPayment = CheckoutPayment.Choice(order, includeStaff: true);
        var sale = total + order.DebitedAmount;
        var posActive = originalPayment == CheckoutPayment.Receipt && destination.Method == DeliveryMethod.Pickup &&
            CashPaymentLimit.Reached(sale) && await db.PaymentMethods.AnyAsync(m => m.N == 3 && m.IsActive, ct);
        form.PreviewPayment = CheckoutPayment.RevisedChoice(originalPayment, destination.Method, sale, posActive);
        if (form.PreviewPayment == CheckoutPayment.Receipt && CashPaymentLimit.Reached(sale))
            return Fail("CashPaymentLimit");
        if (form.PreviewPayment != originalPayment && deliverySnapshot != null)
        {
            var updated = JsonNode.Parse(deliverySnapshot)!.AsObject();
            updated["Payment"] = form.PreviewPayment;
            updated["PaymentPlan"] = "v1";
            deliverySnapshot = DeliverySnapshotJson.Serialize(updated);
        }
        if (deliverySnapshot?.Length > 4000) return Fail("DeliveryUnavailable", nameof(form.DeliveryAmount));
        var targets = candidates.Select(c => c.Target).ToList();
        if (deliveryLine != null) targets.Add(deliveryLine);
        var preview = new Order { TotalAmount = total, DepositPercent = order.DepositPercent, DepositExempt = order.DepositExempt,
            DeliverySnapshot = deliverySnapshot, OrderItems = targets };
        preview.DepositRequired = PaymentRules.RequiresDeposit(preview);
        form.PreviewTotal = total;
        var savedTiming = LeadTimes.Read(order);
        var changedTiming = savedTiming != null && (savedTiming.Method != destination.Method ||
            !order.OrderItems.Where(i => !i.IsService).OrderBy(i => i.N)
                .Select(i => (i.N, i.ProductN, i.VariantN, i.Quantity, i.IndividualManufacture))
                .SequenceEqual(targets.Where(i => !i.IsService).OrderBy(i => i.N)
                    .Select(i => (i.N, i.ProductN, i.VariantN, i.Quantity, i.IndividualManufacture))));
        if (changedTiming)
        {
            preview.ConfirmedAtUtc = order.ConfirmedAtUtc;
            preview.InquiryN = order.InquiryN;
            preview.InquiryOfferN = order.InquiryOfferN;
            await new LeadTimes(db).CaptureAsync(preview, ct, savedTiming, OrderTime.Day(now));
            form.PreviewTiming = LeadTimes.Read(preview);
        }
        form.Paid = paid;
        form.DepositShortfall = order.Status == OrderStatus.Confirmed ? Math.Max(0m, PaymentRules.Deposit(preview, preview.DepositExempt == true) - paid) : 0m;
        var fingerprint = Fingerprint(n, form, actor, targets, quote);
        if (!submit)
        {
            form.PreviewToken = protector.Protect(JsonSerializer.Serialize(new Ticket(fingerprint, clock.GetUtcNow().AddMinutes(15))));
            return [];
        }
        Ticket? ticket = null;
        try { if (form.PreviewToken?.Length is > 0 and < 20000) ticket = JsonSerializer.Deserialize<Ticket>(protector.Unprotect(form.PreviewToken)); }
        catch (Exception ex) when (ex is CryptographicException or JsonException) { }
        if (ticket?.Fingerprint != fingerprint || ticket.Expires <= clock.GetUtcNow()) return Fail("PreviewRequired", nameof(form.CustomerAgreed));
        if (!form.CustomerAgreed) return [new(nameof(form.CustomerAgreed), "AgreementRequired")];
        var before = WriteSnapshot(order, order.OrderItems);
        var beforeTotal = order.TotalAmount;
        var oldDeposit = PaymentRules.Deposit(order, order.DepositExempt == true);
        var targetIds = targets.Where(t => t.N > 0).Select(t => t.N).ToHashSet();
        foreach (var old in order.OrderItems.Where(i => !targetIds.Contains(i.N)).ToArray())
        { db.OrderItems.Remove(old); order.OrderItems.Remove(old); }
        foreach (var target in targets)
        {
            if (target.N == 0) { target.Order = order; order.OrderItems.Add(target); }
            else
            {
                var existing = originals[target.N];
                existing.Quantity = target.Quantity; existing.UnitPrice = target.UnitPrice; existing.ProductName = target.ProductName;
                existing.ExecutionComment = target.ExecutionComment; existing.ReservedQuantity = target.ReservedQuantity;
                existing.DeductedQuantity = target.DeductedQuantity; existing.ReadyQuantity = target.ReadyQuantity;
                existing.RequiresManufacturing = target.RequiresManufacturing;
                existing.IndividualManufacture = target.IndividualManufacture;
            }
        }
        foreach (var change in stockChanges)
        {
            if (change.Variant == null) change.Product.StockQuantity = change.Stock;
            else
            {
                change.Variant.StockQuantity = change.Stock;
                db.Entry(change.Product).Property(p => p.StockQuantity).IsModified = true;
            }
        }
        order.DepositRequired = preview.DepositRequired;
        if (order.Status == OrderStatus.Confirmed && PaymentRules.Deposit(preview, preview.DepositExempt == true) > oldDeposit)
            order.DepositRecheckRequired = true;
        var actorId = actor.FindFirstValue(ClaimTypes.NameIdentifier)!;
        order.RecordUpdate(actorId, now);
        ApplyDetails(order, form.Details, deliverySnapshot);
        if (order.Status == OrderStatus.Confirmed)
            await Scheduling.OrderVisitChanges.ReconcileAsync(db, order, actorId, now, form.Reason.Trim(), ct, changed);
        db.Set<OrderRevision>().Add(new OrderRevision { Order = order, BeforeTotal = beforeTotal, AfterTotal = total,
            BeforeJson = before, AfterJson = WriteSnapshot(order, targets),
            Reason = form.Reason.Trim(), ActorId = actorId, AgreedAtUtc = now });
        db.Set<OrderEvent>().Add(new OrderEvent { Order = order, Action = "OrderEdited", Status = order.Status,
            ActorId = actorId, OccurredAtUtc = now,
            Details = JsonSerializer.Serialize(new { BeforeTotal = beforeTotal, AfterTotal = total,
                Reason = form.Reason.Trim(), CustomerAgreedAtUtc = now, order.InquiryOfferN, order.DepositRecheckRequired }, JsonOptions) });
        await db.SaveChangesAsync(ct);
        if (order.TotalAmount != total) throw new InvalidOperationException("The saved order total differs from the agreed line total.");
        if (changedTiming)
        {
            // New item identifiers are available only after the first save.
            await new LeadTimes(db).CaptureAsync(order, ct, savedTiming, OrderTime.Day(now));
            await OrderSplitRequests.ReconcileAsync(db, order, actorId, now, ct);
            await db.SaveChangesAsync(ct);
        }
        if (companyN.HasValue && order.Status == OrderStatus.Confirmed)
        {
            if (!await WarehouseReservations.AllocateAsync(db, companyN.Value, order, false,
                    actorId, now, ct)) return Fail("Changed");
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return [];
    }

    private async Task<List<StockChange>> AllocateWarehouseAsync(int companyN, Order order, List<Candidate> candidates,
        List<OrderEditError> errors, DateTime now, CancellationToken ct)
    {
        var ids = candidates.Select(c => c.Target.ProductN).Distinct().ToArray();
        var free = await WarehouseAvailability.FreeAsync(db, companyN, ids, now, ct, order.N);
        var held = await WarehouseReservations.ReservedByLineAsync(db, order.N, ct);
        foreach (var row in candidates.Where(c => !c.Target.IsService))
        {
            var line = row.Target;
            if (line.IndividualManufacture) { line.RequiresManufacturing = true; continue; }
            var key = (line.ProductN, line.VariantN);
            var existing = checked((int)held.GetValueOrDefault(line.N));
            var available = free.GetValueOrDefault(key);
            var added = Math.Min(line.Quantity - existing, available);
            line.ReservedQuantity = existing + added;
            line.RequiresManufacturing = line.ReservedQuantity < line.Quantity;
            free[key] = available - added;
            if (line.RequiresManufacturing && row.Product.OrderMode != ProductOrderMode.AllowManufacture &&
                !order.OrderItems.Any(i => i.N == line.N && i.RequiresManufacturing && line.Quantity <= i.Quantity))
                errors.Add(new($"Lines[{row.Index}].Quantity", "InsufficientStock"));
        }
        return [];
    }

    private async Task<List<StockChange>> AllocateStockAsync(Order order, List<Candidate> candidates, List<OrderEditError> errors, DateTime now, CancellationToken ct)
    {
        var result = new List<StockChange>();
        var oldGoods = order.OrderItems.Where(i => !i.IsService && !i.IndividualManufacture).ToList();
        var newGoods = candidates.Where(c => !c.Target.IsService && !c.Target.IndividualManufacture).ToList();
        var keys = oldGoods.Select(i => (i.ProductN, i.VariantN)).Concat(newGoods.Select(c => (c.Target.ProductN, c.Target.VariantN))).Distinct();
        foreach (var key in keys)
        {
            var group = newGoods.Where(c => c.Target.ProductN == key.ProductN && c.Target.VariantN == key.VariantN).ToList();
            var product = group.FirstOrDefault()?.Product ?? await db.Products.SingleAsync(p => p.N == key.ProductN, ct);
            var variant = key.VariantN.HasValue ? group.FirstOrDefault()?.Variant ?? await db.ProductVariants.SingleOrDefaultAsync(v => v.N == key.VariantN && v.ProductN == key.ProductN, ct) : null;
            if (key.VariantN.HasValue && variant == null) { errors.Add(new("", "UnavailableProduct")); continue; }
            var current = variant == null ? product.StockQuantity : variant.StockQuantity;
            var originals = oldGoods.Where(i => i.ProductN == key.ProductN && i.VariantN == key.VariantN).ToArray();
            if (current == null)
            {
                if (originals.Any(i => i.DeductedQuantity > 0) || group.Count > 0) errors.Add(new("", "UnknownStock"));
                continue;
            }
            var reserved = await WarehouseAvailability.CatalogueReservations(db, now, order.N)
                .Where(i => i.ProductN == key.ProductN && i.VariantN == key.VariantN)
                .SumAsync(i => i.ReservedQuantity - i.DeductedQuantity, ct);
            var updated = CatalogueOrderStock.Edit(originals, group.Select(c => c.Target).ToArray(), current.Value, reserved);
            foreach (var row in group)
            {
                var original = originals.SingleOrDefault(i => i.N == row.Target.N);
                if (row.Target.RequiresManufacturing && product.OrderMode != ProductOrderMode.AllowManufacture &&
                    !(original?.RequiresManufacturing == true && row.Target.Quantity <= original.Quantity))
                    errors.Add(new($"Lines[{row.Index}].Quantity", "InsufficientStock"));
            }
            if (updated > DeliveryPolicy.MaxStockQuantity) errors.Add(new("", "UnknownStock"));
            else if (updated != current) result.Add(new(product, variant, updated));
        }
        foreach (var row in candidates.Where(c => c.Target.IndividualManufacture)) row.Target.RequiresManufacturing = true;
        return result;
    }

    public static bool ValidDetails(OrderEditDetails details, Order? original = null) =>
        Validator.TryValidateObject(details, new ValidationContext(details), null, true) &&
        Validator.TryValidateObject(details.Destination, new ValidationContext(details.Destination), null, true) &&
        Enum.IsDefined(details.Destination.Method) &&
        (!string.IsNullOrWhiteSpace(details.ContactName) || original != null && string.IsNullOrWhiteSpace(original.ContactName)) &&
        (!string.IsNullOrWhiteSpace(details.Phone) || original != null && string.IsNullOrWhiteSpace(original.ContactPhone)) &&
        details.ContactName?.Any(char.IsControl) != true && details.Phone?.Any(char.IsControl) != true &&
        (string.IsNullOrWhiteSpace(details.Email) || AccountEmailRules.NormalizeEmail(details.Email) != null);

    public static void ApplyDetails(Order order, OrderEditDetails details, string? deliverySnapshot)
    {
        var email = AccountEmailRules.NormalizeEmail(details.Email);
        // A private link sent to the old mailbox must not expose the new recipient's details.
        if (!string.Equals(email, order.ContactEmail, StringComparison.OrdinalIgnoreCase)) order.GuestTokenHash = null;
        order.ContactName = details.ContactName?.Trim();
        order.ContactPhone = details.Phone?.Trim();
        order.ContactEmail = email;
        order.InvoiceDetails = details.InvoiceDetails?.Trim();
        order.Comment = details.Comment?.Trim();
        order.DeliverySnapshot = deliverySnapshot;
    }

    public static bool DestinationChanged(SplitDestination original, SplitDestination selected)
    {
        if (original.Method != selected.Method) return true;
        if (selected.Method == DeliveryMethod.Pickup) return false;
        static string Value(string? field) => field?.Trim() ?? "";
        if (Value(original.SettlementCode) != Value(selected.SettlementCode) || Value(original.City) != Value(selected.City)) return true;
        if (DeliveryQuoteService.IsOffice(selected.Method)) return Value(original.OfficeCode) != Value(selected.OfficeCode);
        return Value(original.PostalCode) != Value(selected.PostalCode) || Value(original.Address) != Value(selected.Address)
            || Value(original.AddressDetails) != Value(selected.AddressDetails);
    }

    public static string UpdateDestination(string? original, SplitDestination destination, DeliveryQuote quote)
    {
        // Keep checkout terms and payment metadata as recorded at purchase.
        var stored = OrderSnapshotJson.Read(original);
        var current = stored.ValueKind == JsonValueKind.Object ? JsonNode.Parse(stored.GetRawText())!.AsObject() : new JsonObject();
        current.Remove("DistanceKm");
        current.Remove("ResolvedAddress");
        var next = JsonNode.Parse(OrderSplitService.DestinationSnapshot(destination, quote))!.AsObject();
        foreach (var field in next)
            if (field.Key is not ("TermsPolicyVersion" or "PrivacyPolicyVersion" or "Currency" or "Payment"))
                current[field.Key] = field.Value?.DeepClone();
        return DeliverySnapshotJson.Serialize(current);
    }

    public static string WriteSnapshot(Order order, IEnumerable<OrderItem> items) =>
        JsonSerializer.Serialize(new { Lines = Snapshot(items), Details = OrderEditDetails.FromOrder(order) }, JsonOptions);

    public static OrderEditSnapshot ReadSnapshot(string json)
    {
        // Older revisions contain just the line array.
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.ValueKind == JsonValueKind.Array
            ? new OrderEditSnapshot(doc.RootElement.Deserialize<List<OrderItem>>() ?? [], null)
            : doc.RootElement.Deserialize<OrderEditSnapshot>()!;
    }

    private static object[] Snapshot(IEnumerable<OrderItem> items) => items.Select(i => (object)new
    {
        i.N, i.ProductN, i.VariantN, i.ProductName, i.VariantName, i.Sku, i.Quantity, i.UnitPrice, i.IsService, i.ServiceRole,
        i.IndividualManufacture, i.ExecutionComment, i.CatalogUnitPrice, i.ReservedQuantity, i.DeductedQuantity, i.ReadyQuantity, i.RequiresManufacturing
    }).ToArray();

    private static string Fingerprint(int n, OrderEditForm form, ClaimsPrincipal actor, IEnumerable<OrderItem> targets, DeliveryQuote? quote) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            n, form.Version, form.Details, Reason = form.Reason.Trim(), Actor = actor.FindFirstValue(ClaimTypes.NameIdentifier),
            Session = actor.FindFirstValue("SessionId"), Stamp = actor.FindFirstValue("SecurityStamp"), Lines = Snapshot(targets),
            quote?.Office, quote?.IsTest, quote?.CashOnDelivery, quote?.RecipientPaysShipping, form.Paid, form.PreviewTiming, form.PreviewPayment
        }))));
}
