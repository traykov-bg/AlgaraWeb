using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Identity.Models;
using Algara.Web.Services.Shipping.Carriers;
using Algara.Web.ViewModels.Admin;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Shipping;

public interface IDeliverySettingsReader
{
    Task<CourierConnection?> GetCourierAsync(CourierProvider provider, CancellationToken ct = default);
    Task<TransportQuoteSettings> GetTransportAsync(CancellationToken ct = default);
}

public sealed record TransportQuoteSettings(bool Enabled = true, decimal OutsideFee = 100m, decimal FreeCourierThreshold = 100m,
    bool FreeCourierEnabled = true, bool OfferTransportFallback = true, string FreeSettlementCodes = "")
{
    // A migrated or new installation must never charge every settlement by default.
    public bool IsConfigured => !string.IsNullOrEmpty(FreeSettlementCodes);
    public bool IsFree(string code) => code is { Length: 5 } && IsConfigured &&
        FreeSettlementCodes.Split(',').Contains(code, StringComparer.Ordinal);
}

public sealed class DeliverySettingsService(IdentityDbContext db, DeliverySecretProtector secrets, ISettlementDirectory directory) : IDeliverySettingsReader
{
    public const string OriginAddress = "кв. Тракия, бул. „Освобождение“ 39, 4023 Пловдив, България";
    public static string Version(byte[]? version) => version is { Length: > 0 } ? Convert.ToBase64String(version) : "none";

    public async Task<DeliverySettingsForm> GetFormAsync(CancellationToken ct = default)
    {
        var form = await ReadFormAsync(ct);
        await LoadDirectoryAsync(form, ct);
        return form;
    }

    public async Task ReloadFormAsync(DeliverySettingsForm form, bool restoreCodes, CancellationToken ct = default)
    {
        var saved = await ReadFormAsync(ct);
        form.Econt.HasReadablePassword = saved.Econt.HasReadablePassword;
        form.Speedy.HasReadablePassword = saved.Speedy.HasReadablePassword;
        form.History = saved.History;
        if (restoreCodes)
        {
            form.Transport.FreeSettlementCodes = saved.Transport.FreeSettlementCodes;
            form.FreeSettlements = null;
        }
        await LoadDirectoryAsync(form, ct);
    }

    private async Task LoadDirectoryAsync(DeliverySettingsForm form, CancellationToken ct)
    {
        form.Regions = await directory.RegionsAsync(ct);
        // SaveAsync may already have looked up the submitted list before returning a validation error.
        form.FreeSettlements ??= await directory.FindManyAsync(Codes(form.Transport.FreeSettlementCodes), ct);
    }

    private async Task<DeliverySettingsForm> ReadFormAsync(CancellationToken ct)
    {
        var couriers = await db.CourierConfigurations.AsNoTracking().ToListAsync(ct);
        var transport = await ReadTransportAsync(ct);
        var events = await db.AccessAuditEvents.AsNoTracking().Where(x => x.Action == "DeliverySettingsSaved")
            .OrderByDescending(x => x.Id).Take(10).Select(x => new { x.ActorName, x.OccurredAtUtc }).ToListAsync(ct);
        return new()
        {
            Econt = ToForm(couriers.SingleOrDefault(x => x.Id == 1)),
            Speedy = ToForm(couriers.SingleOrDefault(x => x.Id == 2)),
            Transport = new()
            {
                ExpectedVersion = Version(transport.RowVersion), Enabled = transport.Enabled,
                OutsideFee = transport.OutsideFee, FreeCourierThreshold = transport.FreeCourierThreshold,
                ReturnInsideFee = transport.ReturnInsideFee, ReturnOutsideFee = transport.ReturnOutsideFee,
                FreeCourierEnabled = transport.FreeCourierEnabled, OfferTransportFallback = transport.OfferTransportFallback,
                FreeSettlementCodes = transport.FreeSettlementCodes
            },
            History = events.Select(x => $"{x.OccurredAtUtc:u} — {x.ActorName}").ToArray()
        };
    }

