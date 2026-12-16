namespace Algara.Data.Models;

public sealed class RetailPartnerRegister
{
    public const int SingletonN = 1;

    public int N { get; set; } = SingletonN;
    public int? PartnerN { get; set; }
    public Partner? Partner { get; set; }
    public byte[] RowVersion { get; set; } = [];
}
