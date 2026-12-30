using System.Security.Claims;
using Algara.Data.Models;
using Algara.Identity.Data;
using Algara.Identity.Models;
using Algara.Identity.Services;
using Algara.UnitTests.Controllers;
using Moq;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Inquiries;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Algara.UnitTests.Identity;

public sealed class PolicyVersionTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void RegistrationRecordsOnlyTheChoicesOffered(bool offered, bool marketing)
    {
        var data = new RegistrationData { TermsAccepted = true, MarketingConsent = marketing };
        var entries = data.Consents(42, DateTime.UnixEpoch, marketingOffered: offered);
        Assert.Equal(offered ? 3 : 2, entries.Count);
        Assert.All(entries, c =>
        {
            Assert.Equal(42, c.UserN);
            Assert.Equal(DateTime.UnixEpoch, c.ConsentedAt);
        });
        Assert.Equal(PolicyVersions.Terms, Assert.Single(entries, c => c.ConsentType == ConsentTypes.Terms && c.Granted).PolicyVersion);
        Assert.Equal(PolicyVersions.Privacy, Assert.Single(entries, c => c.ConsentType == ConsentTypes.Privacy && c.Granted).PolicyVersion);
        if (offered)
            Assert.Equal(PolicyVersions.Marketing, Assert.Single(entries, c => c.ConsentType == ConsentTypes.Marketing && c.Granted == marketing).PolicyVersion);
        Assert.DoesNotContain(entries, c => c.ConsentType == ConsentTypes.Age18);
    }

    [Fact]
    public void OrderHistoryShowsOnlyRecordedRevisionsAndRequiresAcceptanceTime()
    {
        var order = new Order { TermsAcceptedAtUtc = DateTime.UnixEpoch };
        Assert.Empty(PolicyRecord.ForOrder(order));
        order.DeliverySnapshot = """{"TermsPolicyVersion":"1.0"}""";
        Assert.Equal(new PolicyRecord(ConsentTypes.Terms, true, "1.0", DateTime.UnixEpoch),
            Assert.Single(PolicyRecord.ForOrder(order)));
        order.DeliverySnapshot = """{"TermsPolicyVersion":"2.3","PrivacyPolicyVersion":"1.4"}""";
        Assert.Collection(PolicyRecord.ForOrder(order),
            item => Assert.Equal("2.3", item.Version),
            item => Assert.Equal("1.4", item.Version));
        order.TermsAcceptedAtUtc = null;
        Assert.Empty(PolicyRecord.ForOrder(order));
    }

    [Fact]
    public void CannotRecordUnseenMarketingChoiceOrUnacceptedTerms()
    {
        var data = new RegistrationData { MarketingConsent = true };
        Assert.Throws<InvalidOperationException>(() => data.Consents(1, DateTime.UtcNow, marketingOffered: true));
        data.TermsAccepted = true;
        Assert.Throws<InvalidOperationException>(() => data.Consents(1, DateTime.UtcNow, marketingOffered: false));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("1.0/2.0/1.0")]
    [InlineData("2.0/1.0/1.0")]
    [InlineData("2.0/2.0/1.0")]
    [InlineData("2.1/2.1/1.0")]
    [InlineData("2.2/2.1/1.0")]
    [InlineData("2.3/2.2/1.0")]
    [InlineData("2.4/2.3/0.8")]
    public void AllRegistrationPagesResetStaleChoicesIncludingModelState(string? revision)
    {
        foreach (var form in new IRegistrationPolicies[] { new RegisterViewModel(), new ExternalRegistrationForm(), new AcceptInvitationForm() })
        {
            var state = new ModelStateDictionary();
            state.AddModelError("FirstName", "Invalid");
            state.SetModelValue("TermsAccepted", "true", "true");
            state.SetModelValue("MarketingConsent", "true", "true");
            form.PolicyRevision = revision;
            form.TermsAccepted = form.MarketingConsent = true;
            form.CheckRevision(state);
            Assert.False(form.TermsAccepted);
            Assert.False(form.MarketingConsent);
            Assert.Null(state["TermsAccepted"]!.AttemptedValue);
            Assert.Single(state["TermsAccepted"]!.Errors);
            Assert.False(state.ContainsKey("MarketingConsent"));
            Assert.Single(state["FirstName"]!.Errors);
        }
    }

    [Fact]
    public async Task EarlierCheckoutAndInquiryTokensCannotRecordNewRevisions()
    {
        var tokens = new CheckoutTokens(new EphemeralDataProtectionProvider(), TimeProvider.System);
        var guest = new ClaimsPrincipal(new ClaimsIdentity());
        var checkout = new CheckoutService(null!, null!, null!, tokens, null!, null!, TimeProvider.System);
        foreach (var owner in new[] { "guest", "checkout:1.0/2.0:guest", "checkout:2.0/1.0:guest", "checkout:2.0/2.0:guest", "checkout:2.3/2.2:guest" })
        {
            var form = new CheckoutForm { TermsAccepted = true, SubmissionToken = tokens.Issue(owner) };
            Assert.Equal("Expired", (await checkout.SubmitAsync(form, guest, default)).ErrorKey);
        }
        Assert.Equal("guest", CheckoutService.Owner(guest));
        Assert.Null(tokens.Read(tokens.Issue("inquiry:False:guest:"), InquiryService.Owner(guest, false)));
        Assert.Null(tokens.Read(tokens.Issue("inquiry:False:guest::1.0"), InquiryService.Owner(guest, false)));
        Assert.Equal("inquiry:True:guest:", InquiryService.Owner(guest, true));
    }

    [Theory]
    [InlineData("0.8")]
    [InlineData(null)]
    public async Task WithdrawalUsesActualPreviousGrantOrLeavesUnknownVersionEmpty(string? recorded)
    {
        var user = new ApplicationUser { N = 5, MarketingConsent = true };
        UserConsent[] entries = [
            new() { Id = 1, UserN = 9, ConsentType = ConsentTypes.Marketing, Granted = true, PolicyVersion = "another" },
            new() { Id = 2, UserN = 5, ConsentType = ConsentTypes.Terms, Granted = true, PolicyVersion = "terms" }
        ];
        if (recorded != null)
            entries = [.. entries, new() { Id = 3, UserN = 5, ConsentType = ConsentTypes.Marketing, Granted = true, PolicyVersion = recorded }];
        using var db = new IdentityServiceTestContext([user]);
        db.UserConsents = StaffAccessTestContext.CreateSet(entries);
        Mock.Get(db.UserConsents).Setup(s => s.Add(It.IsAny<UserConsent>())).Returns((UserConsent c) => db.Add(c));
        await MarketingConsentHistory.WithdrawAsync(db, user, null, null, default);
        await MarketingConsentHistory.WithdrawAsync(db, user, null, null, default);
        Assert.False(user.MarketingConsent);
        var withdrawal = Assert.Single(db.ChangeTracker.Entries<UserConsent>()).Entity;
        Assert.False(withdrawal.Granted);
        Assert.Equal(ConsentTypes.Marketing, withdrawal.ConsentType);
        Assert.Equal(recorded, withdrawal.PolicyVersion);
        Assert.All(entries, e => Assert.True(e.Granted));
    }
}
