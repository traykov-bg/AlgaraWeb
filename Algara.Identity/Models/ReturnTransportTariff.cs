namespace Algara.Identity.Models;

// Each edition preserves the price pair and locality names published together.
// Clearing both prices also creates an edition so previous terms remain reproducible.
public sealed class ReturnTransportTariff
{
    public int Id { get; init; }
    public decimal? InsideFee { get; init; }
    public decimal? OutsideFee { get; init; }
    public string FreeSettlementCodes { get; init; } = string.Empty;
    public string ZoneDescription { get; init; } = string.Empty;
}
