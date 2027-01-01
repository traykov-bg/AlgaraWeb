using Algara.Data.Models;
using Algara.Identity.Data;

namespace Algara.Web.Services.Inquiries;

// This is the customer's acceptance of a specific offer, before the staff member
// records the final delivery and payment agreement as a separate offer revision.
internal sealed record OfferAcceptance(int EventN, int OfferN, DateTime AtUtc, string Terms, string Privacy)
{
    internal static string Note(int offerN, int tariffId = 0) =>
        FormattableString.Invariant($"Offer #{offerN}; Policies={PolicyVersions.CheckoutFor(tariffId)}");

    internal static OfferAcceptance? Read(FurnitureInquiry inquiry, InquiryOffer offer, InquiryEvent? decision,
        int? orderUserN)
    {
        // A guest's link does not establish consent by a subsequently selected account.
        if (inquiry.CustomerId == null && orderUserN.HasValue) return null;
        if (inquiry.Status != InquiryStatus.Accepted || offer.InquiryN != inquiry.N ||
            decision is not { Action: "Accept", Status: InquiryStatus.Accepted } ||
            decision.InquiryN != inquiry.N || decision.ActorId != inquiry.CustomerId ||
            decision.AtUtc == default || decision.AtUtc < offer.AtUtc) return null;

        // Historical events contained just "Offer #N; ". Never infer today's policies.
        var prefix = FormattableString.Invariant($"Offer #{offer.N}; Policies=");
        if (!decision.Note.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var versions = decision.Note[prefix.Length..].Split('/');
        if (versions.Length != 2 || !versions.All(v => Version.TryParse(v, out var version) && version.ToString() == v))
            return null;

        return new(decision.N, offer.N, decision.AtUtc, versions[0], versions[1]);
    }
}
