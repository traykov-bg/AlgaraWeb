using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddDeliveryTimings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ManufacturingDays",
                table: "Products",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TimingSnapshot",
                table: "Orders",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "DeliveryTimingSettings",
                columns: table => new
                {
                    N = table.Column<int>(type: "int", nullable: false),
                    ManufacturingDays = table.Column<int>(type: "int", nullable: false),
                    TransportDays = table.Column<int>(type: "int", nullable: false),
                    CourierDays = table.Column<int>(type: "int", nullable: false),
                    PickupDays = table.Column<int>(type: "int", nullable: false),
                    Saturday = table.Column<bool>(type: "bit", nullable: false),
                    ClosedDates = table.Column<string>(type: "nvarchar(1320)", maxLength: 1320, nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeliveryTimingSettings", x => x.N);
                    table.CheckConstraint("CK_DeliveryTimingSettings_Limits", "[N] = 1 AND [ManufacturingDays] BETWEEN 1 AND 180 AND [TransportDays] BETWEEN 1 AND 60 AND [CourierDays] BETWEEN 1 AND 60 AND [PickupDays] BETWEEN 0 AND 60");
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Products_ManufacturingDays",
                table: "Products",
                sql: "[ManufacturingDays] IS NULL OR ([IsService] = 0 AND [ManufacturingDays] BETWEEN 1 AND 180)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [Orders] WHERE [TimingSnapshot] IS NOT NULL)
                   OR EXISTS (SELECT 1 FROM [Products] WHERE [ManufacturingDays] IS NOT NULL)
                   OR EXISTS (SELECT 1 FROM [DeliveryTimingSettings])
                    THROW 51088, 'Saved lead times would be lost on downgrade.', 1;
                """);
            migrationBuilder.DropTable(
                name: "DeliveryTimingSettings");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Products_ManufacturingDays",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "ManufacturingDays",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "TimingSnapshot",
                table: "Orders");
        }
    }
}
