namespace Algara.Data.Models;

/// <summary>One account membership per partner, retained when revoked for concurrency checks.</summary>
public class PartnerAccountLink
{
    // References Users.N in IdentityDbContext; the database constraint is added in the migration.
    public int UserN { get; set; }
    public int PartnerN { get; set; }
    public Partner Partner { get; set; } = null!;
    public bool IsActive { get; set; } = true;
    public bool CanViewSiteOrders { get; set; }
    public bool CanManageSiteOrderAccess { get; set; }
    public byte[] RowVersion { get; set; } = [];
}
