using Algara.Identity.Data;

namespace Algara.Identity.Services
{
    /// <summary>
    /// Данни за регистрация — включва и consent информацията за audit trail.
    /// </summary>
    public class RegistrationData
    {
        public string Email { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
        public string FirstName { get; set; } = string.Empty;
        public string LastName { get; set; } = string.Empty;
        public string? PhoneNumber { get; set; }

        public bool MarketingConsent { get; set; }
        public bool TermsAccepted { get; set; }
        public int ReturnTariffId { get; init; }

        public string? IpAddress { get; set; }
        public string? UserAgent { get; set; }

        public IReadOnlyList<UserConsent> Consents(int userN, DateTime now, bool marketingOffered)
        {
            if (!TermsAccepted || ReturnTariffId < 0 || (!marketingOffered && MarketingConsent))
                throw new InvalidOperationException("Invalid registration preferences.");

            UserConsent Entry(string type, string version, bool granted) => new()
            {
                UserN = userN, ConsentType = type, PolicyVersion = version, Granted = granted,
                ConsentedAt = now, IpAddress = IpAddress, UserAgent = UserAgent
            };

            var entries = new List<UserConsent>
            {
                Entry(ConsentTypes.Terms, PolicyVersions.TermsFor(ReturnTariffId), true),
                Entry(ConsentTypes.Privacy, PolicyVersions.Privacy, true)
            };
            if (marketingOffered)
                entries.Add(Entry(ConsentTypes.Marketing, PolicyVersions.Marketing, MarketingConsent));
            return entries;
        }
    }
}
