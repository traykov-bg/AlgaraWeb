using Algara.Data.Models;
using Algara.Data.Repositories;
using Algara.Web.Controllers;
using Algara.Web.Services.Cart;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Shipping;
using Algara.Web.Services.Shipping.Carriers;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;
using Moq;

namespace Algara.UnitTests.Services;

public class DeliveryQuoteTests
{
    private const string PlovdivCode = "56784";
    private const string SofiaCode = "68134";

    [Theory]
    [InlineData("100", false, "8.75")]
    [InlineData("100.01", true, "0")]
    [InlineData("99.99", false, "8.75")]
    public async Task FreeCourierThresholdUsesGoodsOnlyAndIsStrictlyAboveOneHundred(string goodsText, bool senderPays, string deliveryText)
    {
        var goods = decimal.Parse(goodsText, System.Globalization.CultureInfo.InvariantCulture);
        var expected = decimal.Parse(deliveryText, System.Globalization.CultureInfo.InvariantCulture);
        var fixture = new Fixture(); fixture.ConfigureCourier();
        CourierQuoteRequest? request = null;
        fixture.Couriers.Setup(c => c.CalculateAsync(It.IsAny<CourierConnection>(), It.IsAny<CourierQuoteRequest>(), It.IsAny<CancellationToken>()))
            .Callback<CourierConnection, CourierQuoteRequest, CancellationToken>((_, value, _) => request = value)
            .ReturnsAsync(new CourierQuoteResult(true, 8.75m));
        var result = await fixture.Service.CalculateAsync(Cart(Product(goods)), DeliveryMethod.SpeedyAddress, "Пловдив", "4000", "Test street 1", null, settlementCode: PlovdivCode);
        Assert.Null(result.ErrorKey);
        Assert.Equal(expected, result.Quote!.DeliveryAmount);
        Assert.Equal(goods + expected, result.Quote.Total);
        Assert.Equal(goods, request!.GoodsAmount);
        Assert.Equal(PlovdivCode, request.Destination.SettlementCode);
        Assert.Equal("Пловдив", request.Destination.City);
        Assert.Equal("4000", request.Destination.PostalCode);
        Assert.Equal(senderPays, request.SenderPays);
        Assert.Equal(!senderPays, result.Quote!.RecipientPaysShipping);
        Assert.Equal(goods, request.CashOnDelivery);
        Assert.Equal(goods, result.Quote.CashOnDelivery);
    }

    [Theory]
    [InlineData(true, 0, 100, 0, 875)]
    [InlineData(true, 50, 80, 0, 875)]
    [InlineData(true, 50, 360, 0, 0)]
    [InlineData(false, 100, 80, 0, 875)]
    [InlineData(false, 50, 360, 18000, 0)]
    public async Task PrepaidAndFreeDeliveryOrdersUseOnlyTheRemainingCollection(bool prepaid,
        int percent, int goods, int collectionCents, int deliveryCents)
    {
        var fixture = new Fixture(); fixture.ConfigureCourier();
        var requests = new List<CourierQuoteRequest>();
        fixture.Couriers.Setup(c => c.CalculateAsync(It.IsAny<CourierConnection>(),
                It.IsAny<CourierQuoteRequest>(), It.IsAny<CancellationToken>()))
            .Callback<CourierConnection, CourierQuoteRequest, CancellationToken>((_, request, _) => requests.Add(request))
            .ReturnsAsync(new CourierQuoteResult(true, 8.75m));
        var result = await fixture.Service.CalculateAsync(Cart(Product(goods)), DeliveryMethod.SpeedyAddress,
            "Пловдив", "4000", "Street 1", null, payment: new(prepaid, percent), settlementCode: PlovdivCode);
        var request = Assert.Single(requests);
        Assert.True(request.SenderPays);
        Assert.Equal((decimal)goods, request.GoodsAmount);
        Assert.Equal(collectionCents / 100m, request.CashOnDelivery);
        Assert.Equal(request.CashOnDelivery, result.Quote!.CashOnDelivery);
        Assert.Equal(deliveryCents / 100m, result.Quote.DeliveryAmount);
        Assert.Equal(goods + deliveryCents / 100m, result.Quote.Total);
    }

    [Theory]
    [InlineData(650, 50, 0, 0, 70000, true)]
    [InlineData(650, 50, 50, 0, 35000, true)]
    [InlineData(650, 50, 50, 400, 30000, true)]
    [InlineData(80, 50, 0, 0, 13000, false)]
    [InlineData(80, 10, 50, 0, 4937, true)]
    [InlineData(80, 10, 0, 20, 7875, true)]
    public async Task ServicesEnterCollectionAndDepositButNotFreeShippingThreshold(
        int goods, int service, int rate, int received, int collectionCents, bool senderPays)
    {
        var fixture = new Fixture(); fixture.ConfigureCourier();
        var requests = new List<CourierQuoteRequest>();
        fixture.Couriers.Setup(c => c.CalculateAsync(It.IsAny<CourierConnection>(),
                It.IsAny<CourierQuoteRequest>(), It.IsAny<CancellationToken>()))
            .Callback<CourierConnection, CourierQuoteRequest, CancellationToken>((_, request, _) => requests.Add(request))
            .ReturnsAsync(new CourierQuoteResult(true, 8.75m));
        var result = await fixture.Service.CalculateAsync(Cart(Product(goods)), DeliveryMethod.EcontAddress,
            "Пловдив", "4000", "Street 1", null, payment: new(false, rate, received, service), settlementCode: PlovdivCode);
        var quote = Assert.IsType<DeliveryQuote>(result.Quote);
        Assert.Equal(goods + service + (goods > 100 ? 0m : 8.75m), quote.Total);
        Assert.Equal(!senderPays, quote.RecipientPaysShipping);
        Assert.All(requests, r => Assert.Equal(senderPays, r.SenderPays));
        Assert.Equal(collectionCents / 100m, requests.Last().CashOnDelivery);
        Assert.Equal(requests.Last().CashOnDelivery, quote.CashOnDelivery);
    }

    [Theory]
    [InlineData(80, 0, false, 4500)]
    [InlineData(80, 5, false, 4750)]
    [InlineData(650, 5, false, 33250)]
    [InlineData(650, 5, true, 0)]
    public async Task AgreedDeliveryReplacesTariffOnceForTheCustomer(int goods, int delivery, bool bank, int cents)
    {
        var fixture = new Fixture(); fixture.ConfigureCourier();
        var requests = new List<CourierQuoteRequest>();
        fixture.Couriers.Setup(c => c.CalculateAsync(It.IsAny<CourierConnection>(),
                It.IsAny<CourierQuoteRequest>(), It.IsAny<CancellationToken>()))
            .Callback<CourierConnection, CourierQuoteRequest, CancellationToken>((_, request, _) => requests.Add(request))
            .ReturnsAsync(new CourierQuoteResult(true, 8.75m));
        var policy = new CheckoutPaymentPolicy(true, 50m, false, true, true, "v1", 1);
        var payment = policy.Courier(bank ? CheckoutPayment.Transfer : CheckoutPayment.Receipt, 10m, delivery);
        var result = await fixture.Service.CalculateAsync(Cart(Product(goods)), DeliveryMethod.SpeedyAddress,
            "Пловдив", "4000", "Street 1", null, payment: payment, settlementCode: PlovdivCode);
        var request = Assert.Single(requests);
        Assert.True(request.SenderPays);
        Assert.Equal(cents / 100m, request.CashOnDelivery);
        Assert.Equal((decimal)delivery, result.Quote!.DeliveryAmount);
        Assert.Equal((decimal)(goods + 10 + delivery), result.Quote.Total);
        Assert.Equal(request.CashOnDelivery, result.Quote.CashOnDelivery);
    }

