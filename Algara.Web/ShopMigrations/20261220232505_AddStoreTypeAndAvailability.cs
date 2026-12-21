using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddStoreTypeAndAvailability : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IncludeInAvailability",
                table: "Stores",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<int>(
                name: "StoreType",
                table: "Stores",
                type: "int",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Stores_StoreType",
                table: "Stores",
                sql: "[StoreType] IN (1, 2, 3)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [Stores] WHERE [StoreType] <> 1 OR [IncludeInAvailability] = 0)
                    THROW 51043, N'Връщането ще изтрие настроени видове складове или изключения от наличността за сайта.', 1;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "CK_Stores_StoreType",
                table: "Stores");

            migrationBuilder.DropColumn(
                name: "IncludeInAvailability",
                table: "Stores");

            migrationBuilder.DropColumn(
                name: "StoreType",
                table: "Stores");
        }
    }
}
