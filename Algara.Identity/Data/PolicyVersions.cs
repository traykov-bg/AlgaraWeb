using Algara.Identity.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Identity.Data;

// Each revision identifies one text. Change the corresponding version when editing that text.
public static class PolicyVersions
{
    public const string Terms = "2.5";
    public const string Privacy = "2.3";
    public const string Marketing = "1.0";
    public static readonly DateOnly TermsDate = new(2027, 1, 1);
    public static readonly DateOnly PrivacyDate = new(2026, 12, 30);

    public const string Checkout = Terms + "/" + Privacy;
    public const string Registration = Checkout + "/" + Marketing;

    // The base edition applies before the first published tariff. An edition suffix
    // identifies the exact list of places and prices, including a later withdrawal.
    public static string TermsFor(int tariffId) => tariffId == 0 ? Terms :
        FormattableString.Invariant($"{Terms}.{tariffId}");
    public static string CheckoutFor(int tariffId) => TermsFor(tariffId) + "/" + Privacy;
    public static string RegistrationFor(int tariffId) => CheckoutFor(tariffId) + "/" + Marketing;

    public static Task<int> CurrentTariffIdAsync(IdentityDbContext db, CancellationToken ct = default) =>
        db.Set<ReturnTransportTariff>().OrderByDescending(t => t.Id).Select(t => t.Id).FirstOrDefaultAsync(ct);
}
