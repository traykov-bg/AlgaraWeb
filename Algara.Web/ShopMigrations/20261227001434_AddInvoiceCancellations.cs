using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddInvoiceCancellations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_InvoiceReceipts_DocumentN",
                table: "InvoiceReceipts");

            migrationBuilder.DropIndex(
                name: "UX_InvoiceItems_DeductedAdvance",
                table: "InvoiceItems");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceDetails_DocumentN",
                table: "InvoiceDetails");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceDetails_PaymentN",
                table: "InvoiceDetails");

            migrationBuilder.DropIndex(
                name: "UX_Sale_Order",
                table: "Documents");

            migrationBuilder.AddColumn<int>(
                name: "LedgerN",
                table: "StandaloneInvoices",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsCancelled",
                table: "InvoiceReceipts",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsCancelled",
                table: "InvoiceItems",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsCancelled",
                table: "InvoiceDetails",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsCancelled",
                table: "Documents",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "OriginalCreatedAtUtc",
                table: "Documents",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OriginalSubmissionId",
                table: "Documents",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "OriginalItemN",
                table: "DocumentItems",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "InvoiceCancellations",
                columns: table => new
                {
                    InvoiceN = table.Column<int>(type: "int", nullable: false),
                    ReplacementN = table.Column<int>(type: "int", nullable: true),
                    RetainedN = table.Column<int>(type: "int", nullable: true),
                    SubmissionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Fingerprint = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(350)", maxLength: 350, nullable: false),
                    InJournal = table.Column<bool>(type: "bit", nullable: false),
                    ActedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false, computedColumnSql: "CONVERT(datetime2(7), SWITCHOFFSET([CreatedAt], '+00:00'))"),
                    CreateById = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    ActorName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false, defaultValueSql: "SYSDATETIMEOFFSET()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceCancellations", x => x.InvoiceN);
                    table.CheckConstraint("CK_InvoiceCancellations_Target", "LEN(LTRIM([Reason])) > 0 AND LEN(LTRIM([CreateById])) > 0 AND (([Kind] IN ('client','data','text') AND [ReplacementN] IS NOT NULL AND [ReplacementN] <> [InvoiceN] AND [RetainedN] IS NULL) OR ([Kind] = 'duplicate' AND [RetainedN] IS NOT NULL AND [RetainedN] <> [InvoiceN] AND [ReplacementN] IS NULL AND [InJournal] = 0))");
                    table.ForeignKey(
                        name: "FK_InvoiceCancellations_Invoices_InvoiceN",
                        column: x => x.InvoiceN,
                        principalTable: "Invoices",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceCancellations_Invoices_ReplacementN",
                        column: x => x.ReplacementN,
                        principalTable: "Invoices",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceCancellations_Invoices_RetainedN",
                        column: x => x.RetainedN,
                        principalTable: "Invoices",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReceiptReplacements",
                columns: table => new
                {
                    DocumentN = table.Column<int>(type: "int", nullable: false),
                    ReplacementN = table.Column<int>(type: "int", nullable: false),
                    InvoiceN = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReceiptReplacements", x => x.DocumentN);
                    table.CheckConstraint("CK_ReceiptReplacements_Target", "[DocumentN] <> [ReplacementN]");
                    table.ForeignKey(
                        name: "FK_ReceiptReplacements_Documents_DocumentN",
                        column: x => x.DocumentN,
                        principalTable: "Documents",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReceiptReplacements_Documents_ReplacementN",
                        column: x => x.ReplacementN,
                        principalTable: "Documents",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReceiptReplacements_InvoiceCancellations_InvoiceN",
                        column: x => x.InvoiceN,
                        principalTable: "InvoiceCancellations",
                        principalColumn: "InvoiceN",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_StandaloneInvoices_LedgerN",
                table: "StandaloneInvoices",
                column: "LedgerN");

            // Bind the new filtered columns at execution time in standalone EF SQL batches.
            migrationBuilder.Sql("EXEC(N'CREATE UNIQUE INDEX [IX_InvoiceReceipts_DocumentN] ON [InvoiceReceipts] ([DocumentN]) WHERE [IsCancelled] = 0;');");

            migrationBuilder.Sql("EXEC(N'CREATE UNIQUE INDEX [UX_InvoiceItems_DeductedAdvance] ON [InvoiceItems] ([SourceInvoiceItemN]) WHERE [LineType] = 3 AND [IsCancelled] = 0;');");

            migrationBuilder.Sql("EXEC(N'CREATE UNIQUE INDEX [IX_InvoiceDetails_DocumentN] ON [InvoiceDetails] ([DocumentN]) WHERE [InvoiceTypeN] = 2 AND [DocumentN] IS NOT NULL AND [IsCancelled] = 0;');");

            migrationBuilder.Sql("EXEC(N'CREATE UNIQUE INDEX [IX_InvoiceDetails_PaymentN] ON [InvoiceDetails] ([PaymentN]) WHERE [PaymentN] IS NOT NULL AND [IsCancelled] = 0;');");

            migrationBuilder.Sql("EXEC(N'CREATE UNIQUE INDEX [UX_Sale_Order] ON [Documents] ([OrderN]) WHERE [DocumentTypeN] = 1 AND [OrderN] IS NOT NULL AND [IsCancelled] = 0;');");

            migrationBuilder.CreateIndex(
                name: "IX_DocumentItems_OriginalItemN",
                table: "DocumentItems",
                column: "OriginalItemN");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceCancellations_ReplacementN",
                table: "InvoiceCancellations",
                column: "ReplacementN",
                unique: true,
                filter: "[ReplacementN] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceCancellations_RetainedN",
                table: "InvoiceCancellations",
                column: "RetainedN");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceCancellations_SubmissionId",
                table: "InvoiceCancellations",
                column: "SubmissionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReceiptReplacements_InvoiceN",
                table: "ReceiptReplacements",
                column: "InvoiceN");

            migrationBuilder.CreateIndex(
                name: "IX_ReceiptReplacements_ReplacementN",
                table: "ReceiptReplacements",
                column: "ReplacementN",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_DocumentItems_DocumentItems_OriginalItemN",
                table: "DocumentItems",
                column: "OriginalItemN",
                principalTable: "DocumentItems",
                principalColumn: "N",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_StandaloneInvoices_StandaloneInvoices_LedgerN",
                table: "StandaloneInvoices",
                column: "LedgerN",
                principalTable: "StandaloneInvoices",
                principalColumn: "InvoiceN",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM InvoiceCancellations) OR EXISTS (SELECT 1 FROM ReceiptReplacements)
                    THROW 51070, 'Downgrade would lose document cancellation history.', 1;
                """);
            migrationBuilder.DropForeignKey(
                name: "FK_DocumentItems_DocumentItems_OriginalItemN",
                table: "DocumentItems");

            migrationBuilder.DropForeignKey(
                name: "FK_StandaloneInvoices_StandaloneInvoices_LedgerN",
                table: "StandaloneInvoices");

            migrationBuilder.DropTable(
                name: "ReceiptReplacements");

            migrationBuilder.DropTable(
                name: "InvoiceCancellations");

            migrationBuilder.DropIndex(
                name: "IX_StandaloneInvoices_LedgerN",
                table: "StandaloneInvoices");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceReceipts_DocumentN",
                table: "InvoiceReceipts");

            migrationBuilder.DropIndex(
                name: "UX_InvoiceItems_DeductedAdvance",
                table: "InvoiceItems");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceDetails_DocumentN",
                table: "InvoiceDetails");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceDetails_PaymentN",
                table: "InvoiceDetails");

            migrationBuilder.DropIndex(
                name: "UX_Sale_Order",
                table: "Documents");

            migrationBuilder.DropIndex(
                name: "IX_DocumentItems_OriginalItemN",
                table: "DocumentItems");

            migrationBuilder.DropColumn(
                name: "LedgerN",
                table: "StandaloneInvoices");

            migrationBuilder.DropColumn(
                name: "IsCancelled",
                table: "InvoiceReceipts");

            migrationBuilder.DropColumn(
                name: "IsCancelled",
                table: "InvoiceItems");

            migrationBuilder.DropColumn(
                name: "IsCancelled",
                table: "InvoiceDetails");

            migrationBuilder.DropColumn(
                name: "IsCancelled",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "OriginalCreatedAtUtc",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "OriginalSubmissionId",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "OriginalItemN",
                table: "DocumentItems");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceReceipts_DocumentN",
                table: "InvoiceReceipts",
                column: "DocumentN",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_InvoiceItems_DeductedAdvance",
                table: "InvoiceItems",
                column: "SourceInvoiceItemN",
                unique: true,
                filter: "[LineType] = 3");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDetails_DocumentN",
                table: "InvoiceDetails",
                column: "DocumentN",
                unique: true,
                filter: "[InvoiceTypeN] = 2 AND [DocumentN] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDetails_PaymentN",
                table: "InvoiceDetails",
                column: "PaymentN",
                unique: true,
                filter: "[PaymentN] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_Sale_Order",
                table: "Documents",
                column: "OrderN",
                unique: true,
                filter: "[DocumentTypeN] = 1 AND [OrderN] IS NOT NULL");
        }
    }
}
