using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.Migrations
{
    /// <inheritdoc />
    public partial class AddReturnTransportTariffs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "ReturnInsideFee",
                table: "TransportConfigurations",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ReturnOutsideFee",
                table: "TransportConfigurations",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_TransportConfigurations_ReturnFees",
                table: "TransportConfigurations",
                sql: "([ReturnInsideFee] IS NULL AND [ReturnOutsideFee] IS NULL) OR ([ReturnInsideFee] IS NOT NULL AND [ReturnOutsideFee] IS NOT NULL AND [ReturnInsideFee] BETWEEN 0 AND 9999999999.99 AND [ReturnOutsideFee] BETWEEN 0 AND 9999999999.99 AND LEN([FreeSettlementCodes]) > 0)");

            migrationBuilder.CreateTable(
                name: "ReturnTransportTariffs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    InsideFee = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    OutsideFee = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    FreeSettlementCodes = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ZoneDescription = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReturnTransportTariffs", x => x.Id);
                    table.CheckConstraint("CK_ReturnTransportTariffs_Fees", "([InsideFee] IS NULL AND [OutsideFee] IS NULL AND LEN([FreeSettlementCodes]) = 0 AND LEN([ZoneDescription]) = 0) OR ([InsideFee] IS NOT NULL AND [OutsideFee] IS NOT NULL AND [InsideFee] BETWEEN 0 AND 9999999999.99 AND [OutsideFee] BETWEEN 0 AND 9999999999.99 AND LEN([FreeSettlementCodes]) > 0 AND LEN([ZoneDescription]) > 0)");
                });

            // Existing orders reference published editions. Corrections must publish a new row.
            migrationBuilder.Sql("""
                EXEC(N'CREATE TRIGGER [TR_ReturnTransportTariffs_Immutable]
                    ON [ReturnTransportTariffs] AFTER UPDATE, DELETE
                    AS
                    BEGIN
                        SET NOCOUNT ON;
                        IF EXISTS (SELECT 1 FROM deleted)
                            THROW 51096, ''Published return transport tariffs cannot be changed or deleted.'', 1;
                    END');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [ReturnTransportTariffs] WITH (TABLOCKX, HOLDLOCK))
                    OR EXISTS (SELECT 1 FROM [TransportConfigurations] WITH (TABLOCKX, HOLDLOCK)
                        WHERE [ReturnInsideFee] IS NOT NULL OR [ReturnOutsideFee] IS NOT NULL)
                    THROW 51095, 'Cannot remove published return transport tariffs.', 1;
                """);

            migrationBuilder.DropTable(name: "ReturnTransportTariffs");
            migrationBuilder.DropCheckConstraint(
                name: "CK_TransportConfigurations_ReturnFees",
                table: "TransportConfigurations");
            migrationBuilder.DropColumn(name: "ReturnInsideFee", table: "TransportConfigurations");
            migrationBuilder.DropColumn(name: "ReturnOutsideFee", table: "TransportConfigurations");
        }
    }
}
