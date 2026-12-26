using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddProformas : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [Invoices] WHERE [InvoiceTypeN] = 5)
                    THROW 51000, 'Review legacy proformas before upgrading.', 1;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "CK_InvoiceItems_Source",
                table: "InvoiceItems");

            migrationBuilder.AddColumn<int>(
                name: "ProformaN",
                table: "InvoiceItems",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Proformas",
                columns: table => new
                {
                    InvoiceN = table.Column<int>(type: "int", nullable: false),
                    RecipientN = table.Column<int>(type: "int", nullable: false),
                    RecipientSnapshot = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    OrderN = table.Column<int>(type: "int", nullable: true),
                    ConvertedOrderN = table.Column<int>(type: "int", nullable: true),
                    OrderTotal = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    PaidAtIssue = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    Remarks = table.Column<string>(type: "nvarchar(250)", maxLength: 250, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Proformas", x => x.InvoiceN);
                    table.CheckConstraint("CK_Proformas_Recipient", "ISJSON([RecipientSnapshot]) = 1");
                    table.CheckConstraint("CK_Proformas_Source", "[PaidAtIssue] >= 0 AND [OrderTotal] > [PaidAtIssue] AND (([OrderN] IS NULL AND [Kind] = N'Full' AND [PaidAtIssue] = 0) OR ([OrderN] IS NOT NULL AND [ConvertedOrderN] IS NULL AND [Kind] IN (N'Full',N'Deposit',N'Balance')))");
                    table.ForeignKey(
                        name: "FK_Proformas_Invoices_InvoiceN",
                        column: x => x.InvoiceN,
                        principalTable: "Invoices",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Proformas_Orders_ConvertedOrderN",
                        column: x => x.ConvertedOrderN,
                        principalTable: "Orders",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Proformas_Orders_OrderN",
                        column: x => x.OrderN,
                        principalTable: "Orders",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Proformas_Partners_RecipientN",
                        column: x => x.RecipientN,
                        principalTable: "Partners",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Invoices_Proforma",
                table: "Invoices",
                sql: "[InvoiceTypeN] <> 5 OR ([Direction] = 2 AND [InvoiceNumberN] = 2 AND [DueOn] IS NOT NULL AND [DueOn] >= [InvoiceDate] AND [Number] COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9]%' AND TRY_CONVERT(bigint,[Number]) IS NOT NULL AND TRY_CONVERT(bigint,[Number]) > 0 AND ([PayType] IS NOT NULL AND NULLIF(LTRIM(RTRIM(REPLACE(REPLACE(REPLACE([PaymentMethod], NCHAR(9), N''), NCHAR(10), N''), NCHAR(13), N''))), N'') IS NOT NULL))");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceItems_ProformaN",
                table: "InvoiceItems",
                column: "ProformaN");

            migrationBuilder.AddCheckConstraint(
                name: "CK_InvoiceItems_Source",
                table: "InvoiceItems",
                sql: "([ProformaN] IS NULL AND [StandaloneInvoiceN] IS NULL AND [GrossUnitPrice] IS NULL AND [DocumentItemN] IS NOT NULL AND [ProductN] IS NOT NULL) OR ((([ProformaN] IS NULL AND [StandaloneInvoiceN] IS NOT NULL AND [StandaloneInvoiceN] = [InvoiceN]) OR ([StandaloneInvoiceN] IS NULL AND [ProformaN] IS NOT NULL AND [ProformaN] = [InvoiceN])) AND [DocumentItemN] IS NULL AND [ReceiptDocumentN] IS NULL AND [GrossUnitPrice] IS NOT NULL AND [GrossUnitPrice] >= 0 AND ([ProductN] IS NOT NULL OR ([IsService] = 1 AND [VariantN] IS NULL)))");

            migrationBuilder.CreateIndex(
                name: "IX_Proformas_ConvertedOrderN",
                table: "Proformas",
                column: "ConvertedOrderN",
                unique: true,
                filter: "[ConvertedOrderN] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Proformas_OrderN",
                table: "Proformas",
                column: "OrderN");

            migrationBuilder.CreateIndex(
                name: "IX_Proformas_RecipientN",
                table: "Proformas",
                column: "RecipientN");

            migrationBuilder.AddForeignKey(
                name: "FK_InvoiceItems_Proformas_ProformaN",
                table: "InvoiceItems",
                column: "ProformaN",
                principalTable: "Proformas",
                principalColumn: "InvoiceN",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [Proformas])
                    THROW 51000, 'Cannot remove proformas with issued documents.', 1;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_InvoiceItems_Proformas_ProformaN",
                table: "InvoiceItems");

            migrationBuilder.DropTable(
                name: "Proformas");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoices_Proforma",
                table: "Invoices");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceItems_ProformaN",
                table: "InvoiceItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_InvoiceItems_Source",
                table: "InvoiceItems");

            migrationBuilder.DropColumn(
                name: "ProformaN",
                table: "InvoiceItems");

            migrationBuilder.AddCheckConstraint(
                name: "CK_InvoiceItems_Source",
                table: "InvoiceItems",
                sql: "([StandaloneInvoiceN] IS NULL AND [GrossUnitPrice] IS NULL AND [DocumentItemN] IS NOT NULL AND [ProductN] IS NOT NULL) OR ([StandaloneInvoiceN] IS NOT NULL AND [StandaloneInvoiceN] = [InvoiceN] AND [DocumentItemN] IS NULL AND [ReceiptDocumentN] IS NULL AND [GrossUnitPrice] IS NOT NULL AND [GrossUnitPrice] >= 0 AND ([ProductN] IS NOT NULL OR ([IsService] = 1 AND [VariantN] IS NULL)))");
        }
    }
}
