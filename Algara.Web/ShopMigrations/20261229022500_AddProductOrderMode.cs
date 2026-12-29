using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations;

public partial class AddProductOrderMode : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>("OrderMode", "Products", type: "int", nullable: false, defaultValue: 0);
        // Preserve the previous manufacturing permission once, independently of future variant edits.
        migrationBuilder.Sql("UPDATE [Products] SET [OrderMode] = 1 WHERE [IsUpholstered] = 1 AND [IsService] = 0;");
        migrationBuilder.AddCheckConstraint("CK_Products_OrderMode", "Products",
            "[OrderMode] IN (0, 1, 2) AND ([IsService] = 0 OR [OrderMode] = 0)");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            IF EXISTS (SELECT 1 FROM [Products] WHERE [OrderMode] <> CONVERT(int, [IsUpholstered]))
                THROW 51087, 'Independent product order modes would be lost on downgrade.', 1;
            """);
        migrationBuilder.DropCheckConstraint("CK_Products_OrderMode", "Products");
        migrationBuilder.DropColumn("OrderMode", "Products");
    }
}
