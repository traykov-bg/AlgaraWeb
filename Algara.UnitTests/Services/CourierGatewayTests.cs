using System.Net;
using System.Text;
using System.Text.Json;
using Algara.Web.Services.Shipping;
using Algara.Web.Services.Shipping.Carriers;
using Moq;

namespace Algara.UnitTests.Services;

public sealed class CourierGatewayTests
{
    [Theory]
    [InlineData(CourierProvider.Econt, 0)]
    [InlineData(CourierProvider.Econt, 4439)]
    [InlineData(CourierProvider.Speedy, 0)]
    [InlineData(CourierProvider.Speedy, 4439)]
    public async Task OnlyUnpaidBalancesUseTheCarrierCollectionService(CourierProvider provider, int cents)
    {
        var amount = cents / 100m;
        using var handler = new StubHandler((request, body) =>
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            if (provider == CourierProvider.Econt)
            {
                var label = root.GetProperty("label");
                Assert.Equal(0, label.GetProperty("paymentReceiverAmount").GetInt32());
                if (amount == 0) Assert.False(label.TryGetProperty("services", out _));
                else Assert.Equal(amount, label.GetProperty("services").GetProperty("cdAmount").GetDecimal());
                return Json("""{"label":{"totalPrice":8.79,"currency":"EUR"}}""");
            }
            Assert.Equal("SENDER", root.GetProperty("payment").GetProperty("courierServicePayer").GetString());
            var service = root.GetProperty("service");
            if (amount == 0) Assert.False(service.TryGetProperty("additionalServices", out _));
            else
            {
                var cod = service.GetProperty("additionalServices").GetProperty("cod");
                Assert.Equal(amount, cod.GetProperty("amount").GetDecimal());
                Assert.False(cod.GetProperty("includeShippingPrice").GetBoolean());
            }
            return Json("""{"calculations":[{"serviceId":505,"price":{"total":8.79,"currency":"EUR"}}]}""");
        });
        using var client = new HttpClient(handler);
        var result = await Gateway(client).CalculateAsync(Connection(provider),
            Quote(senderPays: true) with { CashOnDelivery = amount });
        Assert.True(result.Success);
        Assert.Equal(8.79m, result.AmountEur);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task InvalidCollectionAmountsDoNotReachCarrier()
    {
        using var handler = new StubHandler((_, _) => throw new InvalidOperationException("No carrier request expected"));
        using var client = new HttpClient(handler);
        var courier = Gateway(client);
        foreach (var amount in new[] { -0.01m, 1000000000.01m, 1.234m })
        {
            var result = await courier.CalculateAsync(Connection(CourierProvider.Speedy),
                Quote() with { CashOnDelivery = amount });
            Assert.Equal(CourierErrorCode.InvalidParcels, result.ErrorCode);
        }
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(CourierProvider.Econt)]
    [InlineData(CourierProvider.Speedy)]
    public async Task MissingPostalCodeIsOmittedFromCarrierRequest(CourierProvider provider)
    {
        using var handler=new StubHandler((message,body)=>{
            Assert.DoesNotContain("postCode",body);
            return provider==CourierProvider.Econt?Json("{\"label\":{\"totalPrice\":7.92,\"currency\":\"EUR\"}}"):
                Json("{\"calculations\":[{\"serviceId\":505,\"price\":{\"total\":7.92,\"currency\":\"EUR\"}}]}");
        });
        using var client=new HttpClient(handler);
        var quote=Quote();
        var result = await Gateway(client).CalculateAsync(Connection(provider),
            quote with { Destination = quote.Destination with { PostalCode = "" } });
        Assert.Single(handler.Requests);
        Assert.True(result.Success);
        Assert.Equal(7.92m,result.AmountEur);
    }

    [Theory]
    [InlineData(CourierProvider.Econt)]
    [InlineData(CourierProvider.Speedy)]
    public async Task OfficesAreFilteredByExactLocalSettlementBeforeLimitingResults(CourierProvider provider)
    {
        var rows = Enumerable.Range(1, 450).Select(i =>
        {
            var name = i <= 250 ? "Пловдивски" : "PLOVDIV";
            return new
            {
                id = i, code = i.ToString(), type = "OFFICE", name = "Office " + i,
                address = new { siteName = name, city = new { name } }
            };
        });
        using var handler = new StubHandler((_, body) =>
        {
            using var request = JsonDocument.Parse(body);
            if (provider == CourierProvider.Speedy)
            {
                Assert.Equal("Пловдив", request.RootElement.GetProperty("siteName").GetString());
                Assert.Equal(CourierGateway.MaxOfficeResults, request.RootElement.GetProperty("limit").GetInt32());
            }
            Assert.DoesNotContain("56784", body);
            return Json(JsonSerializer.Serialize(new { offices = rows }));
        });
        using var client = new HttpClient(handler);
        using var cancellation = new CancellationTokenSource();
        var pending = new TaskCompletionSource<SettlementMatch?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookup = new Mock<ISettlementLookup>(MockBehavior.Strict);
        lookup.Setup(s => s.LookupAsync("56784", cancellation.Token)).Returns(pending.Task);
        var offices = new CourierGateway(client, lookup.Object)
            .GetOfficesAsync(Connection(provider), "Пловдив", cancellation.Token, "56784");
        Assert.Empty(handler.Requests);
        ISettlementLookup directory = TestSettlements.Instance;
        pending.SetResult(await directory.LookupAsync("56784", cancellation.Token));
        var result = await offices;
        Assert.True(result.Success);
        Assert.Equal(CourierGateway.MaxOfficeResults, result.Offices.Count);
        Assert.All(result.Offices, office => Assert.Equal("PLOVDIV", office.City));
        Assert.Single(handler.Requests);
        lookup.Verify(s => s.LookupAsync("56784", cancellation.Token), Times.Once);
    }

