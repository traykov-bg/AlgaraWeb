using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    public partial class AddRetailPartnerRegister : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RetailPartnerRegisters",
                columns: table => new
                {
                    N = table.Column<int>(type: "int", nullable: false),
                    PartnerN = table.Column<int>(type: "int", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RetailPartnerRegisters", x => x.N);
                    table.CheckConstraint("CK_RetailPartnerRegisters_Singleton", "[N] = 1");
                    table.ForeignKey(
                        name: "FK_RetailPartnerRegisters_Partners_PartnerN",
                        column: x => x.PartnerN,
                        principalTable: "Partners",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RetailPartnerRegisters_PartnerN",
                table: "RetailPartnerRegisters",
                column: "PartnerN");

            migrationBuilder.InsertData(
                table: "RetailPartnerRegisters",
                column: "N",
                value: 1);

            // Pin the existing retail customer by ID so a later rename keeps the same partner.
            migrationBuilder.Sql("""
                EXEC(N'UPDATE [RetailPartnerRegisters]
                    SET [PartnerN] = p.[N]
                    FROM [Partners] AS p
                    WHERE p.[NormalizedSiteName] = N''КЛИЕНТ НА ДРЕБНО''
                        AND p.[IsActive] = 1 AND p.[Kind] = 0 AND p.[CompanyN] IS NULL
                        AND NOT EXISTS (SELECT 1 FROM [PartnerAccountLinks] AS l
                            WHERE l.[PartnerN] = p.[N] AND l.[IsActive] = 1);');
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                EXEC(N'IF EXISTS (SELECT 1 FROM [RetailPartnerRegisters] AS r
                    JOIN [Partners] AS p ON p.[N] = r.[PartnerN]
                    WHERE p.[NormalizedSiteName] <> N''КЛИЕНТ НА ДРЕБНО'')
                    THROW 51036, ''Back up and clear the configured retail partner before rollback.'', 1;');
                """);
            migrationBuilder.DropTable(name: "RetailPartnerRegisters");
        }
    }
}
