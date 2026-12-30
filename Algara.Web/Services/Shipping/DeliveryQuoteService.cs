using Algara.Data.Models;
using Algara.Web.Services.Cart;
using Algara.Web.Services.Shipping.Carriers;
using Microsoft.AspNetCore.DataProtection;

namespace Algara.Web.Services.Shipping;

public enum DeliveryMethod { Pickup = 0, OwnTransport = 1, EcontOffice = 2, EcontAddress = 3, SpeedyOffice = 4, SpeedyAddress = 5 }

// Derived by checkout from the chosen method and the applicable deposit policy.
// The default keeps the ordinary recipient-paid courier quote for existing callers.
public readonly record struct CourierPayment(bool Prepaid, decimal DepositPercent, decimal Received = 0m, decimal Services = 0m)
{
    public static decimal Minimum(decimal total, decimal percent) => Math.Ceiling(total * percent) / 100m;

    // A fixed customer charge can differ from the carrier's own tariff.
    internal decimal? AgreedDeliveryAmount { get; init; }

    // A confirmed order may have an approved shortfall. Only an increased
    // minimum (or a pending recheck) requires another advance before dispatch.
    internal decimal? PreviouslyApprovedMinimum { get; init; }

    internal decimal Collection(decimal total)
    {
        if (Prepaid) return 0m;
        var due = total + Services;
        var minimum = Minimum(due, DepositPercent);
        if (minimum <= PreviouslyApprovedMinimum) minimum = 0m;
        return Math.Max(0m, due - Math.Max(Received, minimum));
    }
}

public sealed record DeliveryQuote(decimal GoodsAmount, decimal DeliveryAmount, DateTimeOffset CalculatedAt,
    bool IsTest = false, CourierOffice? Office = null)
{
    public string? SettlementName { get; init; }
    public decimal ServicesAmount { get; init; }
    public decimal? CashOnDelivery { get; init; }
    public bool? RecipientPaysShipping { get; init; }
    public decimal Total => GoodsAmount + DeliveryAmount + ServicesAmount;
}
public sealed record DeliveryQuoteResult(DeliveryQuote? Quote = null, string? ErrorKey = null, string? TransportFallbackToken = null);
public sealed record DeliveryOptions(bool AllowOwnTransport, List<int> EnabledCouriers, bool EcontSandbox = false, bool CanOfferFallback = false);

