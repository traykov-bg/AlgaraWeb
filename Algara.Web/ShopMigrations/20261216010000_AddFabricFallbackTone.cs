using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    public partial class AddFabricFallbackTone : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "HexColor", table: "Fabrics", type: "nvarchar(7)", maxLength: 7, nullable: true);
            migrationBuilder.AddCheckConstraint(
                name: "CK_Fabrics_HexColor", table: "Fabrics",
                sql: "[HexColor] IS NULL OR (DATALENGTH([HexColor]) = 14 AND LEFT([HexColor], 1) = N'#' AND SUBSTRING([HexColor], 2, 6) COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9A-Fa-f]%')");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                EXEC(N'IF EXISTS (SELECT 1 FROM [Fabrics] WHERE [HexColor] IS NOT NULL)
                    THROW 51021, ''Back up and clear fabric tones before rollback.'', 1;');
                """);
            migrationBuilder.DropCheckConstraint(name: "CK_Fabrics_HexColor", table: "Fabrics");
            migrationBuilder.DropColumn(name: "HexColor", table: "Fabrics");
        }
    }
}
