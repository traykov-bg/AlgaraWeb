namespace Algara.Web.Services.Email;

public sealed class StoreContactOptions
{
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string Hours { get; set; } = "09:00 – 18:00";

    // Only an explicitly configured store inbox may receive visitor messages via the outbox.
    public string? Recipient { get; set; }
    public bool CanSubmit => EmailOutboxFactory.IsMailbox(Recipient);
    public string PublicEmail => EmailOutboxFactory.IsMailbox(Email) ? Email! : "info@algara.bg";

    public string? DialNumber
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Phone) ||
                Phone.Any(c => !char.IsAsciiDigit(c) && c is not (' ' or '+' or '-' or '(' or ')'))) return null;
            var digits = string.Concat(Phone.Where(char.IsAsciiDigit));
            return digits.Length is >= 7 and <= 15 ? (Phone.StartsWith('+') ? "+" : "") + digits : null;
        }
    }
}