    public async Task<CourierConnection?> GetCourierAsync(CourierProvider provider, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(provider)) return null;
        var saved = await db.CourierConfigurations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == (int)provider, ct);
        if (saved is not { Enabled: true } || IsPublicDemoInProduction(saved.Id, saved.UseSandbox, saved.UserName) ||
            IsApiAddress(saved.UserName) || !secrets.TryUnprotect(saved.ProtectedPassword, out var password)) return null;
        var connection = Connection(saved, password);
        return CourierGateway.IsConfigured(connection) ? connection : null;
    }

    private async Task<TransportConfiguration> ReadTransportAsync(CancellationToken ct) =>
        await db.TransportConfigurations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == 1, ct) ?? new();

    public async Task<TransportQuoteSettings> GetTransportAsync(CancellationToken ct = default)
    {
        var saved = await ReadTransportAsync(ct);
        var codes = Codes(saved.FreeSettlementCodes);
        var configured = codes.Length > 0 && ValidCodes(codes) && (await directory.FindManyAsync(codes, ct)).Count == codes.Length;
        return new(saved.Enabled, saved.OutsideFee, saved.FreeCourierThreshold, saved.FreeCourierEnabled,
            saved.OfferTransportFallback, configured ? saved.FreeSettlementCodes : string.Empty);
    }

    public async Task<string?> SaveAsync(ClaimsPrincipal actor, DeliverySettingsForm form, CancellationToken ct = default)
    {
        try
        {
            var error = Validate(form);
            if (error != null) return error;
            var codes = Codes(form.Transport.FreeSettlementCodes);
            form.FreeSettlements = await directory.FindManyAsync(codes, ct);
            if (form.FreeSettlements.Count != codes.Length) return InvalidSettlements;
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlRawAsync("""
                DECLARE @r int;
                EXEC @r = sys.sp_getapplock @Resource=N'Algara.AccessManagement', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
                IF @r < 0 THROW 51004, 'Access management is busy.', 1;
                """, ct);
            if (!await new StaffAccessService(db).HasPermissionAsync(actor, PermissionCatalog.Settings.Manage, ct))
                return "Само Администратор с актуална сесия може да променя настройките.";
            var userId = actor.FindFirstValue(ClaimTypes.NameIdentifier);
            var staff = await db.Users.AsNoTracking().SingleAsync(x => x.Id == userId, ct);
            var existing = await db.CourierConfigurations.ToListAsync(ct);
            foreach (var row in existing) await db.Entry(row).ReloadAsync(ct);
            var transport = await db.TransportConfigurations.SingleOrDefaultAsync(x => x.Id == 1, ct);
            if (transport != null) await db.Entry(transport).ReloadAsync(ct);
            var before = Audit(existing, transport);
            var pending = new List<CourierConfiguration>();
            foreach (var (id, entry) in new[] { (1, form.Econt), (2, form.Speedy) })
            {
                var saved = existing.SingleOrDefault(x => x.Id == id);
                if (Version(saved?.RowVersion) != entry.ExpectedVersion) return Stale;
                var credentialError = ValidateCredentialTransition(saved, entry);
                if (credentialError != null) return credentialError;
                var protectedPassword = entry.RemovePassword ? null : saved?.ProtectedPassword;
                if (!string.IsNullOrEmpty(entry.Password)) protectedPassword = secrets.Protect(entry.Password);
                var next = new CourierConfiguration
                {
                    Id = id, Enabled = entry.Enabled, UseSandbox = entry.UseSandbox,
                    UserName = Clean(entry.UserName), ProtectedPassword = protectedPassword,
                    SenderClientNumber = Clean(entry.SenderClientNumber), SenderOfficeCode = Clean(entry.SenderOfficeCode),
                    SenderName = Clean(entry.SenderName), SenderPhone = Clean(entry.SenderPhone), ServiceId = entry.ServiceId
                };
                if (next.Enabled && (!secrets.TryUnprotect(protectedPassword, out var plain) ||
                    !CourierGateway.IsConfigured(Connection(next, plain))))
                    return "За включване на куриер попълнете валиден API профил, парола и данни за подателя и услугата.";
                pending.Add(next);
            }
            if (Version(transport?.RowVersion) != form.Transport.ExpectedVersion) return Stale;
            foreach (var next in pending)
            {
                var saved = existing.SingleOrDefault(x => x.Id == next.Id);
                if (saved == null) db.CourierConfigurations.Add(next);
                else
                {
                    var token = saved.RowVersion;
                    db.Entry(saved).CurrentValues.SetValues(next);
                    saved.RowVersion = token;
                }
            }
            transport ??= new TransportConfiguration();
            if (db.Entry(transport).State == EntityState.Detached) db.TransportConfigurations.Add(transport);
            var zone = string.Join(',', codes.Order(StringComparer.Ordinal));
            // Compact whole municipalities in the published terms while keeping the exact EKATTE list.
            var sizes = form.Transport.ReturnInsideFee.HasValue && codes.Length > 1
                ? await db.Settlements.GroupBy(s => new { s.Region, s.Municipality })
                    .Select(g => new { g.Key.Region, g.Key.Municipality, Size = g.Count() })
                    .ToDictionaryAsync(g => (g.Region, g.Municipality), g => g.Size, ct)
                : null;
            var tariff = RevisedReturnTariff(transport, form.Transport, zone, form.FreeSettlements.Values, sizes);
            if (tariff != null) db.Set<ReturnTransportTariff>().Add(tariff);
            transport.Enabled = form.Transport.Enabled;
            transport.OutsideFee = form.Transport.OutsideFee;
            transport.FreeCourierThreshold = form.Transport.FreeCourierThreshold;
            transport.FreeCourierEnabled = form.Transport.FreeCourierEnabled;
            transport.OfferTransportFallback = form.Transport.OfferTransportFallback;
            transport.FreeSettlementCodes = zone;
            transport.ReturnInsideFee = form.Transport.ReturnInsideFee;
            transport.ReturnOutsideFee = form.Transport.ReturnOutsideFee;
            var actorName = string.IsNullOrWhiteSpace(staff.DisplayName) ? staff.UserName : staff.DisplayName;
            db.AccessAuditEvents.Add(new()
            {
                ActorId = staff.Id, ActorName = actorName[..Math.Min(actorName.Length, 256)],
                Action = "DeliverySettingsSaved", Target = "Delivery", TargetName = "Доставка",
                BeforeJson = before, AfterJson = Audit(pending, transport), OccurredAtUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return null;
        }
        catch (CryptographicException) { db.ChangeTracker.Clear(); return "Защитата на ключовете не е достъпна. Настройките не са записани."; }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); return Stale; }
        catch (SqlException ex) when (ex.Number is 1205 or 1222 or 51004)
        { db.ChangeTracker.Clear(); return "Настройките се обработват от друго действие. Опитайте отново."; }
        finally
        {
            if (form.Econt != null) form.Econt.Password = null;
            if (form.Speedy != null) form.Speedy.Password = null;
        }
    }

    internal static ReturnTransportTariff? RevisedReturnTariff(TransportConfiguration previous,
        TransportSettingsForm next, string zone, IEnumerable<Settlement> places,
        IReadOnlyDictionary<(string Region, string Municipality), int>? sizes = null)
    {
        if (previous.ReturnInsideFee == next.ReturnInsideFee && previous.ReturnOutsideFee == next.ReturnOutsideFee &&
            (next.ReturnInsideFee == null || previous.FreeSettlementCodes == zone))
            return null;

        return next.ReturnInsideFee == null ? new ReturnTransportTariff() : new ReturnTransportTariff
        {
            InsideFee = next.ReturnInsideFee, OutsideFee = next.ReturnOutsideFee,
            FreeSettlementCodes = zone, ZoneDescription = ReturnTransportZones.Describe(places, sizes)
        };
    }

    public static string? Validate(DeliverySettingsForm form)
    {
        if (form.Econt == null || form.Speedy == null || form.Transport == null)
            return "Липсва част от настройките за доставка. Презаредете страницата.";
        foreach (var item in new object[] { form, form.Econt, form.Speedy, form.Transport })
            if (!Validator.TryValidateObject(item, new ValidationContext(item), [], true)) return "Проверете попълнените настройки и дължината на полетата.";
        foreach (var item in new[] { form.Econt, form.Speedy })
        {
            if (!ValidVersion(item.ExpectedVersion)) return Stale;
            if (IsApiAddress(item.UserName))
                return "В полето „API потребител“ въведете потребителското име на куриерския профил, а не интернет адреса на API услугата. Адресът се избира автоматично.";
            if (item.RemovePassword && !string.IsNullOrEmpty(item.Password)) return "Изберете въвеждане или премахване на паролата.";
            if (!string.IsNullOrEmpty(item.Password) && (string.IsNullOrWhiteSpace(item.Password) || item.Password.Any(char.IsControl)))
                return "Въведете валидна API парола без контролни знаци.";
        }
        if (form.Speedy.UseSandbox) return "Тестова среда е налична само за Econt. За Speedy използвайте предоставения API профил.";
        if (form.Econt.Enabled && IsPublicDemoInProduction(1, form.Econt.UseSandbox, form.Econt.UserName))
            return "Публичният тестов API потребител iasp-dev работи само в тестовата среда на Econt. Изберете „Тестова среда“ или въведете реалния си API профил.";
        var transport = form.Transport;
        if (!ValidVersion(transport.ExpectedVersion)) return Stale;
        if (!ValidAmount(transport.OutsideFee) || !ValidAmount(transport.FreeCourierThreshold))
            return "Въведете цена и праг от 0 до 9 999 999 999,99 € с най-много два знака след десетичната запетая.";
        if (transport.ReturnInsideFee.HasValue != transport.ReturnOutsideFee.HasValue)
            return "Попълнете и двете цени за връщане или оставете и двете полета празни.";
        if (transport.ReturnInsideFee is decimal inside && transport.ReturnOutsideFee is decimal outside)
        {
            if (!ValidAmount(inside) || !ValidAmount(outside))
                return "Цените за връщане трябва да са от 0 до 9 999 999 999,99 € с най-много два знака след десетичната запетая.";
            if (string.IsNullOrEmpty(transport.FreeSettlementCodes))
                return "За да определите зоните за връщане, добавете поне едно населено място за безплатна доставка.";
        }
        if (!ValidCodes(Codes(transport.FreeSettlementCodes))) return InvalidSettlements;
        return null;
    }

    private static bool ValidAmount(decimal amount) => amount is >= 0 and <= 9999999999.99m && decimal.Round(amount, 2) == amount;

    private const string InvalidSettlements = "Изберете населени места от картотеката без повторения.";

    private static string[] Codes(string? value) => string.IsNullOrEmpty(value) ? [] : value.Split(',');

    private static bool ValidCodes(string[] codes)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return codes.All(code => code.Length == 5 && code.All(char.IsAsciiDigit) && seen.Add(code));
    }

    public static string? ValidateCredentialTransition(CourierConfiguration? saved, CourierSettingsForm entry)
    {
        if (saved?.ProtectedPassword != null &&
            (saved.UserName != Clean(entry.UserName) || saved.UseSandbox != entry.UseSandbox) &&
            string.IsNullOrEmpty(entry.Password) && !entry.RemovePassword)
            return "При промяна на API потребителя или средата въведете паролата отново или я премахнете. Запазената парола не се прехвърля автоматично към друг профил или среда.";
        return null;
    }

    private static bool ValidVersion(string? value)
    {
        if (value == "none") return true;
        Span<byte> buffer = stackalloc byte[8];
        return value != null && Convert.TryFromBase64String(value, buffer, out var size) && size == 8 &&
            Convert.ToBase64String(buffer[..size]) == value;
    }
    private const string Stale = "Настройките са променени или версията е невалидна. Презаредете страницата.";
    private static string Clean(string? value) => value?.Trim() ?? string.Empty;
    private static bool IsApiAddress(string? userName) => Clean(userName).IndexOfAny(['/', '\\']) >= 0;
    private static bool IsPublicDemoInProduction(int provider, bool useSandbox, string? userName) =>
        provider == (int)CourierProvider.Econt && !useSandbox &&
        string.Equals(Clean(userName), "iasp-dev", StringComparison.OrdinalIgnoreCase);
    private CourierSettingsForm ToForm(CourierConfiguration? saved) => new()
    {
        ExpectedVersion = Version(saved?.RowVersion), Enabled = saved?.Enabled ?? false,
        UseSandbox = saved?.UseSandbox ?? false, UserName = saved?.UserName,
        SenderClientNumber = saved?.SenderClientNumber, SenderOfficeCode = saved?.SenderOfficeCode,
        SenderName = saved?.SenderName, SenderPhone = saved?.SenderPhone, ServiceId = saved?.ServiceId,
        HasReadablePassword = secrets.TryUnprotect(saved?.ProtectedPassword, out _)
    };
    private static CourierConnection Connection(CourierConfiguration row, string password) => new()
    {
        Provider = (CourierProvider)row.Id, UseSandbox = row.UseSandbox, UserName = row.UserName, Password = password,
        SenderClientNumber = row.SenderClientNumber, SenderOfficeCode = row.SenderOfficeCode,
        SenderName = row.SenderName, SenderPhone = row.SenderPhone, ServiceId = row.ServiceId
    };
    // Credentials and ciphertext are deliberately absent, including from configuration history.
    private static string Audit(IEnumerable<CourierConfiguration> rows, TransportConfiguration? transport) => JsonSerializer.Serialize(new
    {
        Couriers = rows.Select(x => new { x.Id, x.Enabled, x.UseSandbox, x.SenderClientNumber, x.SenderOfficeCode, x.SenderName, x.SenderPhone, x.ServiceId, HasPassword = x.ProtectedPassword != null }),
        Transport = transport == null ? null : new { transport.Enabled, transport.OutsideFee, transport.FreeCourierThreshold,
            transport.FreeCourierEnabled, transport.OfferTransportFallback, transport.FreeSettlementCodes,
            transport.ReturnInsideFee, transport.ReturnOutsideFee }
    });
}
