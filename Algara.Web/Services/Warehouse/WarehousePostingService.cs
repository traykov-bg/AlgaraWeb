using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.Services.Payments;
using Algara.Web.Services.Checkout;
using Algara.Web.ViewModels.Admin;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService(ShopDbContext db, TimeProvider clock, DocumentNumberAllocator numbers,
    OrderLifecycleService? lifecycle = null)
{
    private sealed class Rejected(string message) : Exception(message);
    private sealed record Posting(Partner Company, string ActorId, string ActorName, DateTime Now, DateOnly Today,
        IdentityDbContext Identity);
    private const string Stale = "Данните са променени. Презаредете и проверете стойностите.";
    private const string SchemaMismatch = "Базата данни не е актуализирана. Операцията не е записана. " +
        "Помолете администратора да провери миграциите на ShopDbContext.";
    private const string Duplicate = "Вече има доставка от този доставчик със същия номер за избраната фирма.";
    private const string Reused = "Тази заявка вече е обработена. Проверете записания документ.";

    public Task<(int DocumentN, string? Error)> PostAsync(WarehouseInput form, ClaimsPrincipal actor, CancellationToken ct) =>
        WriteAsync(form.CompanyN, actor, ct, p => PostStockAsync(p, form, ct),
            orders: form.Lines.Any(line => line.OrderItemN.HasValue));

    public async Task<string?> PayAsync(SupplierPaymentInput form, ClaimsPrincipal actor, CancellationToken ct)
    {
        var result = await WriteAsync(form.CompanyN, actor, ct, async p =>
        {
            var delivery = await DeliveryAsync(form.DocumentN, p.Company.N, ct);
            if (form.SubmissionId == Guid.Empty || !PaymentRules.Money(form.Amount) || form.Note?.Length > 2000)
                throw new Rejected("Проверете сумата и бележката към плащането.");
            if (form.PaidOn is not DateOnly date || date < delivery.DocumentDate || date > p.Today)
                throw new Rejected("Изберете дата на плащане между датата на документа и днес.");

            var prior = await db.SupplierPayments.SingleOrDefaultAsync(x => x.SubmissionId == form.SubmissionId, ct);
            if (prior != null)
            {
                if (prior.ActorId != p.ActorId || prior.DocumentN != delivery.N || prior.Amount != form.Amount ||
                    prior.MethodN != form.MethodN || prior.PaidOn != date || prior.Note != form.Note?.Trim())
                    throw new Rejected(Reused);
                return delivery;
            }

            var paid = await db.SupplierPayments.Where(x => x.DocumentN == delivery.N).SumAsync(x => x.Amount, ct);
            var adjustment = await SupplierBalances.DeliveryAdjustments(db).Where(a => a.DocumentN == delivery.N)
                .Select(a => a.Amount).SingleOrDefaultAsync(ct);
            if (form.Amount > delivery.TotalAmount + adjustment - paid)
                throw new Rejected("Сумата надвишава остатъка по доставката.");
            var method = await db.PaymentMethods.SingleOrDefaultAsync(x => x.N == form.MethodN && x.IsActive, ct)
                ?? throw new Rejected("Изберете активен начин на плащане.");
            delivery.SupplierPayments.Add(new SupplierPayment
            {
                SubmissionId = form.SubmissionId, Amount = form.Amount, PaidOn = date,
                MethodN = method.N, MethodName = method.Name, Note = form.Note?.Trim(),
                CreatedAtUtc = p.Now, ActorId = p.ActorId, ActorName = p.ActorName
            });
            Record(p, delivery, "SupplierPayment", new { form.SubmissionId, form.Amount, form.PaidOn, form.MethodN });
            return delivery;
        }, payment: true);
        return result.Error;
    }

    public async Task<string?> ReferenceAsync(SupplierReferenceInput form, ClaimsPrincipal actor, CancellationToken ct)
    {
        var result = await WriteAsync(form.CompanyN, actor, ct, async p =>
        {
            var delivery = await DeliveryAsync(form.DocumentN, p.Company.N, ct);
            if (delivery.IsSupplierNumber || Convert.ToBase64String(delivery.RowVersion) != form.Version)
                throw new Rejected(Stale);
            var number = SupplierNumber(form.Number) ?? throw new Rejected("Въведете номера при доставчика.");
            await CheckReferenceAsync(p.Company.N, delivery.PartnerN!.Value, number, ct);
            Record(p, delivery, "SupplierNumber", new { Previous = delivery.Number, Number = number });
            delivery.UpdateById = p.ActorId;
            delivery.Number = number;
            delivery.IsSupplierNumber = true;
            return delivery;
        });
        return result.Error;
    }

    private async Task<Document> DeliveryAsync(int documentN, int companyN, CancellationToken ct) =>
        await db.Documents.SingleOrDefaultAsync(d => d.N == documentN && d.DocumentTypeN == DocumentType.Receipt &&
            d.Direction == DocumentDirection.Incoming &&
            d.PartnerN.HasValue && d.Store.Partner.IsActive && d.Store.Partner.CompanyPartnerN == companyN, ct)
        ?? throw new Rejected("Доставката не е намерена за избраната фирма.");

    private static string? SupplierNumber(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        if (trimmed.Length > 64 || trimmed.Any(char.IsControl))
            throw new Rejected("Номерът при доставчика трябва да е до 64 знака на един ред.");
        return trimmed;
    }

    private async Task CheckReferenceAsync(int companyN, int supplierN, string number, CancellationToken ct)
    {
        if (await db.Documents.AnyAsync(d => d.DocumentTypeN == DocumentType.Receipt &&
                d.Direction == DocumentDirection.Incoming && d.IsSupplierNumber &&
                d.PartnerN == supplierN && d.Number == number && d.Store.Partner.CompanyPartnerN == companyN, ct))
            throw new Rejected(Duplicate);
    }

    private static void Record(Posting p, Document document, string action, object data)
    {
        document.History.Add(new DocumentHistory
        {
            ActorId = p.ActorId, ActorName = p.ActorName, CreatedAtUtc = p.Now,
            Action = action, Details = JsonSerializer.Serialize(data)
        });
    }

    private Task<(int DocumentN, string? Error)> WriteAsync(int companyN, ClaimsPrincipal actor, CancellationToken ct,
        Func<Posting, Task<Document>> action, bool orders = false, bool payment = false, string? salePermission = null,
        bool requireChangeStatus = false) =>
        WriteCoreAsync(companyN, actor, ct, action, d => d.N, orders, payment, salePermission, requireChangeStatus);

    // Sales, credits and invoices share the same locks and permission checks. Read the
    // generated key only after SaveChanges, while the number and document are still atomic.
    private async Task<(int N, string? Error)> WriteCoreAsync<T>(int companyN, ClaimsPrincipal actor, CancellationToken ct,
        Func<Posting, Task<T>> action, Func<T, int> key, bool orders, bool payment, string? salePermission,
        bool requireChangeStatus = false)
    {
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await db.Database.ExecuteSqlRawAsync("""
                DECLARE @r int;
                EXEC @r=sys.sp_getapplock @Resource=N'Algara.AccessManagement', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
                IF @r<0 THROW 51004, 'Access busy.', 1;
                EXEC @r=sys.sp_getapplock @Resource=N'Algara.Warehouse', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
                IF @r<0 THROW 51004, 'Warehouse busy.', 1;
                EXEC @r=sys.sp_getapplock @Resource=N'Algara.PartnerCatalog', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
                IF @r<0 THROW 51004, 'Partner catalog busy.', 1;
                """, ct);
            await using var identity = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
                .UseSqlServer(db.Database.GetDbConnection()).Options);
            await identity.Database.UseTransactionAsync(tx.GetDbTransaction(), ct);
            var permissions = new StaffAccessService(identity);
            if (!await permissions.HasPermissionAsync(actor, PermissionCatalog.Settings.Manage, ct) ||
                !await permissions.HasPermissionAsync(actor, PermissionCatalog.Partners.View, ct) ||
                !await permissions.HasPermissionAsync(actor, PermissionCatalog.Payments.View, ct) ||
                orders && !await permissions.HasPermissionAsync(actor, PermissionCatalog.Orders.View, ct) ||
                salePermission != null && !await permissions.HasPermissionAsync(actor, salePermission, ct) ||
                requireChangeStatus && !await permissions.HasPermissionAsync(actor, PermissionCatalog.Orders.ChangeStatus, ct) ||
                payment && !await permissions.HasPermissionAsync(actor, PermissionCatalog.Payments.Record, ct))
                throw new Rejected("Нямате право за тази операция.");

            db.ChangeTracker.Clear();
            var actorId = actor.FindFirstValue(ClaimTypes.NameIdentifier)!;
            var actorName = await identity.Users.Where(u => u.Id == actorId).Select(u => u.DisplayName).SingleAsync(ct);
            var company = await db.OwnCompanyRegisters.Where(r => r.N == OwnCompanyRegister.SingletonN &&
                r.CompanyN == companyN && r.Company!.IsActive && r.Company.CompanyPartnerN == companyN)
                .Select(r => r.Company).SingleOrDefaultAsync(ct)
                ?? throw new Rejected("Собствената фирма е променена или не е активна. Презаредете страницата.");
            var document = await action(new Posting(company, actorId, actorName, clock.GetUtcNow().UtcDateTime, PaymentRules.Today(clock), identity));

            // The database computes totals from the stored lines. Verify at the same precision
            // as the stock ledger before committing the documents and their numbers.
            await SaveAndVerifyDocumentsAsync(ct);
            if (identity.ChangeTracker.HasChanges()) await identity.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return (key(document), null);
        }
        catch (Rejected e) { return (0, e.Message); }
        // Missing columns (207) and tables (208) can surface on a read or inside SaveChanges.
        catch (SqlException ex) when (ex.Number is 207 or 208) { return (0, SchemaMismatch); }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 207 or 208 })
        { return (0, SchemaMismatch); }
        catch (DbUpdateException) { return (0, Stale); }
        catch (SqlException ex) when (ex.Number is 1205 or 1222 or 51004)
        { return (0, "Обработва се друга промяна. Опитайте отново."); }
        finally { db.ChangeTracker.Clear(); }
    }

    private async Task SaveAndVerifyDocumentsAsync(CancellationToken ct)
    {
        var documents = db.ChangeTracker.Entries<Document>().Where(e => e.State == EntityState.Added)
            .Select(e => e.Entity).ToList();
        await db.SaveChangesAsync(ct);
        foreach (var created in documents)
        {
            var amounts = WarehouseValuation.Calculate(created.Items);
            await db.Entry(created).ReloadAsync(ct);
            if (created.NetAmount != amounts.Net || created.TotalAmount != amounts.Total || created.VatAmount != amounts.Vat)
                throw new Rejected("Сумите по документа не съвпадат с редовете. Операцията беше отменена.");
        }
    }
}
