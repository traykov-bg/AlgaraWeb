using Algara.Identity.Authorization;
using Algara.Web.ViewModels.Admin;
using System.Text.Json;

namespace Algara.Web.Helpers;

public static class AccessHistoryDisplay
{
    public static string ActionLabel(string action) => action switch
    {
        "RoleCreated" => "Създадена роля",
        "RoleAssigned" => "Добавена роля",
        "RoleRemoved" => "Отнета роля",
        "RolePermissionsChanged" => "Променени права",
        "AccountDeactivated" => "Изтрит профил",
        "AdminBootstrapped" => "Начален администратор",
        "DeliveryTimingSaved" => "Променени срокове за изработка и доставка",
        "OrderAutomationSaved" => "Променени автоматични действия по поръчки",
        _ => action
    };

    public static string Snapshot(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return Describe(document.RootElement);
        }
        catch (JsonException) { return "Недостъпни подробности"; }
    }

    private static string Describe(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            var values = element.EnumerateArray().Select(Describe).ToArray();
            return values.Length == 0 ? "Няма" : string.Join("; ", values);
        }
        if (element.ValueKind == JsonValueKind.String)
        {
            var value = element.GetString() ?? string.Empty;
            var permission = PermissionCatalog.Find(value);
            return permission == null ? AdminAccessFormViewModel.RoleLabel(value) : $"{permission.Module}: {permission.Name}";
        }
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("IsActive", out var active))
        {
            var status = active.GetBoolean() ? "Активен профил" : "Изтрит профил";
            return element.TryGetProperty("Roles", out var roles) ? $"{status}. Роли: {Describe(roles)}" : status;
        }
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty("ManufacturingDays", out var make) && make.ValueKind == JsonValueKind.Number &&
            element.TryGetProperty("TransportDays", out var transport) && transport.ValueKind == JsonValueKind.Number &&
            element.TryGetProperty("CourierDays", out var courier) && courier.ValueKind == JsonValueKind.Number &&
            element.TryGetProperty("PickupDays", out var pickup) && pickup.ValueKind == JsonValueKind.Number &&
            element.TryGetProperty("Saturday", out var saturday) && saturday.ValueKind is JsonValueKind.True or JsonValueKind.False &&
            element.TryGetProperty("ClosedDates", out var days) && days.ValueKind == JsonValueKind.String)
        {
            var week = saturday.GetBoolean() ? "понеделник – събота" : "понеделник – петък";
            var closed = days.GetString();
            return $"Работни дни за изработка {make}, транспорт {transport}, куриер {courier}, вземане {pickup}. " +
                $"Работна седмица {week}. Почивни дати {(string.IsNullOrEmpty(closed) ? "няма" : closed.Replace(",", ", "))}.";
        }
        return "—";
    }
}
