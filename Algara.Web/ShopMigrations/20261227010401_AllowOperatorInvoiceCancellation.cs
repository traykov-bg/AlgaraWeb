using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AllowOperatorInvoiceCancellation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_InvoiceCancellations_Target",
                table: "InvoiceCancellations");

            migrationBuilder.AddCheckConstraint(
                name: "CK_InvoiceCancellations_Target",
                table: "InvoiceCancellations",
                sql: "LEN(LTRIM([Reason])) > 0 AND LEN(LTRIM([CreateById])) > 0 AND (([Kind] IN ('client','data','text') AND [ReplacementN] IS NOT NULL AND [ReplacementN] <> [InvoiceN] AND [RetainedN] IS NULL) OR ([Kind] = 'duplicate' AND [RetainedN] IS NOT NULL AND [RetainedN] <> [InvoiceN] AND [ReplacementN] IS NULL AND [InJournal] = 0) OR ([Kind] = 'operator' AND [ReplacementN] IS NULL AND [RetainedN] IS NULL AND [InJournal] = 0))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [InvoiceCancellations] WHERE [Kind] = N'operator')
                    THROW 51071, 'Cannot downgrade after an invoice was cancelled without a replacement.', 1;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "CK_InvoiceCancellations_Target",
                table: "InvoiceCancellations");

            migrationBuilder.AddCheckConstraint(
                name: "CK_InvoiceCancellations_Target",
                table: "InvoiceCancellations",
                sql: "LEN(LTRIM([Reason])) > 0 AND LEN(LTRIM([CreateById])) > 0 AND (([Kind] IN ('client','data','text') AND [ReplacementN] IS NOT NULL AND [ReplacementN] <> [InvoiceN] AND [RetainedN] IS NULL) OR ([Kind] = 'duplicate' AND [RetainedN] IS NOT NULL AND [RetainedN] <> [InvoiceN] AND [ReplacementN] IS NULL AND [InJournal] = 0))");
        }
    }
}