    [Theory]
    [InlineData(CourierProvider.Econt)]
    [InlineData(CourierProvider.Speedy)]
    public async Task SameNamedVillagesMustBeDisambiguatedForLookupAndOfficeRecheck(CourierProvider provider)
    {
        using var handler = new StubHandler((_, _) => Json("""
            {"offices":[
              {"id":1,"code":"1","name":"Ambiguous","type":"OFFICE",
               "address":{"siteName":"Абланица","city":{"name":"Абланица"}}},
              {"id":2,"code":"2","name":"Other village","type":"OFFICE",
               "address":{"siteName":"Абланица","region":"Ловеч","city":{"name":"Абланица","regionName":"Ловеч"}}},
              {"id":3,"code":"3","name":"Selected village","type":"OFFICE",
               "address":{"siteName":"Абланица","region":"Благоевград","city":{"name":"Абланица","regionName":"Благоевград"}}}
            ]}
            """));
        using var client = new HttpClient(handler);
        ISettlementLookup directory = TestSettlements.Instance;
        var lookup = new Mock<ISettlementLookup>(MockBehavior.Strict);
        lookup.Setup(s => s.LookupAsync("00014", CancellationToken.None))
            .Returns(() => directory.LookupAsync("00014", CancellationToken.None));
        var gateway = new CourierGateway(client, lookup.Object);
        var result = await gateway.GetOfficesAsync(Connection(provider), "Абланица", settlementCode: "00014");
        Assert.True(result.Success);
        Assert.Equal("3", Assert.Single(result.Offices).Code);
        lookup.Verify(s => s.LookupAsync("00014", CancellationToken.None), Times.Once);
        var forged = Quote() with { Destination = new("Абланица", "", OfficeCode: "2") { SettlementCode = "00014" } };
        var quote = await gateway.CalculateAsync(Connection(provider), forged);
        Assert.False(quote.Success);
        Assert.Equal(CourierErrorCode.InvalidDestination, quote.ErrorCode);
        Assert.Equal(2, handler.Requests.Count);
        lookup.Verify(s => s.LookupAsync("00014", CancellationToken.None), Times.Exactly(2));
    }

