using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace Algara.Web.Services.Checkout;

internal static class DeliverySnapshotJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    };

    public static string Serialize<T>(T snapshot) => JsonSerializer.Serialize(snapshot, Options);
}
