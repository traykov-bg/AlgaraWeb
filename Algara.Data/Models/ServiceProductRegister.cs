namespace Algara.Data.Models;

public static class ServiceProductRoles
{
    public const string Delivery = "Stoka.Dostavka";
    public const string Assembly = "Stoka.Montaj";
    public const string Additional = "Stoka.DrugaUsluga";
    public static IReadOnlyList<string> All { get; } = [Delivery, Assembly, Additional];
}

public sealed class ServiceProductRegister
{
    public string Register { get; set; } = string.Empty;
    public int? ProductN { get; set; }
    public Product? Product { get; set; }
    public byte[] RowVersion { get; set; } = [];
}
