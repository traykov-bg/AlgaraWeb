using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddCombinedInvoices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "AllocatedFromN",
                table: "OrderPayments",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CombinedInvoiceN",
                table: "OrderPayments",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "DocumentDate",
                table: "InvoiceReceipts",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReceiptDocumentN",
                table: "InvoiceItems",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReceiptDocumentN",
                table: "InvoiceAdvanceDeductions",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_OrderPayments_AllocatedFromN_OrderN_RelatedOrderN",
                table: "OrderPayments",
                columns: new[] { "AllocatedFromN", "OrderN", "RelatedOrderN" },
                unique: true,
                filter: "[AllocatedFromN] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_OrderPayments_CombinedInvoiceN",
                table: "OrderPayments",
                column: "CombinedInvoiceN");

            migrationBuilder.AddCheckConstraint(
                name: "CK_OrderPayments_CombinedInvoice",
                table: "OrderPayments",
                sql: "([CombinedInvoiceN] IS NULL AND [AllocatedFromN] IS NULL) OR ([CombinedInvoiceN] IS NOT NULL AND [ReversesN] IS NULL AND [MethodN] IS NOT NULL AND (([Kind] = 0 AND [AllocatedFromN] IS NULL AND [RelatedOrderN] IS NULL) OR ([Kind] = 3 AND [AllocatedFromN] IS NOT NULL AND [AllocatedFromN] <> [N] AND [RelatedOrderN] <> [OrderN])))");

            migrationBuilder.AddForeignKey(
                name: "FK_OrderPayments_Invoices_CombinedInvoiceN",
                table: "OrderPayments",
                column: "CombinedInvoiceN",
                principalTable: "Invoices",
                principalColumn: "N",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_OrderPayments_OrderPayments_AllocatedFromN",
                table: "OrderPayments",
                column: "AllocatedFromN",
                principalTable: "OrderPayments",
                principalColumn: "N",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.DropIndex(
                name: "IX_InvoiceAdvanceDeductions_InvoiceN",
                table: "InvoiceAdvanceDeductions");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceItems_InvoiceN_ReceiptDocumentN",
                table: "InvoiceItems",
                columns: new[] { "InvoiceN", "ReceiptDocumentN" });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceAdvanceDeductions_InvoiceN_ReceiptDocumentN",
                table: "InvoiceAdvanceDeductions",
                columns: new[] { "InvoiceN", "ReceiptDocumentN" });

            migrationBuilder.AddForeignKey(
                name: "FK_InvoiceAdvanceDeductions_InvoiceReceipts_InvoiceN_ReceiptDocumentN",
                table: "InvoiceAdvanceDeductions",
                columns: new[] { "InvoiceN", "ReceiptDocumentN" },
                principalTable: "InvoiceReceipts",
                principalColumns: new[] { "InvoiceN", "DocumentN" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_InvoiceItems_InvoiceReceipts_InvoiceN_ReceiptDocumentN",
                table: "InvoiceItems",
                columns: new[] { "InvoiceN", "ReceiptDocumentN" },
                principalTable: "InvoiceReceipts",
                principalColumns: new[] { "InvoiceN", "DocumentN" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM InvoiceReceipts WHERE DocumentDate IS NOT NULL)
                   OR EXISTS (SELECT 1 FROM OrderPayments WHERE CombinedInvoiceN IS NOT NULL)
                    THROW 51000, 'Cannot remove combined invoices with existing receipts or payments.', 1;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_InvoiceAdvanceDeductions_InvoiceReceipts_InvoiceN_ReceiptDocumentN",
                table: "InvoiceAdvanceDeductions");

            migrationBuilder.DropForeignKey(
                name: "FK_InvoiceItems_InvoiceReceipts_InvoiceN_ReceiptDocumentN",
                table: "InvoiceItems");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceItems_InvoiceN_ReceiptDocumentN",
                table: "InvoiceItems");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceAdvanceDeductions_InvoiceN_ReceiptDocumentN",
                table: "InvoiceAdvanceDeductions");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceAdvanceDeductions_InvoiceN",
                table: "InvoiceAdvanceDeductions",
                column: "InvoiceN");

            migrationBuilder.DropForeignKey(
                name: "FK_OrderPayments_Invoices_CombinedInvoiceN",
                table: "OrderPayments");

            migrationBuilder.DropForeignKey(
                name: "FK_OrderPayments_OrderPayments_AllocatedFromN",
                table: "OrderPayments");

            migrationBuilder.DropIndex(
                name: "IX_OrderPayments_AllocatedFromN_OrderN_RelatedOrderN",
                table: "OrderPayments");

            migrationBuilder.DropIndex(
                name: "IX_OrderPayments_CombinedInvoiceN",
                table: "OrderPayments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_OrderPayments_CombinedInvoice",
                table: "OrderPayments");

            migrationBuilder.DropColumn(
                name: "AllocatedFromN",
                table: "OrderPayments");

            migrationBuilder.DropColumn(
                name: "CombinedInvoiceN",
                table: "OrderPayments");

            migrationBuilder.DropColumn(
                name: "DocumentDate",
                table: "InvoiceReceipts");

            migrationBuilder.DropColumn(
                name: "ReceiptDocumentN",
                table: "InvoiceItems");

            migrationBuilder.DropColumn(
                name: "ReceiptDocumentN",
                table: "InvoiceAdvanceDeductions");
        }
    }
}
