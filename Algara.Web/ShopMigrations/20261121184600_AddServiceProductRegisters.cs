using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddServiceProductRegisters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsService",
                table: "Products",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "ServiceProductRegisters",
                columns: table => new
                {
                    Register = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    ProductN = table.Column<int>(type: "int", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServiceProductRegisters", x => x.Register);
                    table.CheckConstraint("CK_ServiceProductRegisters_Role", "[Register] IN ('Stoka.Dostavka', 'Stoka.Montaj', 'Stoka.DrugaUsluga')");
                    table.ForeignKey(
                        name: "FK_ServiceProductRegisters_Products_ProductN",
                        column: x => x.ProductN,
                        principalTable: "Products",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "ServiceProductRegisters",
                columns: new[] { "Register", "ProductN" },
                values: new object[,]
                {
                    { "Stoka.Dostavka", null },
                    { "Stoka.DrugaUsluga", null },
                    { "Stoka.Montaj", null }
                });

            // Generated deployment scripts put the new column and constraint in one batch.
            // Defer binding the constraint until SQL Server has added IsService.
            migrationBuilder.Sql("EXEC(N'ALTER TABLE [Products] ADD CONSTRAINT [CK_Products_Service] CHECK ([IsService] = 0 OR ([StockQuantity] IS NULL AND [OptionKind] = 0 AND [IsUpholstered] = 0 AND [AllowsCourier] = 0 AND [UseCatalogDimensionsForShipping] = 0))');");

            migrationBuilder.CreateIndex(
                name: "IX_ServiceProductRegisters_ProductN",
                table: "ServiceProductRegisters",
                column: "ProductN",
                unique: true,
                filter: "[ProductN] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [Products] WHERE [IsService] = 1)
                    OR EXISTS (SELECT 1 FROM [ServiceProductRegisters] WHERE [ProductN] IS NOT NULL)
                    THROW 51010, 'Service products or register assignments exist. Reverting would discard their meaning.', 1;
                """);
            migrationBuilder.DropTable(
                name: "ServiceProductRegisters");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Products_Service",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "IsService",
                table: "Products");
        }
    }
}
