using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    public partial class AddCategoryImageAndFabricTexture : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ImageUrl", table: "Categories", type: "nvarchar(2048)", maxLength: 2048, nullable: true);
            migrationBuilder.AddColumn<string>(
                name: "Texture", table: "Fabrics", type: "nvarchar(200)", maxLength: 200, nullable: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                EXEC(N'IF EXISTS (SELECT 1 FROM [Categories] WHERE [ImageUrl] IS NOT NULL)
                    OR EXISTS (SELECT 1 FROM [Fabrics] WHERE [Texture] IS NOT NULL)
                    THROW 51020, ''Back up and clear category images and fabric textures before rollback.'', 1;');
                """);
            migrationBuilder.DropColumn(name: "Texture", table: "Fabrics");
            migrationBuilder.DropColumn(name: "ImageUrl", table: "Categories");
        }
    }
}
