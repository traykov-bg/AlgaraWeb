namespace Algara.Data.Models;

public sealed class DeliveryTimingSettings
{
    public int N { get; set; } = 1;
    public int ManufacturingDays { get; set; } = DeliveryPolicy.ManufacturingWorkingDays;
    public int TransportDays { get; set; } = DeliveryPolicy.DeliveryWorkingDays;
    public int CourierDays { get; set; } = DeliveryPolicy.DeliveryWorkingDays;
    public int PickupDays { get; set; } = 1;
    public bool Saturday { get; set; }
    public string ClosedDates { get; set; } = "";
    public byte[] RowVersion { get; set; } = [];
}
