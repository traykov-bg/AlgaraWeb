namespace Algara.Identity.Data;

// Each revision identifies one text. Change the corresponding version when editing that text.
public static class PolicyVersions
{
    public const string Terms = "2.4";
    public const string Privacy = "2.3";
    public const string Marketing = "1.0";
    public static readonly DateOnly TermsDate = new(2026, 12, 30);
    public static readonly DateOnly PrivacyDate = new(2026, 12, 30);

    public const string Checkout = Terms + "/" + Privacy;
    public const string Registration = Checkout + "/" + Marketing;
}
