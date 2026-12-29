using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.Services.Shipping;
using Algara.Web.ViewModels.Admin;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Algara.Web.Services.Checkout;

public sealed class OrderAutomationSettingsService(ShopDbContext db, TimeProvider clock)
{
    private const string Stale = "Друг служител е променил настройките. Презаредете страницата.";

    private static string Snapshot(OrderAutomationSettings row) => JsonSerializer.Serialize(new
    {
        row.AutoConfirm, row.AutoCancel, row.ExpiryDays, row.ReminderHours, row.NotifyOverdue
    });

    public async Task<string?> SaveAsync(OrderAutomationForm input, ClaimsPrincipal actor, CancellationToken ct)
    {
        if (!Validator.TryValidateObject(input, new(input), null, true)) return "Проверете настройките на поръчките.";
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await db.Database.ExecuteSqlRawAsync("""
                DECLARE @r int;
                EXEC @r=sys.sp_getapplock @Resource=N'Algara.AccessManagement', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
                IF @r<0 THROW 51004, 'Settings busy.', 1;
                """, ct);
            await using var identity = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
                .UseSqlServer(db.Database.GetDbConnection()).Options);
            await identity.Database.UseTransactionAsync(tx.GetDbTransaction(), ct);
            if (!await new StaffAccessService(identity).HasPermissionAsync(actor, PermissionCatalog.Settings.Manage, ct))
                return "Нямате право да променяте настройките.";

            var settings = await db.Set<OrderAutomationSettings>().SingleOrDefaultAsync(x => x.N == 1, ct);
            if (input.ExpectedVersion != DeliverySettingsService.Version(settings?.RowVersion)) return Stale;
            settings ??= new();
            var before = Snapshot(settings);
            settings.AutoConfirm = input.AutoConfirm;
            settings.AutoCancel = input.AutoCancel;
            settings.ExpiryDays = input.ExpiryDays;
            settings.ReminderHours = input.ReminderHours;
            settings.NotifyOverdue = input.NotifyOverdue;
            var after = Snapshot(settings);
            if (before != after)
            {
                if (db.Entry(settings).State == EntityState.Detached) db.Add(settings);
                var id = actor.FindFirstValue(ClaimTypes.NameIdentifier);
                var staff = await identity.Users.AsNoTracking().SingleAsync(s => s.Id == id, ct);
                var name = string.IsNullOrWhiteSpace(staff.DisplayName) ? staff.UserName : staff.DisplayName;
                identity.AccessAuditEvents.Add(new()
                {
                    ActorId = staff.Id, ActorName = name[..Math.Min(name.Length, 256)],
                    Action = "OrderAutomationSaved", Target = "OrderAutomation", TargetName = "Автоматични действия по поръчки",
                    BeforeJson = before, AfterJson = after, OccurredAtUtc = clock.GetUtcNow().UtcDateTime
                });
                await db.SaveChangesAsync(ct);
                await identity.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
            return null;
        }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); return Stale; }
        catch (SqlException ex) when (ex.Number is 1205 or 1222 or 51004)
        {
            db.ChangeTracker.Clear();
            return "Настройките се обновяват. Опитайте отново след малко.";
        }
    }
}
