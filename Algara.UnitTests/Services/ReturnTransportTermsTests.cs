using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Identity.Data;
using Algara.Identity.Models;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Inquiries;
using Algara.Web.Services.Shipping;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.DataProtection;
using Place = Algara.Web.Services.Shipping.Settlement;

namespace Algara.UnitTests.Services;

public sealed class ReturnTransportTermsTests
{
    private static ReturnTransportTariff Rate(int id = 7, decimal inside = 12.5m, decimal outside = 84m)
        => new()
        {
            Id = id, InsideFee = inside, OutsideFee = outside,
            FreeSettlementCodes = "56784", ZoneDescription = "гр. Пловдив (общ. Пловдив, обл. Пловдив)"
        };

    private static Order Accepted(string version) => new()
    {
        TermsAcceptedAtUtc = DateTime.UnixEpoch,
        DeliverySnapshot = JsonSerializer.Serialize(new { TermsPolicyVersion = version })
    };

    private static string Withdrawal(Order order, ReturnTransportTariff? tariff = null)
    {
        var terms = Assert.IsType<ConfirmationTerms>(ConfirmationTerms.For(order, tariff));
        var section = Assert.Single(terms.Sections, s => s.Number == 7);
        Assert.DoesNotContain(section.Blocks, b => b.Kind == "returnTransport");
        return string.Join('\n', section.Blocks.Select(b => b.Text));
    }

    [Fact]
    public void ReturnAddressAndChargesAreFrozenEvenWhenPricesChange()
    {
        var rate = Rate();
        var order = Accepted(PolicyVersions.TermsFor(rate.Id));
        var text = Withdrawal(order, rate);
        Assert.Contains("„Освобождение“ № 39", text);
        Assert.Contains("12,50 €", text);
        Assert.Contains("84,00 €", text);
        Assert.Contains(rate.ZoneDescription, text);
        Assert.DoesNotContain("2.5.7", text);
        Assert.Null(ConfirmationTerms.For(order, Rate(8, 41m)));
        Assert.Null(ConfirmationTerms.For(order));
        Assert.DoesNotContain("12,50 €", Withdrawal(Accepted(PolicyVersions.TermsFor(8)), Rate(8, 41m)));
        Assert.Equal(text, Withdrawal(order, rate));
    }

    [Fact]
    public void ZeroIsPublishedAndDoesNotMeanBothFeesAreUnset()
    {
        var oneFree = Withdrawal(Accepted(PolicyVersions.TermsFor(7)), Rate(inside: 0));
        Assert.Contains("безплатно", oneFree);
        Assert.Contains("84,00 €", oneFree);
        Assert.DoesNotContain("поемаме разходите за връщането им", oneFree);
        var beforeSetup = Withdrawal(Accepted(PolicyVersions.TermsFor(0)));
        Assert.Contains("поемаме разходите за връщането им", beforeSetup);
        var cleared = Withdrawal(Accepted(PolicyVersions.TermsFor(9)), new ReturnTransportTariff { Id = 9 });
        Assert.Equal(beforeSetup, cleared);
        Assert.DoesNotContain("€", cleared);
    }

    [Fact]
    public void HistoricalTermsAreNotGivenNewPickupConditions()
    {
        var text = Withdrawal(Accepted("2.4"), Rate());
        Assert.DoesNotContain("„Освобождение“ № 39", text);
        Assert.DoesNotContain("12,50 €", text);
        Assert.Contains("При въпроси за предаването", text);
    }

    [Theory]
    [InlineData("2.5.0")]
    [InlineData("2.5.07")]
    [InlineData("2.5.7.1")]
    [InlineData("2.4.7")]
    [InlineData("2.5.7 ")]
    [InlineData("3.0.7")]
    public void UnknownTariffReferenceDoesNotInventAcceptedText(string version)
        => Assert.Null(ConfirmationTerms.For(Accepted(version), Rate()));

    [Fact]
    public void GroupingShowsHomonymsInTheirActualMunicipalitiesAndIsStable()
    {
        Place[] places = [
            new("00030", "с.", "Ливада", "Изток", "Север", "Livada"),
            new("00010", "с.", "Ливада", "Запад", "Север", "Livada"),
            new("00020", "с.", "Ясно", "Изток", "Север", "Yasno")
        ];
        var printed = ReturnTransportZones.Describe(places);
        Assert.Contains("с. Ливада (общ. Запад, обл. Север)", printed);
        Assert.Contains("с. Ливада, с. Ясно (общ. Изток, обл. Север)", printed);
        Assert.Equal(printed, ReturnTransportZones.Describe(places.Reverse()));
        var sizes = new Dictionary<(string, string), int> { [("Север", "Изток")] = 2, [("Север", "Запад")] = 4 };
        var grouped = ReturnTransportZones.Describe(places, sizes);
        Assert.Contains("всички населени места в общ. Изток, обл. Север", grouped);
        Assert.Contains("с. Ливада (общ. Запад, обл. Север)", grouped);
        Assert.DoesNotContain("с. Ясно", grouped);
    }

    [Fact]
    public void RequotingDoesNotReplaceTheEditionInTheOriginalCheckoutTicket()
    {
        var guest = new ClaimsPrincipal(new ClaimsIdentity());
        var tokens = new CheckoutTokens(new EphemeralDataProtectionProvider(), TimeProvider.System);
        var owner = CheckoutService.SubmissionOwner(guest);
        var encoded = tokens.Issue(owner, 17);
        var ticket = Assert.IsType<CheckoutTicket>(tokens.Read(encoded, owner));
        Assert.Equal(17, ticket.ReturnTariffId);
        Assert.Null(tokens.Read(encoded, "different"));
        Assert.Null(tokens.Read(tokens.Issue("checkout:2.4/2.3:guest"), owner));
    }

    [Fact]
    public void ANewTariffInvalidatesOfferAcceptanceOnlyAndPreservesEarlierEvidence()
    {
        var reply = new InquiryUpdate { Command = "Accept", Agreement = true, PolicyRevision = PolicyVersions.CheckoutFor(7) };
        Assert.Null(InquiryService.DecisionError(reply, 1, 7));
        Assert.Equal("Changed", InquiryService.DecisionError(reply, 1, 8));
        reply.Command = "Decline";
        reply.Agreement = false;
        Assert.Null(InquiryService.DecisionError(reply, 1, 8));
        var evidence = new InquiryEvent
        {
            InquiryN = 9, Action = "Accept", Status = InquiryStatus.Accepted,
            Note = OfferAcceptance.Note(4, 7), AtUtc = DateTime.UnixEpoch
        };
        var accepted = OfferAcceptance.Read(new() { N = 9, Status = InquiryStatus.Accepted },
            new() { N = 4, InquiryN = 9 }, evidence, null);
        Assert.Equal(PolicyVersions.TermsFor(7), accepted?.Terms);
        Assert.Equal(PolicyVersions.Privacy, accepted?.Privacy);
    }
}
