using System.Text.Json;
using Algara.Web.Services.Shipping;

namespace Algara.Web.Services;

public static class OrderSnapshotJson
{
    public static JsonElement Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return default;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : default;
        }
        catch (JsonException) { return default; }
    }

    public static JsonElement Field(this JsonElement source, string key) =>
        source.ValueKind == JsonValueKind.Object && source.TryGetProperty(key, out var value) ? value : default;

    public static string? Text(this JsonElement source, string key) =>
        source.Field(key) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    public static DeliveryMethod? Method(this JsonElement source) =>
        source.Field("Method") is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var method) &&
        Enum.IsDefined((DeliveryMethod)method) ? (DeliveryMethod)method : null;
}