public sealed class DeliveryQuoteService(IDeliverySettingsReader settings, ICourierGateway couriers,
    TimeProvider clock, ISettlementLookup directory, IHostEnvironment? environment = null, IDataProtectionProvider? protection = null)
{
    private readonly TransportFallback fallback = new(protection, clock);

    internal bool AllowsTestQuotes => environment?.IsDevelopment() == true;

    public static bool ValidPostalCode(string? value) => value is { Length: 4 } && value.All(char.IsAsciiDigit);
    public static bool IsOffice(DeliveryMethod method) => method is DeliveryMethod.EcontOffice or DeliveryMethod.SpeedyOffice;
    public static CourierProvider? Provider(DeliveryMethod method) => method switch
    {
        DeliveryMethod.EcontOffice or DeliveryMethod.EcontAddress => CourierProvider.Econt,
        DeliveryMethod.SpeedyOffice or DeliveryMethod.SpeedyAddress => CourierProvider.Speedy,
        _ => null
    };
    public static bool AllowsCourier(CartSnapshot cart) => cart.CanQuote && cart.Lines.All(x => !x.IndividualManufacture && x.Product is { AllowsCourier: true });
    public static bool AllowsOwnTransport(CartSnapshot cart) => cart.CanQuote && cart.Lines.Any(x => x.IndividualManufacture || x.Product is { AllowsCourier: false });
    public static bool TryBuildParcels(CartSnapshot cart, out IReadOnlyList<CourierParcel> parcels)
    {
        var result = new List<CourierParcel>();
        parcels = result;
        if (!AllowsCourier(cart)) return false;
        foreach (var line in cart.Lines)
        {
            if (!ProductShippingRules.TryGetParcels(line.Product!, out var packages) ||
                result.Count + (long)packages.Count * line.Entry.Quantity > CourierGateway.MaxQuoteParcels) return false;
            for (var unit = 0; unit < line.Entry.Quantity; unit++)
                result.AddRange(packages.Select(p => new CourierParcel(p.WeightKg, p.WidthCm, p.HeightCm, p.DepthCm)));
        }
        return result.Count > 0;
    }

    // Staff may need to populate the selector before they have added any products.
    public async Task<DeliveryOptions> ConfiguredOptionsAsync(CancellationToken ct = default)
        => await GetOptionsAsync(null, await settings.GetTransportAsync(ct) ?? new(), ct);

    public async Task<DeliveryOptions> OptionsAsync(CartSnapshot cart, CancellationToken ct = default,
        string? settlementCode = null, string? transportFallbackToken = null)
        => !cart.CanQuote ? new(false, []) : await GetOptionsAsync(cart, await settings.GetTransportAsync(ct) ?? new(),
            ct, settlementCode, transportFallbackToken);

    private async Task<DeliveryOptions> GetOptionsAsync(CartSnapshot? cart, TransportQuoteSettings transport,
        CancellationToken ct, string? settlementCode = null, string? transportFallbackToken = null)
    {
        var providers = new List<int>();
        var econtSandbox = false;
        IReadOnlyList<CourierParcel> parcels = [];
        if (cart == null || TryBuildParcels(cart, out parcels))
        {
            foreach (var provider in Enum.GetValues<CourierProvider>())
            {
                if (cart != null && !CourierGateway.SupportsParcelCount(provider, parcels.Count)) continue;
                var connection = await AvailableCourierAsync(provider, ct);
                if (connection == null) continue;
                providers.Add((int)provider);
                if (provider == CourierProvider.Econt) econtSandbox = connection.UseSandbox;
            }
        }
        var backup = TransportFallback.Enabled(transport);
        var canOfferFallback = cart != null && providers.Count != 0 && backup;
        var allowTransport = transport.Enabled && transport.IsConfigured &&
            (cart == null || AllowsOwnTransport(cart) ||
             (backup && (providers.Count == 0 || fallback.Matches(transportFallbackToken, cart, settlementCode, parcels))));
        return new(allowTransport, providers, econtSandbox, canOfferFallback);
    }

    private async Task<CourierConnection?> AvailableCourierAsync(CourierProvider provider, CancellationToken ct)
    {
        var connection = await settings.GetCourierAsync(provider, ct);
        if (connection == null || connection.Provider != provider) return null;
        // Apply the same gate to the picker, office lookup and final price, including direct POSTs.
        if (connection.UseSandbox && (provider != CourierProvider.Econt || !AllowsTestQuotes)) return null;
        return connection;
    }

    private async Task<SettlementMatch?> SelectedSettlementAsync(string? city, string? code, CancellationToken ct)
    {
        var match = await directory.LookupAsync(code, ct);
        city = city?.Trim();
        return match != null && (string.Equals(city, match.Place.Name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(city, match.Place.Label, StringComparison.OrdinalIgnoreCase)) ? match : null;
    }

    public async Task<DeliveryQuoteResult> CalculateAsync(CartSnapshot cart, DeliveryMethod method, string? city,
        string? postalCode, string? address, string? officeCode, CancellationToken ct = default,
        CourierPayment payment = default, string? settlementCode = null, string? transportFallbackToken = null)
    {
        if (!cart.CanQuote) return new(ErrorKey: "InvalidCart");
        if (!Enum.IsDefined(method)) return new(ErrorKey: "InvalidMethod");
        if (method == DeliveryMethod.Pickup) return Success(cart, 0m);
        var match = await SelectedSettlementAsync(city, settlementCode, ct);
        if (match == null) return new(ErrorKey: "InvalidAddress");
        var settlement = match.Place;
        postalCode = postalCode?.Trim(); address = address?.Trim(); officeCode = officeCode?.Trim();
        if (IsOffice(method))
        {
            if (string.IsNullOrWhiteSpace(officeCode) || officeCode.Length > 40 || officeCode.Any(char.IsControl))
                return new(ErrorKey: "ChooseOffice");
        }
        else if ((!string.IsNullOrEmpty(postalCode) && !ValidPostalCode(postalCode)) ||
            (method != DeliveryMethod.OwnTransport && string.IsNullOrEmpty(address)) ||
            address is { Length: > 500 } || address?.Any(char.IsControl) == true)
            return new(ErrorKey: "InvalidAddress");
        if (method == DeliveryMethod.OwnTransport)
        {
            var transport = await settings.GetTransportAsync(ct) ?? new();
            if (!transport.Enabled || !transport.IsConfigured) return new(ErrorKey: "TransportUnavailable");
            if (!(await GetOptionsAsync(cart, transport, ct, settlement.Code, transportFallbackToken)).AllowOwnTransport)
                return new(ErrorKey: "OwnTransportNotAllowed");
            return Success(cart, transport.IsFree(settlement.Code) ? 0m : transport.OutsideFee, settlement.Name);
        }
        if (!AllowsCourier(cart)) return new(ErrorKey: "CourierNotAllowed");
        if (!IsOffice(method) && string.IsNullOrEmpty(postalCode) &&
            !match.MatchesOffice(settlement.Name))
            return new(ErrorKey: "PostalCodeRequired");
        if (payment.DepositPercent is < 0 or > 100) return new(ErrorKey: "InvalidMethod");
        if (!TryBuildParcels(cart, out var parcels)) return new(ErrorKey: "IncompleteParcels");
        var provider = Provider(method)!.Value;
        if (!CourierGateway.SupportsParcelCount(provider, parcels.Count)) return new(ErrorKey: "UnsupportedParcels");
        var connection = await AvailableCourierAsync(provider, ct);
        if (connection == null) return new(ErrorKey: "CourierUnavailable");
        var rates = await settings.GetTransportAsync(ct) ?? new();
        var free = rates.FreeCourierEnabled && cart.GoodsSubtotal > rates.FreeCourierThreshold;
        var courierDestination = new CourierDestination(settlement.Name, IsOffice(method) ? string.Empty : postalCode ?? string.Empty,
            IsOffice(method) ? officeCode : null, IsOffice(method) ? null : address) { SettlementCode = settlement.Code };
        var result = await QuoteCourierAsync(connection, courierDestination, parcels, cart.GoodsSubtotal, payment, free, ct);
        if (result.ErrorKey == "UnsupportedParcels")
            return result with { TransportFallbackToken = fallback.Issue(cart, settlement.Code, parcels, rates) };
        return result;
    }

    private async Task<DeliveryQuoteResult> QuoteCourierAsync(CourierConnection connection, CourierDestination destination,
        IReadOnlyList<CourierParcel> parcels, decimal goods, CourierPayment payment, bool free, CancellationToken ct)
    {
        // After any advance the shop pays the carrier and bills delivery in the order.
        // Otherwise the recipient pays any non-free transport separately from COD.
        var senderPays = free || payment.AgreedDeliveryAmount.HasValue ||
            payment.Prepaid || payment.DepositPercent > 0 || payment.Received > 0;
        var request = new CourierQuoteRequest(destination, parcels, goods, senderPays)
        {
            CashOnDelivery = payment.Collection(goods + (payment.AgreedDeliveryAmount ?? 0m))
        };

        // A COD surcharge can change the fee, which in turn changes the minimum deposit.
        // Only accept a price quoted with the exact collection amount we will display.
        const int maxQuotes = 4;
        for (var attempt = 0; attempt < maxQuotes; attempt++)
        {
            var result = await couriers.CalculateAsync(connection, request, ct);
            if (!result.Success || result.AmountEur is null or < 0) return new(ErrorKey: result.ErrorCode switch
            {
                CourierErrorCode.InvalidDestination => "InvalidDestination",
                CourierErrorCode.UnsupportedParcels => "UnsupportedParcels",
                CourierErrorCode.CashOnDeliveryLimit => "CashOnDeliveryLimit",
                _ => "CourierFailed"
            });
            var fee = payment.AgreedDeliveryAmount ?? (free ? 0m : result.AmountEur.Value);
            var collection = payment.Collection(goods + (senderPays ? fee : 0m));
            if (collection == request.CashOnDelivery)
                return new(new DeliveryQuote(goods, fee, clock.GetUtcNow(), IsTest: connection.UseSandbox, Office: result.Office)
                    { SettlementName = destination.City, ServicesAmount = payment.Services,
                        CashOnDelivery = collection, RecipientPaysShipping = !senderPays });
            request = request with { CashOnDelivery = collection };
        }
        return new(ErrorKey: "CourierFailed");
    }

    public async Task<CourierOfficeResult> OfficesAsync(CartSnapshot cart, DeliveryMethod method, string? city,
        CancellationToken ct = default, string? settlementCode = null)
    {
        if (!IsOffice(method) || !AllowsCourier(cart) ||
            await SelectedSettlementAsync(city, settlementCode, ct) is not { Place: var settlement })
            return CourierOfficeResult.Failure(CourierErrorCode.InvalidDestination);
        var provider = Provider(method)!.Value;
        if (!TryBuildParcels(cart, out var parcels) || !CourierGateway.SupportsParcelCount(provider, parcels.Count))
            return CourierOfficeResult.Failure(CourierErrorCode.UnsupportedParcels);
        var connection = await AvailableCourierAsync(provider, ct);
        if (connection == null) return CourierOfficeResult.Failure(CourierErrorCode.NotConfigured);
        // An office lookup has no parcel details and cannot establish a shipment refusal.
        return await couriers.GetOfficesAsync(connection, settlement.Name, ct, settlement.Code);
    }

    private DeliveryQuoteResult Success(CartSnapshot cart, decimal amount, string? settlementName = null) =>
        new(new DeliveryQuote(cart.GoodsSubtotal, amount, clock.GetUtcNow()) { SettlementName = settlementName });
}
