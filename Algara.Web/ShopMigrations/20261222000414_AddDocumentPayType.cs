using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddDocumentPayType : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PayType",
                table: "Invoices",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PayType",
                table: "Documents",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PaymentMethod",
                table: "Documents",
                type: "nvarchar(256)",
                maxLength: 256,
                nullable: true);

            // Compile references to the new columns only after ALTER TABLE in idempotent scripts.
            const string backfill = """
                DECLARE @cash int;
                SELECT TOP (1) @cash = [N]
                FROM [PaymentMethods]
                WHERE LTRIM(RTRIM([Name])) = N'В брой'
                ORDER BY CASE WHEN [Name] = N'В брой' THEN 0 ELSE 1 END, [N];

                IF @cash IS NULL AND (
                    EXISTS (SELECT 1 FROM [Documents]) OR
                    EXISTS (SELECT 1 FROM [Invoices] i WHERE NOT EXISTS (
                        SELECT 1 FROM [PaymentMethods] m
                        WHERE m.[Name] = LTRIM(RTRIM(i.[PaymentMethod])))))
                    THROW 51046, N'За старите документи е необходим начин на плащане „В брой“ в регистъра.', 1;

                UPDATE [Documents] SET [PayType] = @cash, [PaymentMethod] = N'В брой';

                UPDATE i
                SET [PayType] = COALESCE(m.[N], @cash),
                    [PaymentMethod] = CASE WHEN NULLIF(LTRIM(RTRIM(REPLACE(REPLACE(REPLACE(
                        i.[PaymentMethod], NCHAR(9), N''), NCHAR(10), N''), NCHAR(13), N''))), N'') IS NULL
                        THEN N'В брой' ELSE i.[PaymentMethod] END
                FROM [Invoices] i
                LEFT JOIN [PaymentMethods] m ON m.[Name] = LTRIM(RTRIM(i.[PaymentMethod]));
                """;
            migrationBuilder.Sql("EXEC(N'" + backfill.Replace("'", "''") + "');");

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_PayType",
                table: "Invoices",
                column: "PayType");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Invoices_SalePayment",
                table: "Invoices",
                sql: "[InvoiceTypeN] <> 1 OR ([PayType] IS NOT NULL AND NULLIF(LTRIM(RTRIM(REPLACE(REPLACE(REPLACE([PaymentMethod], NCHAR(9), N''), NCHAR(10), N''), NCHAR(13), N''))), N'') IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_Documents_PayType",
                table: "Documents",
                column: "PayType");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Documents_SalePayment",
                table: "Documents",
                sql: "[DocumentTypeN] <> 1 OR ([PayType] IS NOT NULL AND NULLIF(LTRIM(RTRIM(REPLACE(REPLACE(REPLACE([PaymentMethod], NCHAR(9), N''), NCHAR(10), N''), NCHAR(13), N''))), N'') IS NOT NULL)");

            migrationBuilder.AddForeignKey(
                name: "FK_Documents_PaymentMethods_PayType",
                table: "Documents",
                column: "PayType",
                principalTable: "PaymentMethods",
                principalColumn: "N",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Invoices_PaymentMethods_PayType",
                table: "Invoices",
                column: "PayType",
                principalTable: "PaymentMethods",
                principalColumn: "N",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                EXEC(N'IF EXISTS (SELECT 1 FROM [Invoices] WHERE [PayType] IS NOT NULL)
                       OR EXISTS (SELECT 1 FROM [Documents] WHERE [PayType] IS NOT NULL OR [PaymentMethod] IS NOT NULL)
                       THROW 51045, N''Връщането ще загуби запазени начини на плащане по документи.'', 1;');
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_Documents_PaymentMethods_PayType",
                table: "Documents");

            migrationBuilder.DropForeignKey(
                name: "FK_Invoices_PaymentMethods_PayType",
                table: "Invoices");

            migrationBuilder.DropIndex(
                name: "IX_Invoices_PayType",
                table: "Invoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoices_SalePayment",
                table: "Invoices");

            migrationBuilder.DropIndex(
                name: "IX_Documents_PayType",
                table: "Documents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Documents_SalePayment",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "PayType",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "PayType",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "PaymentMethod",
                table: "Documents");
        }
    }
}
