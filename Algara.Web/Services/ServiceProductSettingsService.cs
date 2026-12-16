using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.ViewModels.Admin;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Algara.Web.Services;

public sealed record ServiceProductSettingError(string Field, string MessageKey);

public sealed class ServiceProductSettingsService(ShopDbContext db, TimeProvider clock)
{
    public static IEnumerable<(string Register, string Field, int? ProductN, string? Version)> Rows(ServiceProductSettingsForm f)
    {
        yield return (ServiceProductRoles.Delivery, nameof(f.DeliveryProductN), f.DeliveryProductN, f.DeliveryVersion);
        yield return (ServiceProductRoles.Assembly, nameof(f.AssemblyProductN), f.AssemblyProductN, f.AssemblyVersion);
        yield return (ServiceProductRoles.Additional, nameof(f.AdditionalProductN), f.AdditionalProductN, f.AdditionalVersion);
    }

    public static List<ServiceProductSettingError> Validate(ServiceProductSettingsForm form)
    {
        var errors = new List<ServiceProductSettingError>();
        foreach (var row in Rows(form))
        {
            if (row.ProductN is <= 0) errors.Add(new(row.Field, "InvalidService"));
            if (row.Version == null || row.Version.Length != 12 ||
                !Convert.TryFromBase64String(row.Version, new byte[8], out var size) || size != 8)
                errors.Add(new(row.Field, "Stale"));
            if (row.ProductN.HasValue && Rows(form).Count(r => r.ProductN == row.ProductN) > 1)
                errors.Add(new(row.Field, "DuplicateService"));
        }
        return errors;
    }

    public static string? ValidateRetailPartner(RetailPartnerSettingsForm form)
    {
        var code = form.Code?.Trim();
        if (code is not { Length: >= 1 and <= 32 } || !code.All(char.IsAsciiDigit)) return "InvalidRetail";
        if (form.Version is not { Length: 12 } || !Convert.TryFromBase64String(form.Version, new byte[8], out var size) || size != 8)
            return "Stale";
        return null;
    }

