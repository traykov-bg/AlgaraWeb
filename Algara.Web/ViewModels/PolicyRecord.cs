using Algara.Data.Models;
using Algara.Identity.Data;
using Algara.Web.Services;

namespace Algara.Web.ViewModels;

// Only public labels and dates belong in customer views, never the request/actor audit details.
public sealed record PolicyRecord(string Type, bool Granted, string? Version, DateTime AtUtc)
{
    public static IEnumerable<PolicyRecord> ForOrder(Order order)
    {
        if (order.TermsAcceptedAtUtc is not DateTime at) yield break;
        var snapshot = OrderSnapshotJson.Read(order.DeliverySnapshot);
        foreach (var type in new[] { ConsentTypes.Terms, ConsentTypes.Privacy })
        {
            var version = snapshot.Text(type + "PolicyVersion");
            if (!string.IsNullOrWhiteSpace(version))
                yield return new(type, true, version, at);
        }
    }
}