    [Theory]
    [InlineData(DeliveryMethod.EcontOffice)]
    [InlineData(DeliveryMethod.SpeedyOffice)]
    public async Task PaidDeliveryDepositIncludesTransportOnceAndUsesFinalCarrierSurcharge(DeliveryMethod method)
    {
        var fixture = new Fixture(); fixture.ConfigureCourier();
        var office = new CourierOffice("7", "Verified", "Пловдив", "Street 1");
        var requests = new List<CourierQuoteRequest>();
        fixture.Couriers.Setup(c => c.CalculateAsync(It.IsAny<CourierConnection>(),
                It.IsAny<CourierQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CourierConnection _, CourierQuoteRequest request, CancellationToken _) =>
            {
                requests.Add(request);
                var price = request.CashOnDelivery == 40m ? 8.75m : 8.79m;
                return new CourierQuoteResult(true, price, Office: office);
            });
        var result = await fixture.Service.CalculateAsync(Cart(Product(40m), 2), method,
            "Пловдив", null, null, "7", payment: new(false, 50), settlementCode: PlovdivCode);
        Assert.Equal(new[] { 40m, 44.37m, 44.39m }, requests.Select(r => r.CashOnDelivery));
        Assert.All(requests, r => { Assert.True(r.SenderPays); Assert.Equal(2, r.Parcels.Count); });
        Assert.Equal(88.79m, result.Quote!.Total);
        Assert.Equal(44.39m, result.Quote.CashOnDelivery);
        Assert.False(result.Quote.RecipientPaysShipping);
        Assert.Equal(result.Quote.Total, 44.40m + result.Quote.CashOnDelivery);
        Assert.Same(office, result.Quote.Office);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InconsistentOrFailedRequotesNeverReturnAnEarlierPrice(bool fail)
    {
        var fixture = new Fixture(); fixture.ConfigureCourier();
        fixture.ConfigureTransport(new(FreeSettlementCodes: PlovdivCode));
        var calls = 0;
        fixture.Couriers.Setup(c => c.CalculateAsync(It.IsAny<CourierConnection>(),
                It.IsAny<CourierQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ++calls == 2 && fail
                ? CourierQuoteResult.Failure(CourierErrorCode.Unavailable)
                : new CourierQuoteResult(true, calls % 2 == 0 ? 8m : 10m));
        var result = await fixture.Service.CalculateAsync(Cart(Product(80m)), DeliveryMethod.SpeedyAddress,
            "Пловдив", "4000", "Street 1", null, payment: new(false, 50), settlementCode: PlovdivCode);
        Assert.Null(result.Quote);
        Assert.Equal("CourierFailed", result.ErrorKey);
        Assert.Null(result.TransportFallbackToken);
        Assert.InRange(calls, 2, 4);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public async Task InvalidDepositRateCannotIssueCourierRequest(int percent)
    {
        var fixture = new Fixture();
        var result = await fixture.Service.CalculateAsync(Cart(Product(80m)), DeliveryMethod.SpeedyAddress,
            "Пловдив", "4000", "Street 1", null, payment: new(false, percent), settlementCode: PlovdivCode);
        Assert.Null(result.Quote);
        Assert.Equal("InvalidMethod", result.ErrorKey);
        fixture.Settings.VerifyNoOtherCalls();
        fixture.Couriers.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task FailedCourierLookupDoesNotBecomeFreeEvenAboveThreshold()
    {
        var fixture = new Fixture(); fixture.ConfigureCourier();
        fixture.Couriers.Setup(c => c.CalculateAsync(It.IsAny<CourierConnection>(), It.IsAny<CourierQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CourierQuoteResult.Failure(CourierErrorCode.Unavailable));
        var result = await fixture.Service.CalculateAsync(Cart(Product(200)), DeliveryMethod.SpeedyOffice, "Пловдив", null, null, "7", settlementCode: PlovdivCode);
        Assert.Null(result.Quote);
        Assert.Equal("CourierFailed", result.ErrorKey);
    }

    [Fact]
    public async Task InvalidOfficeIsNotReportedAsAQuote()
    {
        var fixture = new Fixture(); fixture.ConfigureCourier();
        fixture.Couriers.Setup(c => c.CalculateAsync(It.IsAny<CourierConnection>(), It.IsAny<CourierQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CourierQuoteResult.Failure(CourierErrorCode.InvalidDestination));
        var result = await fixture.Service.CalculateAsync(Cart(Product()), DeliveryMethod.SpeedyOffice, "Пловдив", null, null, "forged-office", settlementCode: PlovdivCode);
        Assert.Null(result.Quote);
        Assert.Equal("InvalidDestination", result.ErrorKey);
    }

    [Fact]
    public void ParcelListRepeatsEveryPackageForEveryActualItem()
    {
        var product = Product();
        product.ShippingParcels.Add(new() { ProductN = 1, Position = 2, WeightKg = 0.325m, WidthCm = 10, HeightCm = 20, DepthCm = 30 });
        Assert.True(DeliveryQuoteService.TryBuildParcels(Cart(product, 3), out var parcels));
        Assert.Equal(6, parcels.Count);
        Assert.Equal(3, parcels.Count(p => p.WeightKg == 2.5m));
        Assert.Equal(3, parcels.Count(p => p.WeightKg == 0.325m));
        Assert.All(parcels.Where(p => p.WeightKg == 0.325m), p => Assert.Equal(30m, p.DepthCm));
    }

    [Fact]
    public async Task MixedCartWithOneNonCourierProductBlocksCourierForTheWholeCart()
    {
        var large = Product(); large.N = 2; large.AllowsCourier = false;
        var cart = new CartSnapshot { Lines = [Line(Product()), Line(large)] };
        var fixture = new Fixture();
        Assert.False(DeliveryQuoteService.AllowsCourier(cart));
        var result = await fixture.Service.CalculateAsync(cart, DeliveryMethod.EcontOffice, "Пловдив", null, null, "7", settlementCode: PlovdivCode);
        Assert.Equal("CourierNotAllowed", result.ErrorKey);
        Assert.Null(result.Quote);
        fixture.Couriers.VerifyNoOtherCalls();
        fixture.Settings.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task MissingPackageDataDoesNotFallBackToCatalogDimensionsOrZero()
    {
        var product = Product(); product.ShippingParcels.Clear();
        product.WidthCm = 10; product.HeightCm = 10; product.DepthCm = 10;
        var fixture = new Fixture();
        var result = await fixture.Service.CalculateAsync(Cart(product), DeliveryMethod.SpeedyAddress, "Пловдив", "4000", "Street 1", null, settlementCode: PlovdivCode);
        Assert.Equal("IncompleteParcels", result.ErrorKey);
        Assert.Null(result.Quote);
        fixture.Couriers.VerifyNoOtherCalls();
        fixture.Settings.VerifyNoOtherCalls();
    }

    [Fact]
    public void CourierRequestSizeIsBoundedBeforeCallingTheGateway()
    {
        var product = Product(); product.ShippingParcels.Clear();
        for (var index = 1; index <= 50; index++)
            product.ShippingParcels.Add(new() { ProductN = 1, Position = index, WeightKg = 1, WidthCm = 10, HeightCm = 10, DepthCm = 10 });
        Assert.False(DeliveryQuoteService.TryBuildParcels(Cart(product, 11), out _));
        Assert.True(DeliveryQuoteService.TryBuildParcels(Cart(product, 10), out var parcels));
        Assert.Equal(CourierGateway.MaxQuoteParcels, parcels.Count);
    }

    [Fact]
    public async Task PickupWorksForLargeFurnitureWithoutShippingSettingsOrPackages()
    {
        var product = Product(); product.AllowsCourier = false; product.ShippingParcels.Clear();
        var fixture = new Fixture();
        var result = await fixture.Service.CalculateAsync(Cart(product), DeliveryMethod.Pickup, null, null, null, null);
        Assert.Equal(0m, result.Quote!.DeliveryAmount);
        Assert.Equal(product.Price, result.Quote.Total);
        Assert.False(result.Quote.IsTest);
        fixture.Settings.VerifyNoOtherCalls(); fixture.Couriers.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(6)]
    [InlineData(int.MaxValue)]
    public async Task InvalidDeliveryMethodsAreRejected(int method)
    {
        var fixture = new Fixture();
        var result = await fixture.Service.CalculateAsync(Cart(Product()), (DeliveryMethod)method, "Пловдив", "4000", "Street", null, settlementCode: PlovdivCode);
        Assert.Equal("InvalidMethod", result.ErrorKey);
        Assert.Null(result.Quote);
        fixture.Settings.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(null, "4000", "Street")]
    [InlineData("X", "4000", "Street")]
    [InlineData("Пловдив", "invalid", "Street")]
    [InlineData("Пловдив", "4000", null)]
    [InlineData("Пловдив\nOther", "4000", "Street")]
    public async Task InvalidAddressCannotStartAnExternalRequest(string? city, string? post, string? address)
    {
        var fixture = new Fixture();
        var result = await fixture.Service.CalculateAsync(Cart(Product()), DeliveryMethod.SpeedyAddress, city, post, address, null, settlementCode: PlovdivCode);
        Assert.Equal("InvalidAddress", result.ErrorKey);
        fixture.Settings.VerifyNoOtherCalls(); fixture.Couriers.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task EmptyOrUnresolvedCartCannotBeQuotedEvenForPickup()
    {
        var fixture = new Fixture();
        Assert.Equal("InvalidCart", (await fixture.Service.CalculateAsync(new(), DeliveryMethod.Pickup, null, null, null, null)).ErrorKey);
        var unknown = Product(); unknown.StockQuantity = null;
        Assert.Equal("InvalidCart", (await fixture.Service.CalculateAsync(Cart(unknown), DeliveryMethod.Pickup, null, null, null, null)).ErrorKey);
        fixture.Settings.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task MissingCourierConfigurationIsAnExplicitFailure()
    {
        var fixture = new Fixture();
        fixture.Settings.Setup(s => s.GetCourierAsync(CourierProvider.Speedy, It.IsAny<CancellationToken>())).ReturnsAsync((CourierConnection?)null);
        var result = await fixture.Service.CalculateAsync(Cart(Product()), DeliveryMethod.SpeedyOffice, "Пловдив", null, null, "7", settlementCode: PlovdivCode);
        Assert.Equal("CourierUnavailable", result.ErrorKey);
        Assert.Null(result.Quote);
        fixture.Couriers.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true, 200, 200, false)]
    [InlineData(true, 200, 201, true)]
    [InlineData(true, 60, 61, true)]
    [InlineData(false, 60, 500, false)]
    public async Task CourierThresholdAndSwitchAreIndependentOfOwnTransport(bool enabled, int threshold, int goods, bool free)
    {
        var fixture = new Fixture();
        fixture.ConfigureCourier();
        fixture.ConfigureTransport(new(Enabled: false, FreeCourierEnabled: enabled, FreeCourierThreshold: threshold));
        fixture.Couriers.Setup(c => c.CalculateAsync(It.IsAny<CourierConnection>(),
                It.Is<CourierQuoteRequest>(r => r.SenderPays == free && r.Destination.PostalCode == ""),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CourierQuoteResult(true, 8.75m));
        var result = await fixture.Service.CalculateAsync(Cart(Product(goods)), DeliveryMethod.SpeedyAddress,
            "Пловдив", null, "Street 1", null, settlementCode: PlovdivCode);
        Assert.Equal(free ? 0m : 8.75m, result.Quote!.DeliveryAmount);
        Assert.Equal(!free, result.Quote.RecipientPaysShipping);
    }

    [Theory]
    [InlineData(PlovdivCode, null, null, 0)]
    [InlineData(PlovdivCode, "", "Street 1", 0)]
    [InlineData(PlovdivCode, "8001", "Street 1", 0)]
    [InlineData(SofiaCode, "4000", "Street 1", 12750)]
    [InlineData(SofiaCode, null, null, 12750)]
    public async Task OwnTransportUsesOnlySelectedSettlementAndConfiguredFee(string code, string? post,
        string? address, int cents)
    {
        var fixture = new Fixture();
        fixture.ConfigureTransport(new(OutsideFee: 127.50m, FreeSettlementCodes: PlovdivCode));
        var city = TestSettlements.Find(code)!.Label;
        var result = await fixture.Service.CalculateAsync(Cart(LargeProduct(5000)), DeliveryMethod.OwnTransport,
            city, post, address, null, settlementCode: code);
        Assert.Null(result.ErrorKey);
        Assert.Equal(cents / 100m, result.Quote!.DeliveryAmount);
        Assert.Equal(5000m + cents / 100m, result.Quote.Total);
        Assert.False(result.Quote.IsTest);
        fixture.Couriers.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(DeliveryMethod.EcontAddress)]
    [InlineData(DeliveryMethod.SpeedyAddress)]
    public async Task HomonymousSettlementsNeedAPostalCodeForCourierAddressOnly(DeliveryMethod method)
    {
        const string code = "00014";
        const string city = "Абланица";
        var fixture = new Fixture();
        var result = await fixture.Service.CalculateAsync(Cart(Product()), method, city, null, "Street 1", null,
            settlementCode: code);
        Assert.Equal("PostalCodeRequired", result.ErrorKey);
        fixture.Settings.VerifyNoOtherCalls();
        fixture.Couriers.VerifyNoOtherCalls();

        fixture.ConfigureCourier();
        fixture.Couriers.Setup(c => c.CalculateAsync(It.IsAny<CourierConnection>(),
                It.Is<CourierQuoteRequest>(r => r.Destination.SettlementCode == code && r.Destination.PostalCode == "1234"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CourierQuoteResult(true, 7m));
        result = await fixture.Service.CalculateAsync(Cart(Product()), method, city, "1234", "Street 1", null,
            settlementCode: code);
        Assert.Equal(7m, result.Quote!.DeliveryAmount);

        fixture.ConfigureTransport(new(FreeSettlementCodes: code));
        foreach (var (selected, expectedFee) in new[] { (code, 0m), ("00028", 100m) })
        {
            var own = await fixture.Service.CalculateAsync(Cart(LargeProduct()), DeliveryMethod.OwnTransport,
                city, null, null, null, settlementCode: selected);
            Assert.Equal(expectedFee, own.Quote!.DeliveryAmount);
        }
    }

    [Theory]
    [InlineData(false, PlovdivCode)]
    [InlineData(true, "")]
    [InlineData(false, "")]
    public async Task OwnTransportRequiresAnEnabledAndConfiguredList(bool enabled, string codes)
    {
        var fixture = new Fixture();
        fixture.ConfigureTransport(new(Enabled: enabled, FreeSettlementCodes: codes));
        var cart = Cart(LargeProduct());
        var options = await fixture.Service.OptionsAsync(cart);
        Assert.False(options.AllowOwnTransport);
        Assert.Empty(options.EnabledCouriers);
        var result = await fixture.Service.CalculateAsync(cart, DeliveryMethod.OwnTransport,
            "Пловдив", "4000", "Street 1", null, settlementCode: PlovdivCode);
        Assert.Equal("TransportUnavailable", result.ErrorKey);
        Assert.Null(result.Quote);
        fixture.Couriers.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("invalid")]
    [InlineData(SofiaCode)]
    public async Task EveryDeliveryAndOfficeLookupRequiresMatchingLocalSettlement(string? invalidCode)
    {
        var fixture = new Fixture();
        foreach (var method in Enum.GetValues<DeliveryMethod>().Where(m => m != DeliveryMethod.Pickup))
        {
            var cart = Cart(method == DeliveryMethod.OwnTransport ? LargeProduct() : Product());
            var result = await fixture.Service.CalculateAsync(cart, method, "Пловдив", "4000", "Street 1", "7",
                settlementCode: invalidCode);
            Assert.Equal("InvalidAddress", result.ErrorKey);
            Assert.Null(result.Quote);
            if (DeliveryQuoteService.IsOffice(method))
            {
                var offices = await fixture.Service.OfficesAsync(cart, method, "Пловдив", settlementCode: invalidCode);
                Assert.Equal(CourierErrorCode.InvalidDestination, offices.ErrorCode);
            }
        }
        fixture.Settings.VerifyNoOtherCalls();
        fixture.Couriers.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("123")]
    [InlineData("12345")]
    [InlineData("١٢٣٤")]
    [InlineData("12.4")]
    public async Task AddressQuotesRejectMalformedPostalCodeBeforeAnyLookup(string postalCode)
    {
        var fixture = new Fixture();
        foreach (var method in new[] { DeliveryMethod.OwnTransport, DeliveryMethod.SpeedyAddress, DeliveryMethod.EcontAddress })
        {
            var cart = Cart(method == DeliveryMethod.OwnTransport ? LargeProduct() : Product());
            var result = await fixture.Service.CalculateAsync(cart, method, "Пловдив", postalCode, "Street 1", null,
                settlementCode: PlovdivCode);
            Assert.Equal("InvalidAddress", result.ErrorKey);
        }
        fixture.Settings.VerifyNoOtherCalls();
        fixture.Couriers.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task EmptyCartDoesNotOfferDelivery()
    {
        var fixture = new Fixture();
        var options = await fixture.Service.OptionsAsync(new());
        Assert.False(options.AllowOwnTransport);
        Assert.Empty(options.EnabledCouriers);
        fixture.Settings.VerifyNoOtherCalls();
        fixture.Couriers.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("Development", true)]
    [InlineData("development", true)]
    [InlineData("Staging", false)]
    [InlineData("Production", false)]
    public async Task OnlyDevelopmentAllowsEcontTestPricesAndOffices(string environment, bool allow)
    {
        var fixture = new Fixture();
        fixture.ConfigureCourier(useSandbox: true);
        fixture.ConfigureTransport(new(FreeSettlementCodes: PlovdivCode));
        var host = Mock.Of<Microsoft.Extensions.Hosting.IHostEnvironment>(e => e.EnvironmentName == environment);
        var delivery = new DeliveryQuoteService(fixture.Settings.Object, fixture.Couriers.Object, TimeProvider.System, TestSettlements.Instance, host);
        var cart = Cart(Product(40m), 2);
        var choices = await delivery.OptionsAsync(cart);
        Assert.Equal(allow, choices.EcontSandbox);
        Assert.Equal(allow, (await delivery.ConfiguredOptionsAsync()).EcontSandbox);
        Assert.Equal(!allow, choices.AllowOwnTransport);
        Assert.DoesNotContain((int)CourierProvider.Speedy, choices.EnabledCouriers);
        Assert.Equal(allow, choices.EnabledCouriers.Contains((int)CourierProvider.Econt));
        Assert.Equal(choices.EnabledCouriers, (await delivery.OptionsAsync(Cart(Product()))).EnabledCouriers);
        var office = new CourierOffice("7", "Demo", "Пловдив", "Demo street 1");
        if (allow)
        {
            fixture.Couriers.Setup(c => c.GetOfficesAsync(It.Is<CourierConnection>(x => x.UseSandbox),
                "Пловдив", It.IsAny<CancellationToken>(), PlovdivCode)).ReturnsAsync(new CourierOfficeResult(true, [office]));
            fixture.Couriers.Setup(c => c.CalculateAsync(It.Is<CourierConnection>(x => x.UseSandbox),
                It.Is<CourierQuoteRequest>(r => r.Parcels.Count == 2), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new CourierQuoteResult(true, 7m, Office: office));
        }
        var offices = await delivery.OfficesAsync(cart, DeliveryMethod.EcontOffice, "Пловдив", settlementCode: PlovdivCode);
        Assert.Equal(allow, offices.Success);
        var result = await delivery.CalculateAsync(cart, DeliveryMethod.EcontOffice, "Пловдив", null,
            null, "7", settlementCode: PlovdivCode);
        if (!allow)
        {
            Assert.Null(result.Quote);
            Assert.Equal("CourierUnavailable", result.ErrorKey);
            fixture.Couriers.VerifyNoOtherCalls();
            return;
        }
        Assert.True(result.Quote!.IsTest);
        Assert.Equal(7m, result.Quote.DeliveryAmount);
        Assert.False((await delivery.CalculateAsync(cart, DeliveryMethod.Pickup, null, null, null, null)).Quote!.IsTest);
        fixture.Couriers.VerifyAll();
    }

    [Fact]
    public async Task RegistrationAndCheckoutIncludeOnlyLiveCouriers()
    {
        var fixture = new Fixture();
        fixture.ConfigureCourier();
        fixture.ConfigureTransport(new(FreeSettlementCodes: PlovdivCode));
        fixture.Settings.Setup(s => s.GetCourierAsync(CourierProvider.Econt, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CourierConnection { Provider = CourierProvider.Econt, UseSandbox = true });

        var configured = await fixture.Service.ConfiguredOptionsAsync();
        Assert.True(configured.AllowOwnTransport);
        Assert.Equal((int)CourierProvider.Speedy, Assert.Single(configured.EnabledCouriers));
        var cart = Cart(Product());
        var options = await fixture.Service.OptionsAsync(cart);
        Assert.False(options.AllowOwnTransport);
        Assert.Equal((int)CourierProvider.Speedy, Assert.Single(options.EnabledCouriers));
        var forged = await fixture.Service.CalculateAsync(cart, DeliveryMethod.OwnTransport,
            "Пловдив", null, null, null, settlementCode: PlovdivCode);
        Assert.Equal("OwnTransportNotAllowed", forged.ErrorKey);
        fixture.Couriers.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DemoProvidersNeverReceiveCustomerDataAndFallbackFollowsSetting(bool fallback)
    {
        var fixture = new Fixture();
        fixture.ConfigureCourier(useSandbox: true);
        fixture.ConfigureTransport(new(OfferTransportFallback: fallback, FreeSettlementCodes: PlovdivCode));
        var cart = Cart(Product(180));
        var options = await fixture.Service.OptionsAsync(cart);
        Assert.Equal(fallback, options.AllowOwnTransport);
        Assert.Empty(options.EnabledCouriers);
        Assert.Empty((await fixture.Service.ConfiguredOptionsAsync()).EnabledCouriers);
        foreach (var method in Enum.GetValues<DeliveryMethod>().Where(m => DeliveryQuoteService.Provider(m) != null))
        {
            var quote = await fixture.Service.CalculateAsync(cart, method, "Пловдив", "4000", "Private address", "7",
                settlementCode: PlovdivCode);
            Assert.Null(quote.Quote);
            Assert.Equal("CourierUnavailable", quote.ErrorKey);
            if (DeliveryQuoteService.IsOffice(method))
            {
                var offices = await fixture.Service.OfficesAsync(cart, method, "Пловдив", settlementCode: PlovdivCode);
                Assert.Equal(CourierErrorCode.NotConfigured, offices.ErrorCode);
            }
        }
        var own = await fixture.Service.CalculateAsync(cart, DeliveryMethod.OwnTransport, "София", null, null, null,
            settlementCode: SofiaCode);
        if (fallback) Assert.Equal(100m, own.Quote!.DeliveryAmount);
        else Assert.Equal("OwnTransportNotAllowed", own.ErrorKey);
        fixture.Couriers.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(DeliveryMethod.EcontOffice, 50, false)]
    [InlineData(DeliveryMethod.EcontAddress, 50, true)]
    [InlineData(DeliveryMethod.EcontAddress, 650, false)]
    [InlineData(DeliveryMethod.SpeedyOffice, 50, true)]
    [InlineData(DeliveryMethod.SpeedyAddress, 50, false)]
    [InlineData(DeliveryMethod.SpeedyOffice, 650, false)]
    public async Task MultipleUnitsWithSeveralBoxesAreQuotedAsOneOrder(DeliveryMethod method, int price, bool prepaid)
    {
        var fixture = new Fixture();
        fixture.ConfigureCourier();
        fixture.ConfigureTransport(new(FreeSettlementCodes: PlovdivCode));
        var product = Product(price);
        product.ShippingParcels.Add(new() { ProductN = 1, Position = 2, WeightKg = 0.325m, WidthCm = 10, HeightCm = 20, DepthCm = 30 });
        var cart = Cart(product, 2);
        var options = await fixture.Service.OptionsAsync(cart);
        Assert.Equal(new[] { (int)CourierProvider.Econt, (int)CourierProvider.Speedy }, options.EnabledCouriers);
        Assert.True(options.CanOfferFallback);
        Assert.False(options.AllowOwnTransport);
        var provider = DeliveryQuoteService.Provider(method);
        var office = DeliveryQuoteService.IsOffice(method) ? new CourierOffice("7", "Central", "Пловдив", "Street 1") : null;
        CourierQuoteRequest? sent = null;
        fixture.Couriers.Setup(c => c.CalculateAsync(It.Is<CourierConnection>(x => x.Provider == provider),
            It.IsAny<CourierQuoteRequest>(), It.IsAny<CancellationToken>()))
            .Callback<CourierConnection, CourierQuoteRequest, CancellationToken>((_, request, _) => sent = request)
            .ReturnsAsync(new CourierQuoteResult(true, 8.75m, Office: office));
        var result = await fixture.Service.CalculateAsync(cart, method, "Пловдив", "4000", "Street 1", office?.Code,
            payment: new(prepaid, 0), settlementCode: PlovdivCode);
        var goods = 2m * price;
        Assert.Equal(new[] { 2.5m, 0.325m, 2.5m, 0.325m }, sent!.Parcels.Select(p => p.WeightKg));
        Assert.Equal(goods, sent.GoodsAmount);
        Assert.Equal(prepaid ? 0m : goods, sent.CashOnDelivery);
        Assert.Equal(prepaid || goods > 100m, sent.SenderPays);
        Assert.Equal(goods > 100m ? 0m : 8.75m, result.Quote!.DeliveryAmount);
        Assert.Same(office, result.Quote.Office);
        Assert.Null(result.TransportFallbackToken);
        Assert.Single(fixture.Couriers.Invocations);
    }

    [Theory]
    [InlineData(PlovdivCode, 0)]
    [InlineData(SofiaCode, 125)]
    public async Task UnsupportedParcelsOfferANewPriceForTheSameDestination(string code, int fee)
    {
        var fixture = new Fixture();
        fixture.ConfigureCourier();
        var rates = new TransportQuoteSettings(FreeSettlementCodes: PlovdivCode);
        fixture.ConfigureTransport(rates);
        fixture.Couriers.Setup(c => c.CalculateAsync(It.IsAny<CourierConnection>(), It.IsAny<CourierQuoteRequest>(),
            It.IsAny<CancellationToken>())).ReturnsAsync(CourierQuoteResult.Failure(CourierErrorCode.UnsupportedParcels));
        var cart = Cart(Product(650), 2);
        var failed = await fixture.Service.CalculateAsync(cart, DeliveryMethod.EcontAddress,
            TestSettlements.Find(code)!.Name, null, "Street 1", null, settlementCode: code);
        Assert.Null(failed.Quote);
        Assert.Equal("UnsupportedParcels", failed.ErrorKey);
        var token = Assert.IsType<string>(failed.TransportFallbackToken);
        Assert.True((await fixture.Service.OptionsAsync(cart, settlementCode: code, transportFallbackToken: token)).AllowOwnTransport);
        fixture.ConfigureTransport(rates with { OutsideFee = 125m });
        var own = await fixture.OwnAsync(cart, token, code);
        Assert.Equal((decimal)fee, own.Quote!.DeliveryAmount);
        Assert.Equal(1300m + fee, own.Quote.Total);
        Assert.Single(fixture.Couriers.Invocations);
    }

    [Fact]
    public async Task UnsupportedParcelsGrantOnlyTheOriginalShipmentForThirtyMinutes()
    {
        var now = DateTimeOffset.UtcNow;
        var clock = new Mock<TimeProvider>();
        clock.Setup(x => x.GetUtcNow()).Returns(() => now);
        var fixture = new Fixture(clock.Object);
        fixture.ConfigureCourier();
        var rates = new TransportQuoteSettings(FreeSettlementCodes: PlovdivCode);
        fixture.ConfigureTransport(rates);
        fixture.Couriers.Setup(c => c.CalculateAsync(It.IsAny<CourierConnection>(), It.IsAny<CourierQuoteRequest>(),
            It.IsAny<CancellationToken>())).ReturnsAsync(CourierQuoteResult.Failure(CourierErrorCode.UnsupportedParcels));
        var cart = Cart(Product(), 2);
        var failed = await fixture.Service.CalculateAsync(cart, DeliveryMethod.SpeedyOffice, "Пловдив", null,
            null, "7", settlementCode: PlovdivCode);
        Assert.Equal("UnsupportedParcels", failed.ErrorKey);
        var token = Assert.IsType<string>(failed.TransportFallbackToken);
        async Task Denied(CartSnapshot changed, string? grant, string code = PlovdivCode)
        {
            var options = await fixture.Service.OptionsAsync(changed, settlementCode: code, transportFallbackToken: grant);
            Assert.False(options.AllowOwnTransport);
            Assert.Equal("OwnTransportNotAllowed", (await fixture.OwnAsync(changed, grant, code)).ErrorKey);
        }
        await Denied(cart, null);
        await Denied(cart, token[..10] + (token[10] == 'A' ? "B" : "A") + token[11..]);
        await Denied(cart, token, SofiaCode);
        await Denied(Cart(Product(), 3), token);
        await Denied(Cart(Product(81), 2), token);
        var resized = Product();
        resized.ShippingParcels.Single().WidthCm = 21;
        await Denied(Cart(resized, 2), token);
        fixture.ConfigureTransport(rates with { OfferTransportFallback = false });
        await Denied(cart, token);
        fixture.ConfigureTransport(rates);
        now = now.AddMinutes(29);
        Assert.Equal(0m, (await fixture.OwnAsync(cart, token)).Quote!.DeliveryAmount);
        now = now.AddMinutes(1);
        await Denied(cart, token);
        Assert.Single(fixture.Couriers.Invocations);
    }

    [Theory]
    [InlineData(CourierErrorCode.CashOnDeliveryLimit, "CashOnDeliveryLimit")]
    [InlineData(CourierErrorCode.InvalidDestination, "InvalidDestination")]
    [InlineData(CourierErrorCode.InvalidParcels, "CourierFailed")]
    [InlineData(CourierErrorCode.NotConfigured, "CourierFailed")]
    [InlineData(CourierErrorCode.Unavailable, "CourierFailed")]
    [InlineData(CourierErrorCode.Rejected, "CourierFailed")]
    [InlineData(CourierErrorCode.InvalidResponse, "CourierFailed")]
    [InlineData(CourierErrorCode.UnsupportedCurrency, "CourierFailed")]
    public async Task OtherQuoteFailuresNeverGrantOwnTransport(CourierErrorCode failure, string error)
    {
        var fixture = new Fixture();
        fixture.ConfigureCourier();
        fixture.ConfigureTransport(new(FreeSettlementCodes: PlovdivCode));
        fixture.Couriers.Setup(c => c.CalculateAsync(It.IsAny<CourierConnection>(), It.IsAny<CourierQuoteRequest>(),
            It.IsAny<CancellationToken>())).ReturnsAsync(CourierQuoteResult.Failure(failure));
        var cart = Cart(Product(650), 2);
        var result = await fixture.Service.CalculateAsync(cart, DeliveryMethod.EcontOffice, "Пловдив", null,
            null, "7", settlementCode: PlovdivCode);
        Assert.Null(result.Quote);
        Assert.Equal(error, result.ErrorKey);
        Assert.Null(result.TransportFallbackToken);
        Assert.Equal("OwnTransportNotAllowed", (await fixture.OwnAsync(cart, result.TransportFallbackToken)).ErrorKey);
    }

    [Fact]
    public async Task InvalidInputAndDisabledFallbackCannotGrantOwnTransport()
    {
        var fixture = new Fixture();
        fixture.ConfigureCourier();
        fixture.ConfigureTransport(new(FreeSettlementCodes: PlovdivCode));
        var cart = Cart(Product(), 2);
        var invalid = await fixture.Service.OfficesAsync(cart, DeliveryMethod.EcontOffice, "София", settlementCode: PlovdivCode);
        Assert.Equal(CourierErrorCode.InvalidDestination, invalid.ErrorCode);
        var missing = await fixture.Service.CalculateAsync(cart, DeliveryMethod.EcontOffice, "Пловдив", null,
            null, null, settlementCode: PlovdivCode);
        Assert.Equal("ChooseOffice", missing.ErrorKey);
        Assert.Null(missing.TransportFallbackToken);
        fixture.Couriers.VerifyNoOtherCalls();
        fixture.ConfigureTransport(new(OfferTransportFallback: false, FreeSettlementCodes: PlovdivCode));
        fixture.Couriers.Setup(c => c.CalculateAsync(It.IsAny<CourierConnection>(), It.IsAny<CourierQuoteRequest>(),
            It.IsAny<CancellationToken>())).ReturnsAsync(CourierQuoteResult.Failure(CourierErrorCode.UnsupportedParcels));
        var refused = await fixture.Service.CalculateAsync(cart, DeliveryMethod.EcontOffice, "Пловдив", null,
            null, "7", settlementCode: PlovdivCode);
        Assert.Null(refused.Quote);
        Assert.Equal("UnsupportedParcels", refused.ErrorKey);
        Assert.Null(refused.TransportFallbackToken);
    }

    [Fact]
    public async Task MissingParcelsCanOfferConfiguredAlternativeWithoutAProviderCall()
    {
        var fixture = new Fixture();
        fixture.ConfigureTransport(new(FreeSettlementCodes: PlovdivCode));
        var product = Product();
        product.ShippingParcels.Clear();
        var options = await fixture.Service.OptionsAsync(Cart(product));
        Assert.True(options.AllowOwnTransport);
        Assert.Empty(options.EnabledCouriers);
        fixture.Couriers.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task MixedFurnitureCartAllowsConfiguredOwnTransportEvenWithFallbackDisabled()
    {
        var fixture = new Fixture();
        fixture.ConfigureTransport(new(OfferTransportFallback: false, FreeSettlementCodes: PlovdivCode));
        var large = LargeProduct();
        large.N = 2;
        var cart = new CartSnapshot { Lines = [Line(Product()), Line(large)] };
        var options = await fixture.Service.OptionsAsync(cart);
        Assert.True(options.AllowOwnTransport);
        Assert.Empty(options.EnabledCouriers);
        var result = await fixture.Service.CalculateAsync(cart, DeliveryMethod.OwnTransport,
            "София", null, "Street 1", null, settlementCode: SofiaCode);
        Assert.Equal(100m, result.Quote!.DeliveryAmount);
        fixture.Couriers.VerifyNoOtherCalls();
    }

    [Fact]
    public void LegacyCalculatorRedirectsToCheckoutWithoutRepostingAddresses()
    {
        var fixture = new Fixture();
        var controller = OfficeController(fixture);
        var form = new DeliveryQuoteForm
        {
            Method = DeliveryMethod.EcontAddress, City = "Пловдив", SettlementCode = PlovdivCode,
            Address = "Private address", Quote = new DeliveryQuote(1, 0, DateTimeOffset.UtcNow)
        };
        foreach (var response in new[] { controller.Index(), controller.Calculate(form) })
        {
            var redirect = Assert.IsType<RedirectToActionResult>(response);
            Assert.Equal("Index", redirect.ActionName);
            Assert.Equal("Checkout", redirect.ControllerName);
            Assert.Null(redirect.RouteValues);
            Assert.False(redirect.PreserveMethod);
        }
        fixture.Settings.VerifyNoOtherCalls();
        fixture.Couriers.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task SettlementsEndpointUsesOnlyTheLocalDirectory()
    {
        var fixture = new Fixture();
        var controller = OfficeController(fixture);
        var results = Assert.IsType<JsonResult>(await controller.Settlements("Пловдив"));
        var data = System.Text.Json.JsonSerializer.SerializeToElement(results.Value);
        Assert.Contains(PlovdivCode, data.GetRawText());
        fixture.Settings.VerifyNoOtherCalls();
        fixture.Couriers.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(nameof(DeliveryQuoteForm.Cart))]
    [InlineData(nameof(DeliveryQuoteForm.Quote))]
    [InlineData(nameof(DeliveryQuoteForm.ErrorKey))]
    [InlineData(nameof(DeliveryQuoteForm.Offices))]
    public void ClientCannotBindServerCalculatedState(string property)
        => Assert.Single(typeof(DeliveryQuoteForm).GetProperty(property)!.GetCustomAttributes(typeof(BindNeverAttribute), false));

    [Theory]
    [InlineData(nameof(ShippingController.Calculate))]
    [InlineData(nameof(ShippingController.Offices))]
    public void CarrierEndpointsRequirePostAntiforgeryAndRateLimiting(string action)
    {
        var method = typeof(ShippingController).GetMethod(action)!;
        Assert.Single(method.GetCustomAttributes(typeof(HttpPostAttribute), false));
        Assert.Single(method.GetCustomAttributes(typeof(ValidateAntiForgeryTokenAttribute), false));
        var rateLimit = Assert.Single(method.GetCustomAttributes(typeof(EnableRateLimitingAttribute), false));
        Assert.Equal("DeliveryQuotes", ((EnableRateLimitingAttribute)rateLimit).PolicyName);
    }

    [Fact]
    public async Task OfficeLookupIsUnavailableForMixedCartOrAddressDelivery()
    {
        var fixture = new Fixture();
        var product = Product(); product.AllowsCourier = false;
        Assert.False((await fixture.Service.OfficesAsync(Cart(product), DeliveryMethod.SpeedyOffice, "Пловдив", settlementCode: PlovdivCode)).Success);
        Assert.False((await fixture.Service.OfficesAsync(Cart(Product()), DeliveryMethod.SpeedyAddress, "Пловдив", settlementCode: PlovdivCode)).Success);
        fixture.Settings.VerifyNoOtherCalls(); fixture.Couriers.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("   s   ")]
    [InlineData("Пловдив\nOther")]
    public async Task OfficeLookupRejectsInvalidNormalizedCityBeforeCallingGateway(string city)
    {
        var fixture = new Fixture();
        Assert.False((await fixture.Service.OfficesAsync(Cart(Product()), DeliveryMethod.SpeedyOffice, city, settlementCode: PlovdivCode)).Success);
        fixture.Settings.VerifyNoOtherCalls(); fixture.Couriers.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(nameof(ShippingController.CalculatePage), nameof(ShippingController.Calculate))]
    [InlineData(nameof(ShippingController.OfficesPage), nameof(ShippingController.Offices))]
    public void LanguageSwitchGetReturnsToBlankPreviewWithoutExternalCallsOrAddressState(string methodName, string publicAction)
    {
        var repository = new Mock<IProductRepository>(MockBehavior.Strict);
        var store = new Mock<ICartStore>(MockBehavior.Strict);
        var fixture = new Fixture();
        var http = new DefaultHttpContext();
        http.Request.QueryString = new QueryString("?City=PrivateCity&Address=PrivateAddress&OfficeCode=77");
        var controller = new ShippingController(new CartService(repository.Object, store.Object, TimeProvider.System), fixture.Service, TestSettlements.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };
        var method = typeof(ShippingController).GetMethod(methodName)!;
        Assert.Single(method.GetCustomAttributes(typeof(HttpGetAttribute), false));
        var action = Assert.IsType<ActionNameAttribute>(Assert.Single(method.GetCustomAttributes(typeof(ActionNameAttribute), false)));
        Assert.Equal(publicAction, action.Name);
        var result = Assert.IsType<RedirectToActionResult>(method.Invoke(controller, null));
        Assert.Equal(nameof(ShippingController.Index), result.ActionName);
        Assert.Null(result.ControllerName);
        Assert.Null(result.RouteValues);
        Assert.False(result.PreserveMethod);
        repository.VerifyNoOtherCalls(); store.VerifyNoOtherCalls();
        fixture.Settings.VerifyNoOtherCalls(); fixture.Couriers.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(CourierErrorCode.NotConfigured, "OfficeLookupUnavailable")]
    [InlineData(CourierErrorCode.Rejected, "OfficeLookupRejected")]
    [InlineData(CourierErrorCode.InvalidResponse, "OfficeLookupInvalidResponse")]
    [InlineData(CourierErrorCode.Unavailable, "OfficeLookupFailed")]
    [InlineData(CourierErrorCode.InvalidDestination, "InvalidOfficeCity")]
    public async Task OfficeControllerUsesOfficeErrorsAndDiscardsAnyPartialOrPreviousResults(CourierErrorCode failure, string expected)
    {
        var fixture = new Fixture(); fixture.ConfigureCourier();
        fixture.Couriers.Setup(c => c.GetOfficesAsync(It.IsAny<CourierConnection>(), "Пловдив", It.IsAny<CancellationToken>(), PlovdivCode))
            .ReturnsAsync(new CourierOfficeResult(false, [new CourierOffice("unverified", "Unverified office", "Пловдив", "Street")], failure));
        var controller = OfficeController(fixture);
        controller.ModelState.SetModelValue(nameof(DeliveryQuoteForm.OfficeCode), "previous-office", "previous-office");
        var form = new DeliveryQuoteForm
        {
            Method = DeliveryMethod.EcontOffice, City = "Пловдив", SettlementCode = PlovdivCode, OfficeCode = "previous-office",
            Quote = new DeliveryQuote(80, 3, DateTimeOffset.UtcNow),
            Offices = [new CourierOffice("previous-office", "Previous office", "Пловдив", "Street")]
        };
        AssertOfficeResponse(await controller.Offices(form), expected);
        Assert.False(controller.ModelState.ContainsKey(nameof(DeliveryQuoteForm.OfficeCode)));
        fixture.Couriers.Verify(c => c.GetOfficesAsync(It.IsAny<CourierConnection>(), "Пловдив", It.IsAny<CancellationToken>(), PlovdivCode), Times.Once);
        fixture.Couriers.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OfficeLookupJsonReturnsOnlyOfficesAndSafeError(bool failure)
    {
        var fixture = new Fixture(); fixture.ConfigureCourier();
        fixture.ConfigureTransport(new(FreeSettlementCodes: PlovdivCode));
        fixture.Couriers.Setup(c => c.GetOfficesAsync(It.IsAny<CourierConnection>(), "Пловдив", It.IsAny<CancellationToken>(), PlovdivCode))
            .ReturnsAsync(failure ? CourierOfficeResult.Failure(CourierErrorCode.Unavailable) :
                new CourierOfficeResult(true, [new CourierOffice("7", "Central", "Пловдив", "Street")]));
        var result = await OfficeController(fixture).Offices(OfficeForm(), json: true);
        AssertOfficeResponse(result, failure ? "OfficeLookupFailed" : null, failure ? 0 : 1);
        fixture.Couriers.Verify(c => c.GetOfficesAsync(It.IsAny<CourierConnection>(), "Пловдив", It.IsAny<CancellationToken>(), PlovdivCode), Times.Once);
        fixture.Couriers.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task OfficeControllerReportsMissingConfigurationWithoutCallingTheCarrier()
    {
        var fixture = new Fixture();
        fixture.Settings.Setup(s => s.GetCourierAsync(CourierProvider.Econt, It.IsAny<CancellationToken>())).ReturnsAsync((CourierConnection?)null);
        AssertOfficeResponse(await OfficeController(fixture).Offices(OfficeForm()), "OfficeLookupUnavailable");
        fixture.Couriers.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task OfficeControllerLoadsByCityWithoutRequiringHiddenAddressOrPreviousOfficeFields()
    {
        var fixture = new Fixture(); fixture.ConfigureCourier();
        var office = new CourierOffice("7", "Central office", "Пловдив", "Street 1");
        fixture.Couriers.Setup(c => c.GetOfficesAsync(It.IsAny<CourierConnection>(), "Пловдив", It.IsAny<CancellationToken>(), PlovdivCode))
            .ReturnsAsync(new CourierOfficeResult(true, [office]));
        var controller = OfficeController(fixture);
        controller.ModelState.AddModelError(nameof(DeliveryQuoteForm.PostalCode), "Hidden postal code is invalid");
        controller.ModelState.AddModelError(nameof(DeliveryQuoteForm.Address), "Hidden address is invalid");
        controller.ModelState.AddModelError(nameof(DeliveryQuoteForm.OfficeCode), "Previous office is invalid");
        var form = OfficeForm();
        form.City = $" {TestSettlements.Find(PlovdivCode)!.Label} ";
        form.OfficeCode = "old";
        AssertOfficeResponse(await controller.Offices(form), null, 1);
        Assert.True(controller.ModelState.IsValid);
        fixture.Couriers.Verify(c => c.GetOfficesAsync(It.IsAny<CourierConnection>(), "Пловдив", It.IsAny<CancellationToken>(), PlovdivCode), Times.Once);
        fixture.Couriers.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task OfficeControllerKeepsEmptySuccessfulResultsDistinctFromLookupFailures()
    {
        var fixture = new Fixture(); fixture.ConfigureCourier();
        fixture.ConfigureTransport(new(FreeSettlementCodes: PlovdivCode));
        fixture.Couriers.Setup(c => c.GetOfficesAsync(It.IsAny<CourierConnection>(), "Пловдив", It.IsAny<CancellationToken>(), PlovdivCode))
            .ReturnsAsync(new CourierOfficeResult(true, []));
        AssertOfficeResponse(await OfficeController(fixture).Offices(OfficeForm()), "NoOffices");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("s")]
    public async Task OfficeControllerAsksForCityRatherThanStreetAddressWhenCityIsMissing(string? city)
    {
        var fixture = new Fixture();
        var controller = OfficeController(fixture);
        var form = OfficeForm();
        form.City = city;
        AssertOfficeResponse(await controller.Offices(form), "InvalidOfficeCity");
        fixture.Settings.VerifyNoOtherCalls(); fixture.Couriers.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task OfficeControllerRetainsCityValidationAndClearsStaleSelection()
    {
        var fixture = new Fixture();
        var controller = OfficeController(fixture);
        controller.ModelState.AddModelError(nameof(DeliveryQuoteForm.City), "City too long");
        AssertOfficeResponse(await controller.Offices(OfficeForm()), "InvalidOfficeCity");
        Assert.True(controller.ModelState.ContainsKey(nameof(DeliveryQuoteForm.City)));
        fixture.Settings.VerifyNoOtherCalls(); fixture.Couriers.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(DeliveryMethod.Pickup)]
    [InlineData(DeliveryMethod.SpeedyAddress)]
    [InlineData((DeliveryMethod)999)]
    public async Task OfficeControllerRejectsNonOfficeMethodsBeforeLookup(DeliveryMethod method)
    {
        var fixture = new Fixture();
        var form = OfficeForm();
        form.Method = method;
        AssertOfficeResponse(await OfficeController(fixture).Offices(form), "InvalidMethod");
        fixture.Settings.VerifyNoOtherCalls(); fixture.Couriers.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task OfficeControllerReportsCartEligibilityWithoutBlamingTheCityOrCarrier()
    {
        var fixture = new Fixture();
        var product = Product(); product.AllowsCourier = false;
        AssertOfficeResponse(await OfficeController(fixture, product).Offices(OfficeForm()), "CourierNotAllowed");
        product.StockQuantity = null;
        AssertOfficeResponse(await OfficeController(fixture, product).Offices(OfficeForm()), "InvalidCart");
        fixture.Settings.VerifyNoOtherCalls(); fixture.Couriers.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("OfficeLookupUnavailable")]
    [InlineData("OfficeLookupFailed")]
    [InlineData("OfficeLookupRejected")]
    [InlineData("OfficeLookupInvalidResponse")]
    [InlineData("InvalidOfficeCity")]
    public void OfficeErrorResourcesResolveInBothLanguagesAndDifferFromPriceFailure(string key)
    {
        var resources = new System.Resources.ResourceManager("Algara.Web.Resources.Localization.ShippingResources", typeof(Algara.Web.Localization.ShippingResources).Assembly);
        var bg = resources.GetString(key, System.Globalization.CultureInfo.GetCultureInfo("bg"));
        var en = resources.GetString(key, System.Globalization.CultureInfo.GetCultureInfo("en"));
        Assert.False(string.IsNullOrWhiteSpace(bg));
        Assert.False(string.IsNullOrWhiteSpace(en));
        Assert.NotEqual(bg, en);
        Assert.NotEqual(resources.GetString("CourierFailed", System.Globalization.CultureInfo.GetCultureInfo("bg")), bg);
        Assert.NotEqual(resources.GetString("CourierFailed", System.Globalization.CultureInfo.GetCultureInfo("en")), en);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QuoteRetainsOnlyTheSuccessfullyVerifiedOffice(bool success)
    {
        var verified = new CourierOffice("4033", "Verified central office", "Пловдив", "Verified street 12");
        var fixture = new Fixture();
        fixture.ConfigureCourier();
        fixture.Couriers.Setup(c => c.CalculateAsync(It.IsAny<CourierConnection>(),
                It.Is<CourierQuoteRequest>(r => r.Destination.SettlementCode == PlovdivCode &&
                    r.Destination.OfficeCode == "4033" && r.Destination.City == "Пловдив" &&
                    r.Destination.Address == null && r.Destination.PostalCode == ""),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CourierQuoteResult(success, success ? 4.39m : null,
                success ? null : CourierErrorCode.Rejected, verified));
        var result = await fixture.Service.CalculateAsync(Cart(Product()), DeliveryMethod.EcontOffice,
            TestSettlements.Find(PlovdivCode)!.Label, "4000", "Private address", "4033", settlementCode: PlovdivCode);
        if (success)
        {
            Assert.Null(result.ErrorKey);
            Assert.Same(verified, result.Quote!.Office);
        }
        else
        {
            Assert.Null(result.Quote);
            Assert.Equal("CourierFailed", result.ErrorKey);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ProductClassificationBeforeApplyingDeliverySettings(bool hasLarge, bool mixed)
    {
        var large = LargeProduct(); large.N = 2;
        var cart = mixed ? new CartSnapshot { Lines = [Line(Product()), Line(large)] }
            : Cart(hasLarge ? large : Product());
        Assert.Equal(!hasLarge, DeliveryQuoteService.AllowsCourier(cart));
        Assert.Equal(hasLarge, DeliveryQuoteService.AllowsOwnTransport(cart));
        Assert.False(DeliveryQuoteService.AllowsOwnTransport(new CartSnapshot()));
    }

    [Theory]
    [InlineData(DeliveryMethod.EcontOffice)]
    [InlineData(DeliveryMethod.EcontAddress)]
    [InlineData(DeliveryMethod.SpeedyOffice)]
    [InlineData(DeliveryMethod.SpeedyAddress)]
    public async Task LargeItemsCannotUseAnyCourierMethod(DeliveryMethod method)
    {
        var fixture = new Fixture();
        var result = await fixture.Service.CalculateAsync(Cart(LargeProduct()), method, "Пловдив", "4000", "Street 1", "7", settlementCode: PlovdivCode);
        Assert.Equal("CourierNotAllowed", result.ErrorKey);
        Assert.Null(result.Quote);
        fixture.Settings.VerifyNoOtherCalls(); fixture.Couriers.VerifyNoOtherCalls();
    }

    private static DeliveryQuoteForm OfficeForm() => new()
    {
        Method = DeliveryMethod.EcontOffice, City = "Пловдив", SettlementCode = PlovdivCode
    };

    private static void AssertOfficeResponse(IActionResult response, string? errorKey, int expectedCount = 0)
    {
        var result = Assert.IsType<JsonResult>(response);
        var data = System.Text.Json.JsonSerializer.SerializeToElement(result.Value);
        Assert.Equal(2, data.EnumerateObject().Count());
        Assert.Equal(expectedCount, data.GetProperty("offices").GetArrayLength());
        Assert.Equal(errorKey, data.GetProperty("errorKey").GetString());
    }

    private static ShippingController OfficeController(Fixture fixture, Product? product = null)
    {
        product ??= Product();
        var repository = new Mock<IProductRepository>(MockBehavior.Strict);
        repository.Setup(p => p.GetByNAsync(product.N)).ReturnsAsync(product);
        var store = new Mock<ICartStore>(MockBehavior.Strict);
        store.Setup(s => s.Read()).Returns(new[] { new CartEntry(product.N, null, 1) });
        return new ShippingController(new CartService(repository.Object, store.Object, TimeProvider.System), fixture.Service, TestSettlements.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
    }

    private static Product LargeProduct(decimal price = 80)
    {
        var product = Product(price);
        product.AllowsCourier = false;
        return product;
    }

    private static Product Product(decimal price = 80) => new()
    {
        N = 1, Name = "Lamp", Sku = "LAMP", Price = price, StockQuantity = 99, AllowsCourier = true,
        ShippingParcels = [new() { ProductN = 1, Position = 1, WeightKg = 2.5m, WidthCm = 20, HeightCm = 30, DepthCm = 40 }]
    };
    private static CartLine Line(Product product, int quantity = 1)
        => CartService.Evaluate(new(product.N, null, quantity), product, DateTime.Now);
    private static CartSnapshot Cart(Product product, int quantity = 1) => new() { Lines = [Line(product, quantity)] };

    private sealed class Fixture
    {
        public Mock<IDeliverySettingsReader> Settings { get; } = new(MockBehavior.Strict);
        public Mock<ICourierGateway> Couriers { get; } = new(MockBehavior.Strict);
        public DeliveryQuoteService Service { get; }

        public Fixture(TimeProvider? clock = null)
        {
            Service = new(Settings.Object, Couriers.Object, clock ?? TimeProvider.System, TestSettlements.Instance,
                protection: new EphemeralDataProtectionProvider());
            ConfigureTransport(new());
        }

        public Task<DeliveryQuoteResult> OwnAsync(CartSnapshot cart, string? token, string code = PlovdivCode) =>
            Service.CalculateAsync(cart, DeliveryMethod.OwnTransport, TestSettlements.Find(code)!.Name,
                null, "Street 1", null, settlementCode: code, transportFallbackToken: token);

        public void ConfigureTransport(TransportQuoteSettings transport) =>
            Settings.Setup(s => s.GetTransportAsync(It.IsAny<CancellationToken>())).ReturnsAsync(transport);

        public void ConfigureCourier(bool useSandbox = false) => Settings.Setup(s => s.GetCourierAsync(It.IsAny<CourierProvider>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CourierProvider provider, CancellationToken _) => new CourierConnection { Provider = provider, UseSandbox = useSandbox });
    }
}