    public async Task<string?> SaveRetailPartnerAsync(RetailPartnerSettingsForm form, ClaimsPrincipal actor, CancellationToken ct)
    {
        if (ValidateRetailPartner(form) is string failure) return failure;
        var code = form.Code!.Trim();
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await db.Database.ExecuteSqlRawAsync("""
                DECLARE @r int;
                EXEC @r=sys.sp_getapplock @Resource=N'Algara.AccessManagement', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
                IF @r<0 THROW 51004, 'Settings busy.', 1;
                EXEC @r=sys.sp_getapplock @Resource=N'Algara.PartnerCatalog', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
                IF @r<0 THROW 51004, 'Partner catalog busy.', 1;
                """, ct);
            await using var identity = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
                .UseSqlServer(db.Database.GetDbConnection()).Options);
            await identity.Database.UseTransactionAsync(tx.GetDbTransaction(), ct);
            var permissions = new StaffAccessService(identity);
            if (!await permissions.HasPermissionAsync(actor, PermissionCatalog.Settings.Manage, ct) ||
                !await permissions.HasPermissionAsync(actor, PermissionCatalog.Partners.View, ct)) return "Denied";
            db.ChangeTracker.Clear();
            var register = await db.RetailPartnerRegisters.SingleOrDefaultAsync(r => r.N == RetailPartnerRegister.SingletonN, ct);
            if (register == null || Convert.ToBase64String(register.RowVersion) != form.Version) return "Stale";
            var partnerN = await RetailPartnerRegistry.Eligible(db).Where(p => p.Code == code)
                .Select(p => (int?)p.N).SingleOrDefaultAsync(ct);
            if (partnerN == null) return "InvalidRetail";
            if (register.PartnerN != partnerN)
            {
                var actorId = actor.FindFirstValue(ClaimTypes.NameIdentifier)!;
                var actorName = await identity.Users.Where(u => u.Id == actorId).Select(u => u.DisplayName).SingleAsync(ct);
                var before = JsonSerializer.Serialize(new { register.PartnerN });
                register.PartnerN = partnerN;
                db.PartnerCatalogChanges.Add(new PartnerCatalogChange
                {
                    EntityType = "RetailPartner", EntityN = register.N, ActorId = actorId,
                    ActorName = actorName, CreatedAtUtc = clock.GetUtcNow().UtcDateTime,
                    BeforeJson = before, AfterJson = JsonSerializer.Serialize(new { register.PartnerN })
                });
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
            return null;
        }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); return "Stale"; }
        catch (SqlException ex) when (ex.Number is 1205 or 1222 or 51004)
        { db.ChangeTracker.Clear(); return "Busy"; }
    }

    public async Task<List<ServiceProductSettingError>> SaveAsync(ServiceProductSettingsForm form, ClaimsPrincipal actor, CancellationToken ct)
    {
        var errors = Validate(form);
        if (errors.Count > 0) return errors;
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await db.Database.ExecuteSqlRawAsync("""
                DECLARE @r int;
                EXEC @r=sys.sp_getapplock @Resource=N'Algara.AccessManagement', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
                IF @r<0 THROW 51004, 'Settings busy.', 1;
                """, ct);
            var ids = Rows(form).Where(r => r.ProductN.HasValue).Select(r => r.ProductN!.Value).Distinct().Order().ToList();
            foreach (var id in ids)
            {
                var resource = $"Algara.ProductGallery.{id}";
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    DECLARE @r int;
                    EXEC @r=sys.sp_getapplock @Resource={resource}, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
                    IF @r<0 THROW 51004, 'Product busy.', 1;
                    """, ct);
            }
            await db.Database.ExecuteSqlRawAsync("""
                DECLARE @r int;
                EXEC @r=sys.sp_getapplock @Resource=N'Algara:ProductCodes', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
                IF @r<0 THROW 51004, 'Products busy.', 1;
                """, ct);
            await using var identity = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
                .UseSqlServer(db.Database.GetDbConnection()).Options);
            await identity.Database.UseTransactionAsync(tx.GetDbTransaction(), ct);
            if (!await new StaffAccessService(identity).HasPermissionAsync(actor, PermissionCatalog.Settings.Manage, ct))
                return [new("", "Denied")];
            db.ChangeTracker.Clear();
            var saved = await db.ServiceProductRegisters.OrderBy(r => r.Register).ToListAsync(ct);
            var valid = await db.Products.Where(p => ids.Contains(p.N) && p.IsService && p.IsActive)
                .Select(p => p.N).ToListAsync(ct);
            foreach (var row in Rows(form))
            {
                var current = saved.SingleOrDefault(r => r.Register == row.Register);
                if (current == null || Convert.ToBase64String(current.RowVersion) != row.Version)
                    errors.Add(new(row.Field, "Stale"));
                if (row.ProductN.HasValue && !valid.Contains(row.ProductN.Value))
                    errors.Add(new(row.Field, "InvalidService"));
            }
            if (errors.Count > 0) return errors;
            var before = JsonSerializer.Serialize(saved.Select(r => new { r.Register, r.ProductN }));
            var changed = saved.Any(r => r.ProductN != Rows(form).Single(x => x.Register == r.Register).ProductN);
            if (changed)
            {
                // Release old assignments first so swapping roles respects the unique product index.
                foreach (var row in saved) row.ProductN = null;
                await db.SaveChangesAsync(ct);
                foreach (var row in saved) row.ProductN = Rows(form).Single(x => x.Register == row.Register).ProductN;
                var staffId = actor.FindFirstValue(ClaimTypes.NameIdentifier)!;
                var staff = await identity.Users.AsNoTracking().SingleAsync(u => u.Id == staffId, ct);
                db.PartnerCatalogChanges.Add(new PartnerCatalogChange
                {
                    EntityType = "ServiceRegisters", EntityN = 0, ActorId = staffId,
                    ActorName = staff.DisplayName, CreatedAtUtc = clock.GetUtcNow().UtcDateTime,
                    BeforeJson = before,
                    AfterJson = JsonSerializer.Serialize(saved.Select(r => new { r.Register, r.ProductN }))
                });
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
            return [];
        }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); return [new("", "Stale")]; }
        catch (SqlException ex) when (ex.Number is 1205 or 1222 or 51004)
        { db.ChangeTracker.Clear(); return [new("", "Busy")]; }
    }
}
