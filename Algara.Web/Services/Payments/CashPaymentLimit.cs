namespace Algara.Web.Services.Payments;

/// <summary>Cash and COD limit for the full sale, including any instalments.</summary>
public static class CashPaymentLimit
{
    // Store launch in 2027. Art. 3(1), items 1–2 ZOPB, State Gazette 115/2026, §§ 79–80.
    public const decimal Threshold = 5113m;

    public static bool Reached(decimal total) => total >= Threshold;

    // The store treats collection by its couriers as cash. Bank transfers and POS are separate methods.
    public static bool Applies(int methodN, decimal total) => methodN is 1 or 4 && Reached(total);

    public static string Message =>
        $"При обща стойност от {Threshold:N2} € включително не се приемат плащания в брой или с наложен платеж, дори за част от сумата. Изберете безкасов начин на плащане.";
}
