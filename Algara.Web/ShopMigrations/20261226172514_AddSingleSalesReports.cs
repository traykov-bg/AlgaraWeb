using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddSingleSalesReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SalesReports_CompanyN_Period",
                table: "SalesReports");

            migrationBuilder.AddColumn<bool>(
                name: "IsSingle",
                table: "SalesReports",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_SalesReports_CompanyN_Period",
                table: "SalesReports",
                columns: new[] { "CompanyN", "Period" },
                unique: true,
                filter: "[IsSingle] = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM SalesReports WHERE IsSingle = 1)
                    THROW 51000, 'Cannot remove single sales reports with existing single reports.', 1;
                """);

            migrationBuilder.DropIndex(
                name: "IX_SalesReports_CompanyN_Period",
                table: "SalesReports");

            migrationBuilder.DropColumn(
                name: "IsSingle",
                table: "SalesReports");

            migrationBuilder.CreateIndex(
                name: "IX_SalesReports_CompanyN_Period",
                table: "SalesReports",
                columns: new[] { "CompanyN", "Period" },
                unique: true);
        }
    }
}
