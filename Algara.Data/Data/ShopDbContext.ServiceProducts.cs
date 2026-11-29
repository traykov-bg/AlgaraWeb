using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Data.Data;

public partial class ShopDbContext
{
    public DbSet<ServiceProductRegister> ServiceProductRegisters { get; set; } = null!;

    private static void ConfigureServiceProducts(ModelBuilder model)
    {
        model.Entity<Product>().ToTable("Products", t => t.HasCheckConstraint("CK_Products_Service",
            "[IsService] = 0 OR ([StockQuantity] IS NULL AND [OptionKind] = 0 AND [IsUpholstered] = 0 AND [AllowsCourier] = 0 AND [UseCatalogDimensionsForShipping] = 0)"));
        model.Entity<ServiceProductRegister>(b =>
        {
            b.HasKey(r => r.Register);
            b.Property(r => r.Register).HasMaxLength(40);
            b.Property(r => r.RowVersion).IsRowVersion();
            b.HasOne(r => r.Product).WithMany().HasForeignKey(r => r.ProductN).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(r => r.ProductN).IsUnique().HasFilter("[ProductN] IS NOT NULL");
            b.ToTable("ServiceProductRegisters", t => t.HasCheckConstraint("CK_ServiceProductRegisters_Role",
                "[Register] IN ('Stoka.Dostavka', 'Stoka.Montaj', 'Stoka.DrugaUsluga')"));
            b.HasData(ServiceProductRoles.All.Select(key => new { Register = key }));
        });
    }
}
