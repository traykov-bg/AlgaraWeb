namespace Algara.Identity.Models;

public sealed class TransportConfiguration
{
    public int Id { get; set; } = 1;
    public bool Enabled { get; set; } = true;
    public decimal OutsideFee { get; set; } = 100m;
    public decimal? ReturnInsideFee { get; set; }
    public decimal? ReturnOutsideFee { get; set; }
    public decimal FreeCourierThreshold { get; set; } = 100m;
    public bool FreeCourierEnabled { get; set; } = true;
    public bool OfferTransportFallback { get; set; } = true;
    public string FreeSettlementCodes { get; set; } = string.Empty;
    public byte[] RowVersion { get; set; } = [];
}
