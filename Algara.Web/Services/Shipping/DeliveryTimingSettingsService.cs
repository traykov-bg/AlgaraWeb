using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Globalization;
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

namespace Algara.Web.Services.Shipping;

public sealed class DeliveryTimingSettingsService(ShopDbContext shop, IdentityDbContext identity, TimeProvider clock)
{
    private const string AuditAction = "DeliveryTimingSaved";
    private const string Stale = "Сроковете са променени. Презаредете страницата и прегледайте актуалните настройки.";
    public const int MaxClosedDates = 120;

    public async Task<DeliveryTimingForm> GetFormAsync(CancellationToken ct)
    {
        var saved = await shop.Set<DeliveryTimingSettings>().AsNoTracking().SingleOrDefaultAsync(s => s.N == 1, ct) ?? new();
        var form = new DeliveryTimingForm
        {
            ExpectedVersion = DeliverySettingsService.Version(saved.RowVersion),
            ManufacturingDays = saved.ManufacturingDays,
            TransportDays = saved.TransportDays,
            CourierDays = saved.CourierDays,
            PickupDays = saved.PickupDays,
            Saturday = saved.Saturday,
            ClosedDates = saved.ClosedDates
        };
        await PrepareAsync(form, ct);
        return form;
    }

    public async Task PrepareAsync(DeliveryTimingForm form, CancellationToken ct)
    {
        form.PreviewDate = OrderTime.Day(clock.GetUtcNow().UtcDateTime);
        form.History = await identity.AccessAuditEvents.AsNoTracking().Where(e => e.Action == AuditAction)
            .OrderByDescending(e => e.Id).Take(10).Select(e => new TimingChange(e.ActorName, e.OccurredAtUtc)).ToListAsync(ct);
    }

    internal static string? Validate(DeliveryTimingForm form, out string closedDates)
    {
        closedDates = "";
        var errors = new List<ValidationResult>();
        if (!Validator.TryValidateObject(form, new ValidationContext(form), errors, true))
            return errors[0].ErrorMessage ?? "Проверете въведените срокове.";

        var dates = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var token in (form.ClosedDates ?? "").Split([',', '\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (!DateOnly.TryParseExact(token, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                return "Проверете почивните дни. Всяка дата трябва да е във формат ГГГГ-ММ-ДД.";
            if (!dates.Add(token)) return "Една и съща дата е въведена повече от веднъж.";
            if (dates.Count > MaxClosedDates) return $"Въведете до {MaxClosedDates} почивни дни.";
        }
        closedDates = string.Join(',', dates);
        return null;
    }

    private static string Audit(DeliveryTimingSettings s) => JsonSerializer.Serialize(new
    {
        s.ManufacturingDays, s.TransportDays, s.CourierDays, s.PickupDays, s.Saturday, s.ClosedDates
    });

    public async Task<string?> SaveAsync(ClaimsPrincipal actor, DeliveryTimingForm form, CancellationToken ct)
    {
        if (Validate(form, out var dates) is string error) return error;
        try
        {
            await using var tx = await shop.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await shop.Database.ExecuteSqlRawAsync("""
                DECLARE @r int;
                EXEC @r=sys.sp_getapplock @Resource=N'Algara.AccessManagement', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
                IF @r<0 THROW 51004, 'Settings busy.', 1;
                """, ct);
            await using var access = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
                .UseSqlServer(shop.Database.GetDbConnection()).Options);
            await access.Database.UseTransactionAsync(tx.GetDbTransaction(), ct);
            if (!await new StaffAccessService(access).HasPermissionAsync(actor, PermissionCatalog.Settings.Manage, ct))
                return "Само администратор с актуална сесия може да променя сроковете.";

            var row = await shop.Set<DeliveryTimingSettings>().SingleOrDefaultAsync(s => s.N == 1, ct);
            if (row != null) await shop.Entry(row).ReloadAsync(ct);
            if (form.ExpectedVersion != DeliverySettingsService.Version(row?.RowVersion)) return Stale;
            row ??= new DeliveryTimingSettings { N = 1 };
            var before = Audit(row);
            row.ManufacturingDays = form.ManufacturingDays;
            row.TransportDays = form.TransportDays;
            row.CourierDays = form.CourierDays;
            row.PickupDays = form.PickupDays;
            row.Saturday = form.Saturday;
            row.ClosedDates = dates;
            var after = Audit(row);
            if (before != after)
            {
                if (shop.Entry(row).State == EntityState.Detached) shop.Add(row);
                var userId = actor.FindFirstValue(ClaimTypes.NameIdentifier);
                var staff = await access.Users.AsNoTracking().SingleAsync(s => s.Id == userId, ct);
                var name = string.IsNullOrWhiteSpace(staff.DisplayName) ? staff.UserName : staff.DisplayName;
                access.AccessAuditEvents.Add(new()
                {
                    ActorId = staff.Id, ActorName = name[..Math.Min(name.Length, 256)],
                    Action = AuditAction, Target = "DeliveryTiming", TargetName = "Срокове за изработка и доставка",
                    BeforeJson = before, AfterJson = after, OccurredAtUtc = clock.GetUtcNow().UtcDateTime
                });
                await shop.SaveChangesAsync(ct);
                await access.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
            return null;
        }
        catch (DbUpdateException) { shop.ChangeTracker.Clear(); return Stale; }
        catch (SqlException ex) when (ex.Number is 1205 or 1222 or 51004)
        {
            shop.ChangeTracker.Clear();
            return "Настройките се обновяват. Опитайте отново след малко.";
        }
    }
}
