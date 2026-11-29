using System.Data;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Data.Repositories;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.Services.Cart;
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
        if (string.IsNullOrWhiteSpace(form.Reason) || form.Reason.Length > 1000 || form.Reason.Any(char.IsControl))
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
            // Existing agreements survive catalog deactivation. Adding units still requires a currently selectable product.
            if (selected == null && old != null && input.Quantity <= old.Quantity && product?.IsService == false &&
                (!old.VariantN.HasValue || product.Variants.Any(v => v.N == old.VariantN && v.ProductN == old.ProductN)))
                selected = new AgreedOfferLine { ProductN = old.ProductN, VariantN = old.VariantN, Quantity = input.Quantity,
                    Name = old.ProductName, VariantName = old.VariantName, Sku = old.Sku, UnitPrice = old.UnitPrice,
                    CatalogUnitPrice = old.CatalogUnitPrice ?? old.UnitPrice, IndividualManufacture = old.IndividualManufacture };
            if (product?.IsService != false || selected == null)
            { errors.Add(new(Field(nameof(input.Name)), "UnavailableProduct")); continue; }
            var variant = input.VariantN.HasValue ? product.Variants.Single(v => v.N == input.VariantN) : null;
            var custom = old?.IndividualManufacture ?? selected.IndividualManufacture;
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
        var stockChanges = await AllocateStockAsync(order, candidates, errors, now, ct);
        if (errors.Count > 0) { form.PreviewToken = null; return errors; }
        var cart = new CartSnapshot { Lines = candidates.Where(c => !c.Target.IsService).Select(c => new CartLine
        { Entry = new(c.Target.ProductN, c.Target.VariantN, c.Target.Quantity), Product = c.Product, Variant = c.Variant,
            UnitPrice = c.Target.UnitPrice, IndividualManufacture = c.Target.IndividualManufacture }).ToList() };
        var destination = OrderSplitService.ReadDestination(order.DeliverySnapshot);
        if (!TryAmount(form.DeliveryAmount, true, out var deliveryAmount)) return Fail("InvalidAmount", nameof(form.DeliveryAmount));
        if (destination.Method == DeliveryMethod.Pickup && deliveryAmount != 0) return Fail("PickupZero", nameof(form.DeliveryAmount));
        DeliveryQuote? quote = null;
        if (DeliveryQuoteService.Provider(destination.Method).HasValue)
        {
            var quoted = await delivery.CalculateAsync(cart, destination.Method, destination.City, destination.PostalCode, destination.Address, destination.OfficeCode, ct);
            if (quoted.Quote == null) return Fail("DeliveryUnavailable", nameof(form.DeliveryAmount));
            quote = quoted.Quote;
            if (quote.IsTest && !OrderSplitService.AllowsSandbox(environment?.EnvironmentName)) return Fail("TestDeliveryUnavailable");
            deliveryAmount = quote.DeliveryAmount;
            form.DeliveryAmount = MoneyText(deliveryAmount);
        }
        else if (destination.Method != DeliveryMethod.Pickup && destination.Method != DeliveryMethod.OwnTransport) return Fail("DeliveryUnavailable");
        // The existing own-transport agreement and destination remain valid when the assortment changes.
        var oldDelivery = order.OrderItems.SingleOrDefault(OrderServiceLines.IsDelivery);
        OrderItem? deliveryLine = null;
        if (destination.Method != DeliveryMethod.Pickup || oldDelivery != null)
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
        var targets = candidates.Select(c => c.Target).ToList();
        if (deliveryLine != null) targets.Add(deliveryLine);
        var preview = new Order { TotalAmount = total, DepositPercent = order.DepositPercent, DepositExempt = order.DepositExempt,
            DeliverySnapshot = order.DeliverySnapshot, OrderItems = targets };
        preview.DepositRequired = PaymentRules.RequiresDeposit(preview);
        form.PreviewTotal = total;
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
        var before = Snapshot(order.OrderItems);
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
        order.UpdatedAt = now;
        if (quote != null) order.DeliverySnapshot = OrderSplitService.DestinationSnapshot(destination, quote);
        if (order.Status == OrderStatus.Confirmed)
            await Scheduling.OrderVisitChanges.ReconcileAsync(db, order, actor.FindFirstValue(ClaimTypes.NameIdentifier)!, now, form.Reason.Trim(), ct);
        db.Set<OrderRevision>().Add(new OrderRevision { Order = order, BeforeTotal = beforeTotal, AfterTotal = total,
            BeforeJson = JsonSerializer.Serialize(before, JsonOptions), AfterJson = JsonSerializer.Serialize(Snapshot(targets), JsonOptions),
            Reason = form.Reason.Trim(), ActorId = actor.FindFirstValue(ClaimTypes.NameIdentifier)!, AgreedAtUtc = now });
        db.Set<OrderEvent>().Add(new OrderEvent { Order = order, Action = "OrderEdited", Status = order.Status,
            ActorId = actor.FindFirstValue(ClaimTypes.NameIdentifier)!, OccurredAtUtc = now,
            Details = JsonSerializer.Serialize(new { BeforeTotal = beforeTotal, AfterTotal = total,
                Reason = form.Reason.Trim(), CustomerAgreedAtUtc = now, order.InquiryOfferN, order.DepositRecheckRequired }, JsonOptions) });
        await db.SaveChangesAsync(ct);
        if (order.TotalAmount != total) throw new InvalidOperationException("The saved order total differs from the agreed line total.");
        await tx.CommitAsync(ct);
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
            var released = oldGoods.Where(i => i.ProductN == key.ProductN && i.VariantN == key.VariantN).Sum(i => i.DeductedQuantity);
            var restored = current.HasValue ? checked(current.Value + released) : (int?)null;
            if (!restored.HasValue && (released > 0 || group.Count > 0)) { errors.Add(new("", "UnknownStock")); continue; }
            var reserved = await db.OrderItems.Where(i => i.OrderN != order.N && !i.IsService && i.ProductN == key.ProductN && i.VariantN == key.VariantN &&
                (i.Order.Status == OrderStatus.Confirmed || i.Order.Status == OrderStatus.Pending && (i.Order.ExpiresAtUtc == null || i.Order.ExpiresAtUtc > now ||
                    (i.Order.Payments.Sum(p => (decimal?)p.Amount) ?? 0m) > 0m)))
                .SumAsync(i => i.ReservedQuantity > i.DeductedQuantity ? i.ReservedQuantity - i.DeductedQuantity : 0, ct);
            var available = Math.Max(0, restored.GetValueOrDefault() - reserved);
            var deducted = 0;
            foreach (var row in group)
            {
                var allocated = Math.Min(row.Target.Quantity, available);
                var original = order.OrderItems.SingleOrDefault(i => i.N == row.Target.N);
                if (allocated < row.Target.Quantity && !product.IsUpholstered && original?.RequiresManufacturing != true)
                    errors.Add(new($"Lines[{row.Index}].Quantity", "InsufficientStock"));
                row.Target.ReservedQuantity = allocated;
                row.Target.DeductedQuantity = order.Status == OrderStatus.Confirmed ? allocated : 0;
                row.Target.RequiresManufacturing = allocated < row.Target.Quantity;
                available -= allocated;
                deducted += row.Target.DeductedQuantity;
            }
            result.Add(new(product, variant, restored.HasValue ? restored.Value - deducted : null));
        }
        foreach (var row in candidates.Where(c => c.Target.IndividualManufacture)) row.Target.RequiresManufacturing = true;
        return result;
    }

    private static object[] Snapshot(IEnumerable<OrderItem> items) => items.Select(i => (object)new
    {
        i.N, i.ProductN, i.VariantN, i.ProductName, i.VariantName, i.Sku, i.Quantity, i.UnitPrice, i.IsService, i.ServiceRole,
        i.IndividualManufacture, i.ExecutionComment, i.CatalogUnitPrice, i.ReservedQuantity, i.DeductedQuantity, i.ReadyQuantity, i.RequiresManufacturing
    }).ToArray();

    private static string Fingerprint(int n, OrderEditForm form, ClaimsPrincipal actor, IEnumerable<OrderItem> targets, DeliveryQuote? quote) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            n, form.Version, Reason = form.Reason.Trim(), Actor = actor.FindFirstValue(ClaimTypes.NameIdentifier),
            Session = actor.FindFirstValue("SessionId"), Stamp = actor.FindFirstValue("SecurityStamp"), Lines = Snapshot(targets),
            quote?.Office, quote?.IsTest, quote?.DistanceKm, quote?.ResolvedAddress
        }))));
}