    [Theory]
    [InlineData(CourierProvider.Econt)]
    [InlineData(CourierProvider.Speedy)]
    public async Task UnknownOrInconsistentSelectionNeverReachesTheCarrier(CourierProvider provider)
    {
        using var handler = new StubHandler((_, _) => throw new InvalidOperationException("No carrier request expected"));
        using var client = new HttpClient(handler);
        var gateway = Gateway(client);
        var connection = Connection(provider);
        foreach (var code in new[] { "68134", "99999", "wrong", "" })
        {
            var lookup = await gateway.GetOfficesAsync(connection, "Пловдив", settlementCode: code);
            Assert.Equal(CourierErrorCode.InvalidDestination, lookup.ErrorCode);
            var request = Quote() with { Destination = new("Пловдив", "4000", Address: "Street 1") { SettlementCode = code } };
            var result = await gateway.CalculateAsync(connection, request);
            Assert.Equal(CourierErrorCode.InvalidDestination, result.ErrorCode);
        }
        foreach (var post in new[] { "", "123", "abcd" })
        {
            var request = Quote() with { Destination = new("Абланица", post, Address: "Street 1") { SettlementCode = "00014" } };
            var result = await gateway.CalculateAsync(connection, request);
            Assert.Equal(CourierErrorCode.InvalidDestination, result.ErrorCode);
        }
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Econt_OnlyCalculates_UsingExactPackDimensionsAndEuroCod(bool senderPays)
    {
        using var handler = new StubHandler((message, body) =>
        {
            Assert.Equal("https://ee.econt.com/services/Shipments/LabelService.createLabel.json", message.RequestUri!.AbsoluteUri);
            Assert.Equal(HttpMethod.Post, message.Method);
            Assert.Equal("Basic", message.Headers.Authorization!.Scheme);
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            Assert.Equal("calculate", root.GetProperty("mode").GetString());
            Assert.False(root.TryGetProperty("requestCourierTimeFrom", out _));
            var label = root.GetProperty("label");
            Assert.Equal("1001", label.GetProperty("senderOfficeCode").GetString());
            Assert.Equal("sender-account", label.GetProperty("senderClient").GetProperty("clientNumber").GetString());
            Assert.Equal(1, label.GetProperty("packCount").GetInt32());
            Assert.Equal(0.125m, label.GetProperty("weight").GetDecimal());
            Assert.Equal(20.01m, label.GetProperty("shipmentDimensionsW").GetDecimal());
            Assert.Equal(10m, label.GetProperty("shipmentDimensionsH").GetDecimal());
            Assert.Equal(15m, label.GetProperty("shipmentDimensionsL").GetDecimal());
            Assert.False(label.TryGetProperty("packs", out _));
            Assert.Equal(80m, label.GetProperty("services").GetProperty("cdAmount").GetDecimal());
            Assert.Equal("EUR", label.GetProperty("services").GetProperty("cdCurrency").GetString());
            Assert.True(label.GetProperty("paymentReceiverAmountIsPercent").GetBoolean());
            Assert.Equal(senderPays ? 0 : 100, label.GetProperty("paymentReceiverAmount").GetInt32());
            Assert.Equal("4000", label.GetProperty("receiverAddress").GetProperty("city").GetProperty("postCode").GetString());
            return Json("""{"label":{"totalPrice":7.92,"currency":"EUR"}}""");
        });
        using var client = new HttpClient(handler);
        var result = await Gateway(client).CalculateAsync(Connection(CourierProvider.Econt), Quote(senderPays));
        Assert.True(result.Success);
        Assert.Equal(7.92m, result.AmountEur);
        Assert.Null(result.Office);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Speedy_UsesCalculationTotalWithVat_AndRoundsDimensionsUp(bool senderPays)
    {
        using var handler = new StubHandler((message, body) =>
        {
            Assert.Equal("https://api.speedy.bg/v1/calculate", message.RequestUri!.AbsoluteUri);
            Assert.Null(message.Headers.Authorization);
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            Assert.Equal("synthetic-user", root.GetProperty("userName").GetString());
            Assert.Equal(1234, root.GetProperty("sender").GetProperty("clientId").GetInt64());
            var service = root.GetProperty("service");
            Assert.Equal(505, service.GetProperty("serviceIds")[0].GetInt32());
            var cod = service.GetProperty("additionalServices").GetProperty("cod");
            Assert.Equal(80m, cod.GetProperty("amount").GetDecimal());
            Assert.Equal("EUR", cod.GetProperty("currencyCode").GetString());
            Assert.False(cod.GetProperty("includeShippingPrice").GetBoolean());
            var parcels = root.GetProperty("content").GetProperty("parcels");
            Assert.Equal(2, parcels.GetArrayLength());
            Assert.Equal(0.125m, parcels[0].GetProperty("weight").GetDecimal());
            Assert.Equal(21, parcels[0].GetProperty("size").GetProperty("width").GetInt32());
            Assert.Equal(33, parcels[1].GetProperty("size").GetProperty("depth").GetInt32());
            Assert.Equal(2, parcels[1].GetProperty("seqNo").GetInt32());
            Assert.Equal(senderPays ? "SENDER" : "RECIPIENT", root.GetProperty("payment").GetProperty("courierServicePayer").GetString());
            Assert.Equal(100, root.GetProperty("recipient").GetProperty("addressLocation").GetProperty("countryId").GetInt32());
            return Json("""{"calculations":[{"serviceId":505,"price":{"amount":6.60,"vat":1.32,"total":7.92,"currency":"EUR"}}]}""");
        });
        using var client = new HttpClient(handler);
        var result = await Gateway(client).CalculateAsync(Connection(CourierProvider.Speedy),
            Quote(senderPays) with { Parcels = TwoParcels() });
        Assert.True(result.Success);
        Assert.Equal(7.92m, result.AmountEur);
        Assert.Null(result.Office);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Econt_OfficeListExcludesLockersOtherCountriesAndOtherCities()
    {
        using var handler = new StubHandler((message, body) =>
        {
            Assert.EndsWith("Nomenclatures/NomenclaturesService.getOffices.json", message.RequestUri!.AbsoluteUri);
            using var payload = JsonDocument.Parse(body);
            Assert.Equal("BGR", payload.RootElement.GetProperty("countryCode").GetString());
            return Json("""
                {"offices":[
                  {"code":"1","name":"Office","address":{"city":{"name":"Plovdiv","country":{"code3":"BGR"}},"fullAddress":"Main street"},"shipmentTypes":["pack"]},
                  {"code":"2","name":"Locker","isAPS":true,"address":{"city":{"name":"Plovdiv"}}},
                  {"code":"3","name":"Foreign","address":{"city":{"name":"Plovdiv","country":{"code3":"GRC"}}}},
                  {"code":"4","name":"Sofia office","address":{"city":{"name":"Sofia"}}},
                  {"code":"5","name":"Pallet-only","address":{"city":{"name":"Plovdiv"}},"shipmentTypes":["pallet"]}
                ]}
                """);
        });
        using var client = new HttpClient(handler);
        var result = await Gateway(client).GetOfficesAsync(Connection(CourierProvider.Econt), "Plovdiv");
        Assert.True(result.Success);
        Assert.Equal("1", Assert.Single(result.Offices).Code);
    }

    [Theory]
    [InlineData("courier", true)]
    [InlineData("COURIER", true)]
    [InlineData("pack", true)]
    [InlineData("cargo", false)]
    [InlineData("pallet", false)]
    [InlineData("post", false)]
    public async Task Econt_OfficeCapabilityUsesCourierFromActualNomenclatures(string shipmentType, bool supported)
    {
        // The official getOffices example and the public demo response use
        // "courier", not the label's "pack", and may omit the city's country.
        using var handler = new StubHandler((_, _) => Json(JsonSerializer.Serialize(new
        {
            offices = new[]
            {
                new
                {
                    code = "4001", name = "Plovdiv Office", nameEn = "Plovdiv Office",
                    isAPS = false, isMPS = false,
                    address = new
                    {
                        city = new { name = "\u041f\u043b\u043e\u0432\u0434\u0438\u0432", nameEn = "Plovdiv", country = (object?)null },
                        fullAddress = "Plovdiv Main Street 1", fullAddressEn = "Plovdiv Main Street 1"
                    },
                    shipmentTypes = new[] { shipmentType }
                }
            }
        })));
        using var client = new HttpClient(handler);
        var result = await Gateway(client).GetOfficesAsync(Connection(CourierProvider.Econt), "Plovdiv");
        Assert.True(result.Success);
        if (supported)
        {
            var office = Assert.Single(result.Offices);
            Assert.Equal("4001", office.Code);
            Assert.Equal("\u041f\u043b\u043e\u0432\u0434\u0438\u0432", office.City);
            Assert.Equal("Plovdiv Main Street 1", office.Address);
        }
        else Assert.Empty(result.Offices);
    }

    [Fact]
    public async Task Speedy_OfficeListRequiresOfficeAndParcelCashPickupFeatures()
    {
        using var handler = new StubHandler((message, body) =>
        {
            Assert.Equal("https://api.speedy.bg/v1/location/office", message.RequestUri!.AbsoluteUri);
            using var payload = JsonDocument.Parse(body);
            Assert.Equal("OFFICE", payload.RootElement.GetProperty("officeType").GetString());
            Assert.Equal(100, payload.RootElement.GetProperty("countryId").GetInt32());
            Assert.Contains("CASH_PAYMENT", payload.RootElement.GetProperty("officeFeatures").EnumerateArray().Select(v => v.GetString()));
            return Json("""
                {"offices":[
                  {"id":1,"name":"Office","type":"OFFICE","address":{"siteName":"Plovdiv","fullAddressString":"Main street","countryId":100}},
                  {"id":2,"name":"Locker","type":"APT","address":{"siteName":"Plovdiv"}},
                  {"id":3,"name":"Foreign","type":"OFFICE","address":{"siteName":"Plovdiv","countryId":300}},
                  {"id":4,"name":"No pickup","type":"OFFICE","pickUpAllowed":false,"address":{"siteName":"Plovdiv"}},
                  {"id":5,"name":"No cash","type":"OFFICE","cashPaymentAllowed":false,"address":{"siteName":"Plovdiv"}}
                ]}
                """);
        });
        using var client = new HttpClient(handler);
        var result = await Gateway(client).GetOfficesAsync(Connection(CourierProvider.Speedy), "Plovdiv");
        Assert.True(result.Success);
        Assert.Equal("1", Assert.Single(result.Offices).Code);
    }

    [Theory]
    [InlineData(CourierProvider.Econt)]
    [InlineData(CourierProvider.Speedy)]
    public async Task ForgedOrRetiredOfficeCannotReachCalculate(CourierProvider provider)
    {
        using var handler = new StubHandler((_, _) => Json("""{"offices":[]}"""));
        using var client = new HttpClient(handler);
        var request = Quote() with { Destination = new("Plovdiv", "", "999") };
        var result = await Gateway(client).CalculateAsync(Connection(provider), request);
        Assert.False(result.Success);
        Assert.Null(result.AmountEur);
        Assert.Equal(CourierErrorCode.InvalidDestination, result.ErrorCode);
        Assert.Single(handler.Requests);
        Assert.DoesNotContain("calculate", handler.Requests[0].Uri);
        Assert.DoesNotContain("createLabel", handler.Requests[0].Uri);
    }

    [Theory]
    [InlineData(CourierProvider.Econt)]
    [InlineData(CourierProvider.Speedy)]
    public async Task ValidOfficeIsRecheckedAndOnlyOfficeIdentifierIsSentForRecipient(CourierProvider provider)
    {
        using var handler = new StubHandler((message, body) =>
        {
            if (message.RequestUri!.AbsoluteUri.Contains("getOffices"))
                return Json("""{"offices":[{"code":"11","name":"Other office","address":{"city":{"name":"Plovdiv"}}},{"code":"12","name":"Verified office","address":{"city":{"name":"Plovdiv"},"fullAddress":"Verified street 5"}}]}""");
            if (message.RequestUri.AbsoluteUri.EndsWith("location/office"))
                return Json("""{"offices":[{"id":11,"type":"OFFICE","name":"Other office","address":{"siteName":"Plovdiv"}},{"id":12,"type":"OFFICE","name":"Verified office","address":{"siteName":"Plovdiv","fullAddressString":"Verified street 5"}}]}""");
            using var payload = JsonDocument.Parse(body);
            if (provider == CourierProvider.Econt)
            {
                var label = payload.RootElement.GetProperty("label");
                Assert.Equal("12", label.GetProperty("receiverOfficeCode").GetString());
                Assert.False(label.TryGetProperty("receiverAddress", out _));
                return Json("""{"label":{"totalPrice":5,"currency":"EUR"}}""");
            }
            var recipient = payload.RootElement.GetProperty("recipient");
            Assert.Equal(12, recipient.GetProperty("pickupOfficeId").GetInt32());
            Assert.False(recipient.TryGetProperty("addressLocation", out _));
            return Json("""{"calculations":[{"serviceId":505,"price":{"total":5,"currency":"EUR"}}]}""");
        });
        using var client = new HttpClient(handler);
        var result = await Gateway(client).CalculateAsync(Connection(provider),
            Quote() with { Destination = new("Plovdiv", "", "12") });
        Assert.True(result.Success);
        Assert.Equal(new CourierOffice("12", "Verified office", "Plovdiv", "Verified street 5"), result.Office);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Theory]
    [InlineData(CourierProvider.Econt, false)]
    [InlineData(CourierProvider.Econt, true)]
    [InlineData(CourierProvider.Speedy, false)]
    [InlineData(CourierProvider.Speedy, true)]
    public async Task FailedQuoteDoesNotRetainPreviouslyValidatedOffice(CourierProvider provider, bool networkFailure)
    {
        using var handler = new StubHandler((message, _) =>
        {
            if (message.RequestUri!.AbsoluteUri.Contains("getOffices"))
                return Json("""{"offices":[{"code":"12","name":"Verified office","address":{"city":{"name":"Plovdiv"}}}]}""");
            if (message.RequestUri.AbsoluteUri.EndsWith("location/office"))
                return Json("""{"offices":[{"id":12,"type":"OFFICE","name":"Verified office","address":{"siteName":"Plovdiv"}}]}""");
            if (networkFailure) throw new HttpRequestException("Synthetic failure");
            return Json("""{"error":{"message":"Synthetic quote rejection"}}""");
        });
        using var client = new HttpClient(handler);
        var result = await Gateway(client).CalculateAsync(Connection(provider),
            Quote() with { Destination = new("Plovdiv", "", "12") });
        Assert.False(result.Success);
        Assert.Null(result.AmountEur);
        Assert.Null(result.Office);
        Assert.Equal(networkFailure ? CourierErrorCode.Unavailable : CourierErrorCode.Rejected, result.ErrorCode);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Theory]
    [InlineData("{}", CourierErrorCode.InvalidResponse)]
    [InlineData("not json", CourierErrorCode.InvalidResponse)]
    [InlineData("{\"label\":{\"currency\":\"EUR\"}}", CourierErrorCode.InvalidResponse)]
    [InlineData("{\"label\":{\"currency\":\"BGN\",\"totalPrice\":8}}", CourierErrorCode.UnsupportedCurrency)]
    [InlineData("{\"label\":{\"currency\":\"EUR\",\"totalPrice\":-1}}", CourierErrorCode.InvalidResponse)]
    [InlineData("{\"type\":\"Error\",\"message\":\"synthetic-secret in error\"}", CourierErrorCode.Rejected)]
    [InlineData("{\"error\":{\"message\":\"private information\"}}", CourierErrorCode.Rejected)]
    public async Task Econt_InvalidResponsesNeverBecomeZeroPriceOrExposeProviderText(string response, CourierErrorCode code)
    {
        using var handler = new StubHandler((_, _) => Json(response));
        using var client = new HttpClient(handler);
        var result = await Gateway(client).CalculateAsync(Connection(CourierProvider.Econt), Quote());
        Assert.False(result.Success);
        Assert.Null(result.AmountEur);
        Assert.Equal(code, result.ErrorCode);
        Assert.DoesNotContain("synthetic-secret", result.ToString());
        Assert.DoesNotContain("private information", result.ToString());
    }

    [Theory]
    [InlineData("{\"calculations\":[{\"serviceId\":999,\"price\":{\"total\":5,\"currency\":\"EUR\"}}]}", CourierErrorCode.InvalidResponse)]
    [InlineData("{\"calculations\":[{\"serviceId\":505,\"error\":{\"message\":\"private data\"}}]}", CourierErrorCode.Rejected)]
    [InlineData("{\"calculations\":[{\"serviceId\":505,\"price\":{\"total\":5,\"currency\":\"BGN\"}}]}", CourierErrorCode.UnsupportedCurrency)]
    [InlineData("{\"calculations\":[{\"serviceId\":505},{\"serviceId\":505}]}", CourierErrorCode.InvalidResponse)]
    public async Task Speedy_RequiresUniqueSuccessfulSelectedServiceInEuros(string response, CourierErrorCode code)
    {
        using var handler = new StubHandler((_, _) => Json(response));
        using var client = new HttpClient(handler);
        var result = await Gateway(client).CalculateAsync(Connection(CourierProvider.Speedy), Quote());
        Assert.False(result.Success);
        Assert.Null(result.AmountEur);
        Assert.Equal(code, result.ErrorCode);
    }

    [Fact]
    public async Task MissingConfigurationCannotIssueAnyRequest()
    {
        using var handler = new StubHandler((_, _) => throw new InvalidOperationException("Network must not be attempted."));
        using var client = new HttpClient(handler);
        var gateway = Gateway(client);
        var result = await gateway.CalculateAsync(new CourierConnection { Provider = CourierProvider.Econt }, Quote());
        Assert.Equal(CourierErrorCode.NotConfigured, result.ErrorCode);
        Assert.Empty(handler.Requests);
        Assert.DoesNotContain("synthetic-secret", Connection(CourierProvider.Econt).ToString());
    }

    [Fact]
    public async Task InvalidParcelsAndDestinationCannotIssueAnyRequest()
    {
        using var handler = new StubHandler((_, _) => throw new InvalidOperationException("Network must not be attempted."));
        using var client = new HttpClient(handler);
        var gateway = Gateway(client);
        var invalid = Quote() with { Parcels = [new CourierParcel(0m, 1m, 1m, 1m)] };
        Assert.Equal(CourierErrorCode.InvalidParcels,
            (await gateway.CalculateAsync(Connection(CourierProvider.Econt), invalid)).ErrorCode);
        invalid = Quote() with { Parcels = [.. TwoParcels(), new(1m, 1m, 1m, 0m)], Destination = new("Plovdiv", "", "12") };
        Assert.Equal(CourierErrorCode.InvalidParcels,
            (await gateway.CalculateAsync(Connection(CourierProvider.Econt), invalid)).ErrorCode);
        invalid = Quote() with { Parcels = Enumerable.Repeat(new CourierParcel(1m, 1m, 1m, 1m), 501).ToArray() };
        Assert.Equal(CourierErrorCode.InvalidParcels,
            (await gateway.CalculateAsync(Connection(CourierProvider.Econt), invalid)).ErrorCode);
        invalid = Quote() with { Destination = new("Plovdiv", "4000", Address: "") };
        Assert.Equal(CourierErrorCode.InvalidDestination,
            (await gateway.CalculateAsync(Connection(CourierProvider.Econt), invalid)).ErrorCode);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(true, false, 8000)]
    [InlineData(false, false, 8000)]
    [InlineData(true, true, 4439)]
    [InlineData(false, true, 0)]
    public async Task Econt_QuotesAllBoxesInOneShipmentWithOneCollection(bool office, bool senderPays, int collectionCents)
    {
        var collection = collectionCents / 100m;
        using var handler = new StubHandler((message, body) =>
        {
            if (message.RequestUri!.AbsoluteUri.Contains("getOffices"))
            {
                Assert.True(office);
                return Json("""{"offices":[{"code":"12","name":"Verified","address":{"city":{"name":"Пловдив"}}}]}""");
            }
            Assert.EndsWith("/Shipments/LabelService.createLabel.json", message.RequestUri.AbsoluteUri);
            using var json = JsonDocument.Parse(body);
            Assert.Equal("calculate", json.RootElement.GetProperty("mode").GetString());
            var label = json.RootElement.GetProperty("label");
            Assert.Equal("pack", label.GetProperty("shipmentType").GetString());
            Assert.Equal(2, label.GetProperty("packCount").GetInt32());
            Assert.Equal(3.625m, label.GetProperty("weight").GetDecimal());
            Assert.False(label.TryGetProperty("shipmentDimensionsW", out _));
            Assert.False(label.TryGetProperty("shipmentDimensionsH", out _));
            Assert.False(label.TryGetProperty("shipmentDimensionsL", out _));
            var packs = label.GetProperty("packs");
            Assert.Equal(2, packs.GetArrayLength());
            var expected = TwoParcels();
            for (int i = 0; i < expected.Count; i++)
            {
                Assert.Equal(4, packs[i].EnumerateObject().Count());
                Assert.Equal(expected[i].WidthCm, packs[i].GetProperty("width").GetDecimal());
                Assert.Equal(expected[i].HeightCm, packs[i].GetProperty("height").GetDecimal());
                Assert.Equal(expected[i].DepthCm, packs[i].GetProperty("length").GetDecimal());
                Assert.Equal(expected[i].WeightKg, packs[i].GetProperty("weight").GetDecimal());
            }
            Assert.Equal(senderPays ? 0 : 100, label.GetProperty("paymentReceiverAmount").GetInt32());
            if (collection > 0)
            {
                Assert.Equal(collection, label.GetProperty("services").GetProperty("cdAmount").GetDecimal());
                Assert.Equal("EUR", label.GetProperty("services").GetProperty("cdCurrency").GetString());
            }
            else Assert.False(label.TryGetProperty("services", out _));
            if (office)
            {
                Assert.Equal("12", label.GetProperty("receiverOfficeCode").GetString());
                Assert.False(label.TryGetProperty("receiverAddress", out _));
            }
            else
            {
                Assert.False(label.TryGetProperty("receiverOfficeCode", out _));
                Assert.Equal("Main street 1", label.GetProperty("receiverAddress").GetProperty("fullAddress").GetString());
            }
            return Json("""{"label":{"currency":"EUR","totalPrice":12.37}}""");
        });
        using var client = new HttpClient(handler);
        var destination = new CourierDestination("Пловдив", office ? "" : "4000", office ? "12" : null,
            office ? null : "Main street 1") { SettlementCode = "56784" };
        var request = Quote(senderPays) with { Destination = destination, Parcels = TwoParcels(), CashOnDelivery = collection };
        var result = await Gateway(client).CalculateAsync(Connection(CourierProvider.Econt), request);
        Assert.True(result.Success);
        Assert.Equal(12.37m, result.AmountEur);
        Assert.Equal(office ? "12" : null, result.Office?.Code);
        Assert.Equal(office ? 2 : 1, handler.Requests.Count);
        Assert.Single(handler.Requests, r => r.Uri.Contains("createLabel"));
    }

    [Fact]
    public async Task Econt_RepeatedBoxesAtTheSharedLimitAreNotMergedOrTruncated()
    {
        var parcels = Enumerable.Repeat(new CourierParcel(0.125m, 22.01m, 11.09m, 18.5m), CourierGateway.MaxQuoteParcels).ToArray();
        using var handler = new StubHandler((_, body) =>
        {
            using var json = JsonDocument.Parse(body);
            var label = json.RootElement.GetProperty("label");
            Assert.Equal(parcels.Length, label.GetProperty("packCount").GetInt32());
            Assert.Equal(parcels.Length * 0.125m, label.GetProperty("weight").GetDecimal());
            Assert.Equal(parcels.Length, label.GetProperty("packs").GetArrayLength());
            Assert.All(label.GetProperty("packs").EnumerateArray(), p => Assert.Equal(11.09m, p.GetProperty("height").GetDecimal()));
            return Json("""{"label":{"currency":"EUR","totalPrice":40}}""");
        });
        using var client = new HttpClient(handler);
        var result = await Gateway(client).CalculateAsync(Connection(CourierProvider.Econt),
            Quote() with { Parcels = parcels });
        Assert.True(result.Success);
        Assert.Equal(40m, result.AmountEur);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("""{"error":{"message":"Rejected packs"},"label":{"currency":"EUR","totalPrice":0}}""", CourierErrorCode.Rejected)]
    [InlineData("""{"label":{"currency":"EUR"}}""", CourierErrorCode.InvalidResponse)]
    public async Task Econt_FailedMultiParcelQuoteDoesNotRetryWithPartialDimensions(string response, CourierErrorCode expected)
    {
        using var handler = new StubHandler((_, _) => Json(response));
        using var client = new HttpClient(handler);
        var result = await Gateway(client).CalculateAsync(Connection(CourierProvider.Econt),
            Quote() with { Parcels = TwoParcels() });
        Assert.False(result.Success);
        Assert.Null(result.AmountEur);
        Assert.Equal(expected, result.ErrorCode);
        Assert.Single(handler.Requests);
    }

    private const string EcontCollectionError = """
        {"type":"ExException","fields":[],"message":"Сумата дължима към подател превишава допустимото по закона за плащанията в брой в размер на 5112.92€."}
        """;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Econt_TheSameFifteenBoxesCanBePricedWithoutCollection(bool collect)
    {
        var boxes = Enumerable.Repeat(new CourierParcel(15m, 30m, 120m, 10m), 14)
            .Append(new CourierParcel(30m, 60m, 60m, 100m)).ToArray();
        using var handler = new StubHandler((request, body) =>
        {
            using var json = JsonDocument.Parse(body);
            var label = json.RootElement.GetProperty("label");
            Assert.Equal(240m, label.GetProperty("weight").GetDecimal());
            Assert.Equal(15, label.GetProperty("packs").GetArrayLength());
            if (!collect)
            {
                Assert.False(label.TryGetProperty("services", out _));
                return Json("""{"label":{"currency":"EUR","totalPrice":75.61}}""");
            }
            Assert.Equal(5130m, label.GetProperty("services").GetProperty("cdAmount").GetDecimal());
            var error = Json(EcontCollectionError);
            error.StatusCode = HttpStatusCode.InternalServerError;
            return error;
        });
        using var client = new HttpClient(handler);
        var result = await Gateway(client).CalculateAsync(Connection(CourierProvider.Econt),
            Quote() with { GoodsAmount = 5130m, CashOnDelivery = collect ? 5130m : 0m, Parcels = boxes, SenderPays = true });
        Assert.Equal(!collect, result.Success);
        Assert.Equal(collect ? CourierErrorCode.CashOnDeliveryLimit : (CourierErrorCode?)null, result.ErrorCode);
        Assert.Equal(collect ? null : (decimal?)75.61m, result.AmountEur);
        Assert.DoesNotContain("5112", result.ToString());
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(200, "Размерите на колета превишават допустимите за този офис.", CourierErrorCode.UnsupportedParcels)]
    [InlineData(517, "Теглото на пратката надвишава максималното за този офис.", CourierErrorCode.UnsupportedParcels)]
    [InlineData(500, "Грешка при изчисляване на теглото на пратката.", CourierErrorCode.Unavailable)]
    [InlineData(401, "Теглото на пратката надвишава максималното.", CourierErrorCode.Rejected)]
    [InlineData(400, "Невалидни данни за подател.", CourierErrorCode.Rejected)]
    public async Task Econt_OnlyExplicitPackageLimitsRefuseShipment(int status, string message, CourierErrorCode expected)
    {
        using var handler = new StubHandler((_, _) =>
        {
            var response = Json(JsonSerializer.Serialize(new { type = "ExInvalidParam", message }));
            response.StatusCode = (HttpStatusCode)status;
            return response;
        });
        using var client = new HttpClient(handler);
        var result = await Gateway(client).CalculateAsync(Connection(CourierProvider.Econt), Quote());
        Assert.False(result.Success);
        Assert.Null(result.AmountEur);
        Assert.Equal(expected, result.ErrorCode);
        Assert.DoesNotContain(message, result.ToString());
    }

    [Fact]
    public async Task EcontSandboxUsesOnlyItsFixedDemoHost()
    {
        using var handler = new StubHandler((message, _) =>
        {
            Assert.Equal("https://demo.econt.com/ee/services/Nomenclatures/NomenclaturesService.getOffices.json", message.RequestUri!.AbsoluteUri);
            return Json("""{"offices":[]}""");
        });
        using var client = new HttpClient(handler);
        var result = await Gateway(client).GetOfficesAsync(new CourierConnection
        {
            Provider = CourierProvider.Econt, UseSandbox = true, UserName = "synthetic-user", Password = "synthetic-secret"
        }, "Plovdiv");
        Assert.True(result.Success);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, CourierErrorCode.Rejected)]
    [InlineData(HttpStatusCode.Redirect, CourierErrorCode.Unavailable)]
    [InlineData(HttpStatusCode.InternalServerError, CourierErrorCode.Unavailable)]
    public async Task HttpErrorsRemainUnavailableWithoutProviderBody(HttpStatusCode status, CourierErrorCode error)
    {
        using var handler = new StubHandler((_, _) => new HttpResponseMessage(status)
        { Content = new StringContent("synthetic-secret and private account data") });
        using var client = new HttpClient(handler);
        var result = await Gateway(client).CalculateAsync(Connection(CourierProvider.Econt), Quote());
        Assert.False(result.Success);
        Assert.Null(result.AmountEur);
        Assert.Equal(error, result.ErrorCode);
        Assert.DoesNotContain("synthetic-secret", result.ToString());
    }

    [Fact]
    public async Task OversizedResponseIsRejected()
    {
        using var handler = new StubHandler((_, _) => Json(new string('x', CourierGateway.MaxResponseBytes + 1)));
        using var client = new HttpClient(handler);
        var result = await Gateway(client).GetOfficesAsync(Connection(CourierProvider.Econt), "Plovdiv");
        Assert.Equal(CourierErrorCode.InvalidResponse, result.ErrorCode);
    }

    [Fact]
    public async Task NetworkFailureDoesNotExposeExceptionOrCredential()
    {
        using var handler = new StubHandler((_, _) => throw new HttpRequestException("synthetic-secret"));
        using var client = new HttpClient(handler);
        var result = await Gateway(client).CalculateAsync(Connection(CourierProvider.Econt), Quote());
        Assert.Equal(CourierErrorCode.Unavailable, result.ErrorCode);
        Assert.DoesNotContain("synthetic-secret", result.ToString());
    }

    [Fact]
    public async Task CallerCancellationPropagates()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var handler = new StubHandler((_, _) => throw new OperationCanceledException(cancellation.Token));
        using var client = new HttpClient(handler);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Gateway(client)
            .CalculateAsync(Connection(CourierProvider.Econt), Quote(), cancellation.Token));
    }

    [Fact]
    public void ProductionHandlerDoesNotFollowRedirectsOrPersistCookies()
    {
        using var handler = CourierGateway.CreateHandler();
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
    }

    private static CourierGateway Gateway(HttpClient client) => new(client, TestSettlements.Instance);

    private static CourierConnection Connection(CourierProvider provider) => new()
    {
        Provider = provider, UserName = "synthetic-user", Password = "synthetic-secret",
        SenderClientNumber = provider == CourierProvider.Econt ? "sender-account" : "1234",
        SenderOfficeCode = "1001", SenderName = "Synthetic Shop", SenderPhone = "0888888888", ServiceId = 505
    };

    private static CourierQuoteRequest Quote(bool senderPays = false) => new(
        new("Plovdiv", "4000", Address: "Main street 1"),
        [new(0.125m, 20.01m, 10m, 15m)], 80m, senderPays);
    private static IReadOnlyList<CourierParcel> TwoParcels() =>
        [new(0.125m, 20.01m, 10m, 15m), new(3.5m, 50m, 12m, 32.5m)];
    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK)
    { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(string Uri, string Body)> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.RequestUri!.AbsoluteUri, body));
            return respond(request, body);
        }
    }
}
