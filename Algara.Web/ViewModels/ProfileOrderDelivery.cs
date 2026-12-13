using System.Text.Json;
using Algara.Web.Services.Shipping;

namespace Algara.Web.ViewModels;

// Only fields displayed in the customer's order summary are read from the saved quote.
public sealed record ProfileOrderDelivery(
    DeliveryMethod? Method, string? City, string? PostalCode, string? Address, string? AddressDetails,
    string? ResolvedAddress, ProfileDeliveryOffice? Office, bool IsTest)
{
    public static ProfileOrderDelivery? Read(string? snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot)) return null;
        try
        {
            var delivery = JsonSerializer.Deserialize<ProfileOrderDelivery>(snapshot);
            return delivery?.Method is { } method && Enum.IsDefined(method) ? delivery : null;
        }
        catch (JsonException)
        {
            // A legacy or incomplete destination must not hide the rest of the order.
            return null;
        }
    }
}

public sealed record ProfileDeliveryOffice(string? Name, string? Address);
