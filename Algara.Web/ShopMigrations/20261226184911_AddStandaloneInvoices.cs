using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddStandaloneInvoices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_InvoiceItems_InvoiceN_DocumentItemN",
                table: "InvoiceItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Documents_Sale",
                table: "Documents");

            migrationBuilder.AlterColumn<int>(
                name: "ProductN",
                table: "InvoiceItems",
                type: "int",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "int");

            migrationBuilder.AlterColumn<int>(
                name: "DocumentItemN",
                table: "InvoiceItems",
                type: "int",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "int");

            migrationBuilder.AddColumn<decimal>(
                name: "GrossUnitPrice",
                table: "InvoiceItems",
                type: "decimal(19,2)",
                precision: 19,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StandaloneInvoiceN",
                table: "InvoiceItems",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StandaloneInvoiceN",
                table: "Documents",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SourceInvoiceItemN",
                table: "DocumentItems",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "StandaloneInvoices",
                columns: table => new
                {
                    InvoiceN = table.Column<int>(type: "int", nullable: false),
                    RecipientN = table.Column<int>(type: "int", nullable: false),
                    RecipientSnapshot = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StandaloneInvoices", x => x.InvoiceN);
                    table.CheckConstraint("CK_StandaloneInvoices_Recipient", "ISJSON([RecipientSnapshot]) = 1");
                    table.ForeignKey(
                        name: "FK_StandaloneInvoices_Invoices_InvoiceN",
                        column: x => x.InvoiceN,
                        principalTable: "Invoices",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StandaloneInvoices_Partners_RecipientN",
                        column: x => x.RecipientN,
                        principalTable: "Partners",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "StandalonePayments",
                columns: table => new
                {
                    N = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    InvoiceN = table.Column<int>(type: "int", nullable: false),
                    SubmissionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    MethodN = table.Column<int>(type: "int", nullable: false),
                    MethodName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    PaidOn = table.Column<DateOnly>(type: "date", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ActorId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    ActorName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Location = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Note = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StandalonePayments", x => x.N);
                    table.CheckConstraint("CK_StandalonePayments_Receipt", "[Amount] > 0 AND LEN(LTRIM([MethodName])) > 0");
                    table.ForeignKey(
                        name: "FK_StandalonePayments_PaymentMethods_MethodN",
                        column: x => x.MethodN,
                        principalTable: "PaymentMethods",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StandalonePayments_StandaloneInvoices_InvoiceN",
                        column: x => x.InvoiceN,
                        principalTable: "StandaloneInvoices",
                        principalColumn: "InvoiceN",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceItems_InvoiceN_DocumentItemN",
                table: "InvoiceItems",
                columns: new[] { "InvoiceN", "DocumentItemN" },
                unique: true,
                filter: "[DocumentItemN] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceItems_StandaloneInvoiceN",
                table: "InvoiceItems",
                column: "StandaloneInvoiceN");

            migrationBuilder.AddCheckConstraint(
                name: "CK_InvoiceItems_Source",
                table: "InvoiceItems",
                sql: "([StandaloneInvoiceN] IS NULL AND [GrossUnitPrice] IS NULL AND [DocumentItemN] IS NOT NULL AND [ProductN] IS NOT NULL) OR ([StandaloneInvoiceN] IS NOT NULL AND [StandaloneInvoiceN] = [InvoiceN] AND [DocumentItemN] IS NULL AND [ReceiptDocumentN] IS NULL AND [GrossUnitPrice] IS NOT NULL AND [GrossUnitPrice] >= 0 AND ([ProductN] IS NOT NULL OR ([IsService] = 1 AND [VariantN] IS NULL)))");

            migrationBuilder.CreateIndex(
                name: "IX_Documents_StandaloneInvoiceN",
                table: "Documents",
                column: "StandaloneInvoiceN",
                unique: true,
                filter: "[StandaloneInvoiceN] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Documents_Sale",
                table: "Documents",
                sql: "([StandaloneInvoiceN] IS NULL AND ([DocumentTypeN] NOT IN (1, 2) OR ([Direction] = 2 AND [OrderN] IS NOT NULL AND (([DocumentTypeN] = 1 AND [SourceDocumentN] IS NULL) OR ([DocumentTypeN] = 2 AND [SourceDocumentN] IS NOT NULL))))) OR ([StandaloneInvoiceN] IS NOT NULL AND [DocumentTypeN] = 1 AND [Direction] = 2 AND [OrderN] IS NULL AND [SourceDocumentN] IS NULL AND [PartnerN] IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_DocumentItems_SourceInvoiceItemN",
                table: "DocumentItems",
                column: "SourceInvoiceItemN",
                unique: true,
                filter: "[SourceInvoiceItemN] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DocumentItems_InvoiceSource",
                table: "DocumentItems",
                sql: "[SourceInvoiceItemN] IS NULL OR ([OrderItemN] IS NULL AND [SourceDocumentItemN] IS NULL AND [ValueOnly] = 0 AND [IsService] = 0)");

            migrationBuilder.CreateIndex(
                name: "IX_StandaloneInvoices_RecipientN",
                table: "StandaloneInvoices",
                column: "RecipientN");

            migrationBuilder.CreateIndex(
                name: "IX_StandalonePayments_InvoiceN_N",
                table: "StandalonePayments",
                columns: new[] { "InvoiceN", "N" });

            migrationBuilder.CreateIndex(
                name: "IX_StandalonePayments_MethodN",
                table: "StandalonePayments",
                column: "MethodN");

            migrationBuilder.CreateIndex(
                name: "IX_StandalonePayments_PaidOn_N",
                table: "StandalonePayments",
                columns: new[] { "PaidOn", "N" });

            migrationBuilder.CreateIndex(
                name: "IX_StandalonePayments_SubmissionId",
                table: "StandalonePayments",
                column: "SubmissionId",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_DocumentItems_InvoiceItems_SourceInvoiceItemN",
                table: "DocumentItems",
                column: "SourceInvoiceItemN",
                principalTable: "InvoiceItems",
                principalColumn: "N",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Documents_StandaloneInvoices_StandaloneInvoiceN",
                table: "Documents",
                column: "StandaloneInvoiceN",
                principalTable: "StandaloneInvoices",
                principalColumn: "InvoiceN",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_InvoiceItems_StandaloneInvoices_StandaloneInvoiceN",
                table: "InvoiceItems",
                column: "StandaloneInvoiceN",
                principalTable: "StandaloneInvoices",
                principalColumn: "InvoiceN",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [StandaloneInvoices])
                   OR EXISTS (SELECT 1 FROM [DocumentItems] WHERE [SourceInvoiceItemN] IS NOT NULL)
                    THROW 51000, 'Cannot remove standalone invoices with existing invoices, payments or handovers.', 1;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_DocumentItems_InvoiceItems_SourceInvoiceItemN",
                table: "DocumentItems");

            migrationBuilder.DropForeignKey(
                name: "FK_Documents_StandaloneInvoices_StandaloneInvoiceN",
                table: "Documents");

            migrationBuilder.DropForeignKey(
                name: "FK_InvoiceItems_StandaloneInvoices_StandaloneInvoiceN",
                table: "InvoiceItems");

            migrationBuilder.DropTable(
                name: "StandalonePayments");

            migrationBuilder.DropTable(
                name: "StandaloneInvoices");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceItems_InvoiceN_DocumentItemN",
                table: "InvoiceItems");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceItems_StandaloneInvoiceN",
                table: "InvoiceItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_InvoiceItems_Source",
                table: "InvoiceItems");

            migrationBuilder.DropIndex(
                name: "IX_Documents_StandaloneInvoiceN",
                table: "Documents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Documents_Sale",
                table: "Documents");

            migrationBuilder.DropIndex(
                name: "IX_DocumentItems_SourceInvoiceItemN",
                table: "DocumentItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DocumentItems_InvoiceSource",
                table: "DocumentItems");

            migrationBuilder.DropColumn(
                name: "GrossUnitPrice",
                table: "InvoiceItems");

            migrationBuilder.DropColumn(
                name: "StandaloneInvoiceN",
                table: "InvoiceItems");

            migrationBuilder.DropColumn(
                name: "StandaloneInvoiceN",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "SourceInvoiceItemN",
                table: "DocumentItems");

            migrationBuilder.AlterColumn<int>(
                name: "ProductN",
                table: "InvoiceItems",
                type: "int",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "int",
                oldNullable: true);

            migrationBuilder.AlterColumn<int>(
                name: "DocumentItemN",
                table: "InvoiceItems",
                type: "int",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "int",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceItems_InvoiceN_DocumentItemN",
                table: "InvoiceItems",
                columns: new[] { "InvoiceN", "DocumentItemN" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Documents_Sale",
                table: "Documents",
                sql: "[DocumentTypeN] NOT IN (1, 2) OR ([Direction] = 2 AND [OrderN] IS NOT NULL AND (([DocumentTypeN] = 1 AND [SourceDocumentN] IS NULL) OR ([DocumentTypeN] = 2 AND [SourceDocumentN] IS NOT NULL)))");
        }
    }
}
