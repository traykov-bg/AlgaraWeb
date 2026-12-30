using System.Security.Cryptography;
using System.Text.Json;
using Algara.Web.Services.Cart;
using Algara.Web.Services.Shipping.Carriers;
using Microsoft.AspNetCore.DataProtection;

namespace Algara.Web.Services.Shipping;

// A rejected carrier quote is not itself a delivery price. This short-lived grant
// lets the customer request a new price for our own transport to the same locality.
internal sealed class TransportFallback(IDataProtectionProvider? protection, TimeProvider clock)
{
    private readonly IDataProtector? protector = protection?.CreateProtector("Algara.Delivery.TransportFallback.v2");
    private sealed record Grant(string Shipment, DateTimeOffset Expires);

    internal static bool Enabled(TransportQuoteSettings transport) =>
        transport.Enabled && transport.IsConfigured && transport.OfferTransportFallback;

    private static string Shipment(CartSnapshot cart, string code, IReadOnlyList<CourierParcel> parcels) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            code,
            lines = cart.Lines.Select(l => new { l.Entry.ProductN, l.Entry.VariantN, l.Entry.Quantity, l.UnitPrice }),
            parcels
        })));

    internal string? Issue(CartSnapshot cart, string code, IReadOnlyList<CourierParcel> parcels,
        TransportQuoteSettings transport)
    {
        if (protector == null || !Enabled(transport)) return null;
        return protector.Protect(JsonSerializer.Serialize(new Grant(Shipment(cart, code, parcels),
            clock.GetUtcNow().AddMinutes(30))));
    }

    internal bool Matches(string? token, CartSnapshot cart, string? code, IReadOnlyList<CourierParcel> parcels)
    {
        if (protector == null || token is not { Length: > 0 and <= 1024 } || code == null || parcels.Count == 0) return false;
        try
        {
            var grant = JsonSerializer.Deserialize<Grant>(protector.Unprotect(token));
            return grant != null && grant.Expires > clock.GetUtcNow() && grant.Shipment == Shipment(cart, code, parcels);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            return false;
        }
    }
}
