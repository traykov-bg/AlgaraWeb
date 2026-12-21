using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddSalesReceipts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            ConfigureTotals(migrationBuilder, true);
            migrationBuilder.DropIndex(
                name: "IX_Documents_OrderN",
                table: "Documents");

            migrationBuilder.AddColumn<decimal>(
                name: "CreditedAmount",
                table: "Orders",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "DepositAtIssue",
                table: "Documents",
                type: "decimal(19,2)",
                precision: 19,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "DueAtIssue",
                table: "Documents",
                type: "decimal(19,2)",
                precision: 19,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "PaidAtIssue",
                table: "Documents",
                type: "decimal(19,2)",
                precision: 19,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<bool>(
                name: "IsService",
                table: "DocumentItems",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Sku",
                table: "DocumentItems",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Specification",
                table: "DocumentItems",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ValueOnly",
                table: "DocumentItems",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "WarehouseActivations",
                columns: table => new
                {
                    CompanyN = table.Column<int>(type: "int", nullable: false),
                    ActivatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ActorId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    ReconciliationJson = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WarehouseActivations", x => x.CompanyN);
                    table.ForeignKey(
                        name: "FK_WarehouseActivations_Partners_CompanyN",
                        column: x => x.CompanyN,
                        principalTable: "Partners",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Orders_Credits",
                table: "Orders",
                sql: "[CreditedAmount] >= 0 AND ([CreditedAmount] = 0 OR [CreditedAmount] <= [TotalAmount])");

            migrationBuilder.CreateIndex(
                name: "IX_Documents_OrderN_DocumentTypeN",
                table: "Documents",
                columns: new[] { "OrderN", "DocumentTypeN" });

            migrationBuilder.CreateIndex(
                name: "UX_Sale_Order",
                table: "Documents",
                column: "OrderN",
                unique: true,
                filter: "[DocumentTypeN] = 1 AND [OrderN] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Documents_Sale",
                table: "Documents",
                sql: "[DocumentTypeN] NOT IN (1, 2) OR ([Direction] = 2 AND [OrderN] IS NOT NULL AND (([DocumentTypeN] = 1 AND [SourceDocumentN] IS NULL) OR ([DocumentTypeN] = 2 AND [SourceDocumentN] IS NOT NULL)))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [WarehouseActivations]) OR EXISTS (SELECT 1 FROM [Documents] WHERE [DocumentTypeN] IN (1, 2))
                    THROW 51043, N'Има включени складове или издадени разписки. Връщането ще загуби данни.', 1;
                """);
            ConfigureTotals(migrationBuilder, false);
            migrationBuilder.DropTable(
                name: "WarehouseActivations");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Orders_Credits",
                table: "Orders");

            migrationBuilder.DropIndex(
                name: "IX_Documents_OrderN_DocumentTypeN",
                table: "Documents");

            migrationBuilder.DropIndex(
                name: "UX_Sale_Order",
                table: "Documents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Documents_Sale",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "CreditedAmount",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "DepositAtIssue",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "DueAtIssue",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "PaidAtIssue",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "IsService",
                table: "DocumentItems");

            migrationBuilder.DropColumn(
                name: "Sku",
                table: "DocumentItems");

            migrationBuilder.DropColumn(
                name: "Specification",
                table: "DocumentItems");

            migrationBuilder.DropColumn(
                name: "ValueOnly",
                table: "DocumentItems");

            migrationBuilder.CreateIndex(
                name: "IX_Documents_OrderN",
                table: "Documents",
                column: "OrderN");
        }

        // Sale prices are agreed per piece, to cents, like OrderItems.UnitPrice.
        // Supplier documents retain the original document-wide discount rounding.
        private static void ConfigureTotals(MigrationBuilder migrationBuilder, bool sales)
        {
            const string original = "i.[UnitPrice] * i.[Quantity] * (100.00 - i.[Discount])";
            var price = sales
                ? "CASE WHEN h.[DocumentTypeN] = 1 THEN ROUND(i.[UnitPrice] * (100.00 - i.[Discount]), 0) * i.[Quantity] " +
                  "WHEN h.[DocumentTypeN] = 2 THEN ROUND(" + original + ", 0) ELSE " + original + " END"
                : original;
            migrationBuilder.Sql($$"""
                EXEC(N'
                CREATE OR ALTER TRIGGER [TR_DocumentItems_Totals] ON [DocumentItems]
                AFTER INSERT, UPDATE, DELETE AS
                BEGIN
                    SET NOCOUNT ON;
                    WITH affected AS (
                        SELECT [DocumentN] FROM inserted UNION SELECT [DocumentN] FROM deleted
                    ), amounts AS (
                        SELECT a.[DocumentN],
                            CONVERT(decimal(30,8), COALESCE(SUM(l.cents *
                                CASE WHEN i.[VatRate] = 20 AND i.[UnitPriceIncludesVat] = 1 THEN 5 ELSE 6 END), 0)) AS net6,
                            CONVERT(decimal(30,8), COALESCE(SUM(l.cents *
                                CASE WHEN i.[VatRate] = 20 AND i.[UnitPriceIncludesVat] = 0 THEN 6 ELSE 5 END), 0)) AS gross5
                        FROM affected a
                        JOIN [Documents] h ON h.[N] = a.[DocumentN]
                        LEFT JOIN [DocumentItems] i ON i.[DocumentN] = a.[DocumentN]
                        CROSS APPLY (VALUES (CONVERT(decimal(26,8), {{price}}))) l(cents)
                        GROUP BY a.[DocumentN]
                    ), totals AS (
                        SELECT [DocumentN],
                            CONVERT(decimal(19,2), (net6 + 3 - (net6 + 3) % 6) / 600) AS net,
                            CONVERT(decimal(19,2), (gross5 + 2.5 - (gross5 + 2.5) % 5) / 500) AS gross
                        FROM amounts
                    )
                    UPDATE d SET [NetAmount] = t.net, [VatAmount] = t.gross - t.net, [TotalAmount] = t.gross
                    FROM [Documents] d JOIN totals t ON d.[N] = t.[DocumentN];
                END;');
                """);
        }
    }
}
