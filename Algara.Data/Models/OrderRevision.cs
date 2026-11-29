namespace Algara.Data.Models;

public sealed class OrderRevision
{
    public int N { get; set; }
    public int OrderN { get; set; }
    public Order Order { get; set; } = null!;
    public string BeforeJson { get; set; } = "";
    public string AfterJson { get; set; } = "";
    public string Reason { get; set; } = "";
    public string ActorId { get; set; } = "";
    public DateTime AgreedAtUtc { get; set; }
    public decimal BeforeTotal { get; set; }
    public decimal AfterTotal { get; set; }
}
