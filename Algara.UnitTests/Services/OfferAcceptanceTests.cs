using Algara.Data.Models;
using Algara.Identity.Data;
using Algara.Web.Services.Inquiries;
using Algara.Web.ViewModels;

namespace Algara.UnitTests.Services;

public sealed class OfferAcceptanceTests
{
    private readonly FurnitureInquiry inquiry = new() { N = 8, Status = InquiryStatus.Accepted };
    private readonly InquiryOffer offer = new() { N = 12, InquiryN = 8, AtUtc = DateTime.UnixEpoch };
    private readonly InquiryEvent decision = new()
    {
        N = 39, InquiryN = 8, Action = "Accept", Status = InquiryStatus.Accepted,
        AtUtc = DateTime.UnixEpoch.AddDays(1), Note = OfferAcceptance.Note(12)
    };

    [Theory]
    [InlineData("Accept", true, 1, PolicyVersions.Checkout, null)]
    [InlineData("Accept", false, 1, PolicyVersions.Checkout, "Agreement")]
    [InlineData("Accept", true, 0, PolicyVersions.Checkout, "Invalid")]
    [InlineData("Accept", true, 1, null, "Changed")]
    [InlineData("Accept", true, 1, "1.0/" + PolicyVersions.Privacy, "Changed")]
    [InlineData("Accept", true, 1, PolicyVersions.Terms + "/1.0", "Changed")]
    [InlineData("Complete", true, 0, null, null)]
    [InlineData("Complete", false, 1, PolicyVersions.Checkout, "Agreement")]
    [InlineData("Decline", false, 1, "1.0/1.0", null)]
    [InlineData("Decline", false, 0, null, null)]
    public void OnlyCustomerAcceptanceRequiresCurrentPolicies(string command, bool agreed,
        int offers, string? revision, string? error)
    {
        var form = new InquiryUpdate { Command = command, Agreement = agreed, PolicyRevision = revision };
        Assert.Equal(error, InquiryService.DecisionError(form, offers));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("customer", 15)]
    public void CustomerDecisionIdentifiesTheOfferAndBothPolicies(string? customerId, int? userN)
    {
        inquiry.CustomerId = decision.ActorId = customerId;
        Assert.Equal(new OfferAcceptance(39, 12, decision.AtUtc, PolicyVersions.Terms, PolicyVersions.Privacy),
            OfferAcceptance.Read(inquiry, offer, decision, userN));
    }

    [Fact]
    public void LaterConversionKeepsTheVersionsActuallyAccepted()
    {
        decision.Note = "Offer #12; Policies=2.1/1.4";
        Assert.Equal(new OfferAcceptance(39, 12, decision.AtUtc, "2.1", "1.4"),
            OfferAcceptance.Read(inquiry, offer, decision, null));
    }

    [Theory]
    [InlineData("Offer #12; ")]
    [InlineData("Offer #12; Policies=2.4")]
    [InlineData("Offer #12; Policies=2.4/")]
    [InlineData("Offer #12; Policies=/2.3")]
    [InlineData("Offer #12; Policies=2.4/2.3/1.0")]
    [InlineData("Offer #12; Policies=2.4/2.3; extra")]
    [InlineData("Offer #12; Policies=unknown/2.3")]
    [InlineData("Offer #120; Policies=2.4/2.3")]
    public void LegacyIncompleteAndUnrelatedRecordsAreNotEvidence(string note)
    {
        decision.Note = note;
        Assert.Null(OfferAcceptance.Read(inquiry, offer, decision, null));
    }

    [Theory]
    [InlineData("Complete")]
    [InlineData("Offer")]
    [InlineData("Note")]
    public void StaffTextCannotCreateCustomerConsent(string action)
    {
        decision.Action = action;
        Assert.Null(OfferAcceptance.Read(inquiry, offer, decision, null));
    }

    [Fact]
    public void ANewOfferCannotReuseThePreviousAcceptance()
    {
        Assert.Null(OfferAcceptance.Read(inquiry, offer, null, null));
        offer.N++;
        Assert.Null(OfferAcceptance.Read(inquiry, offer, decision, null));
    }

    [Fact]
    public void AnAcceptanceBelongsToOneInquiryAndOneCustomer()
    {
        Assert.Null(OfferAcceptance.Read(inquiry, offer, decision, 15));
        inquiry.CustomerId = "customer";
        Assert.Null(OfferAcceptance.Read(inquiry, offer, decision, 15));
        decision.ActorId = "another";
        Assert.Null(OfferAcceptance.Read(inquiry, offer, decision, 15));
        decision.ActorId = inquiry.CustomerId;
        decision.InquiryN++;
        Assert.Null(OfferAcceptance.Read(inquiry, offer, decision, 15));
    }

    [Fact]
    public void AnAcceptanceCannotPredateTheOffer()
    {
        decision.AtUtc = offer.AtUtc.AddSeconds(-1);
        Assert.Null(OfferAcceptance.Read(inquiry, offer, decision, null));
    }
}
