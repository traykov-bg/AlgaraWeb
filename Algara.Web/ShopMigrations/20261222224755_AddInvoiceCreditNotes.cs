using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddInvoiceCreditNotes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [Invoices] WHERE [InvoiceTypeN] = 2)
                    THROW 51048, N'Има кредитни известия по старата схема. Проверете сумите и връзките им преди миграцията.', 1;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoices_Amounts",
                table: "Invoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoices_Number",
                table: "Invoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoices_SalePayment",
                table: "Invoices");

            migrationBuilder.AddColumn<string>(
                name: "CreditNotes",
                table: "InvoiceAdvanceDeductions",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "InvoiceCreditNotes",
                columns: table => new
                {
                    InvoiceN = table.Column<int>(type: "int", nullable: false),
                    SourceInvoiceN = table.Column<int>(type: "int", nullable: false),
                    SourceNumber = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    SourceDate = table.Column<DateOnly>(type: "date", nullable: false),
                    OrderN = table.Column<int>(type: "int", nullable: false),
                    DocumentN = table.Column<int>(type: "int", nullable: true),
                    DocumentNumber = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    SourceInvoiceItemN = table.Column<int>(type: "int", nullable: true),
                    RefundN = table.Column<long>(type: "bigint", nullable: true),
                    Reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(800)", maxLength: 800, nullable: false),
                    Specification = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Unit = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    VatRate = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceCreditNotes", x => x.InvoiceN);
                    table.CheckConstraint("CK_InvoiceCreditNotes_Line", "LEN(LTRIM([Reason])) > 0 AND LEN(LTRIM([Name])) > 0 AND [Quantity] >= 0 AND [VatRate] = 20");
                    table.CheckConstraint("CK_InvoiceCreditNotes_Source", "[InvoiceN] <> [SourceInvoiceN] AND LEN(LTRIM([SourceNumber])) > 0 AND (([DocumentN] IS NOT NULL AND [DocumentNumber] IS NOT NULL AND LEN(LTRIM([DocumentNumber])) > 0 AND [SourceInvoiceItemN] IS NOT NULL AND [RefundN] IS NULL) OR ([DocumentN] IS NULL AND [DocumentNumber] IS NULL AND [SourceInvoiceItemN] IS NULL AND [RefundN] IS NOT NULL AND [Quantity] = 0))");
                    table.ForeignKey(
                        name: "FK_InvoiceCreditNotes_Documents_DocumentN",
                        column: x => x.DocumentN,
                        principalTable: "Documents",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceCreditNotes_InvoiceItems_SourceInvoiceItemN",
                        column: x => x.SourceInvoiceItemN,
                        principalTable: "InvoiceItems",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceCreditNotes_Invoices_InvoiceN",
                        column: x => x.InvoiceN,
                        principalTable: "Invoices",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceCreditNotes_Invoices_SourceInvoiceN",
                        column: x => x.SourceInvoiceN,
                        principalTable: "Invoices",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceCreditNotes_OrderPayments_RefundN_OrderN",
                        columns: x => new { x.RefundN, x.OrderN },
                        principalTable: "OrderPayments",
                        principalColumns: new[] { "N", "OrderN" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceCreditNotes_Orders_OrderN",
                        column: x => x.OrderN,
                        principalTable: "Orders",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Invoices_Amounts",
                table: "Invoices",
                sql: "[NetAmount] + [VatAmount] = [TotalAmount] AND (([InvoiceTypeN] = 2 AND [NetAmount] <= 0 AND [VatAmount] <= 0 AND [TotalAmount] < 0) OR ([InvoiceTypeN] <> 2 AND [NetAmount] >= 0 AND [VatAmount] >= 0 AND ([TotalAmount] > 0 OR [InvoiceTypeN] = 1)))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Invoices_Number",
                table: "Invoices",
                sql: "LEN(LTRIM([Number])) > 0 AND [Direction] IN (1, 2) AND ([InvoiceTypeN] NOT IN (1, 2, 4) OR ([Direction] = 2 AND [InvoiceNumberN] = 1 AND DATALENGTH([Number]) = 20 AND [Number] COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9]%' AND [Number] <> N'0000000000'))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Invoices_SalePayment",
                table: "Invoices",
                sql: "[InvoiceTypeN] NOT IN (1, 2, 4) OR ([PayType] IS NOT NULL AND NULLIF(LTRIM(RTRIM(REPLACE(REPLACE(REPLACE([PaymentMethod], NCHAR(9), N''), NCHAR(10), N''), NCHAR(13), N''))), N'') IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_InvoiceAdvanceDeductions_CreditNotes",
                table: "InvoiceAdvanceDeductions",
                sql: "[CreditNotes] IS NULL OR (ISJSON([CreditNotes]) = 1 AND LEFT(LTRIM([CreditNotes]), 1) = N'[')");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceCreditNotes_DocumentN",
                table: "InvoiceCreditNotes",
                column: "DocumentN",
                unique: true,
                filter: "[DocumentN] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceCreditNotes_OrderN",
                table: "InvoiceCreditNotes",
                column: "OrderN");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceCreditNotes_RefundN",
                table: "InvoiceCreditNotes",
                column: "RefundN",
                unique: true,
                filter: "[RefundN] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceCreditNotes_RefundN_OrderN",
                table: "InvoiceCreditNotes",
                columns: new[] { "RefundN", "OrderN" },
                unique: true,
                filter: "[RefundN] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceCreditNotes_SourceInvoiceItemN",
                table: "InvoiceCreditNotes",
                column: "SourceInvoiceItemN");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceCreditNotes_SourceInvoiceN",
                table: "InvoiceCreditNotes",
                column: "SourceInvoiceN");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                EXEC(N'IF EXISTS (SELECT 1 FROM [InvoiceCreditNotes])
                       OR EXISTS (SELECT 1 FROM [Invoices] WHERE [InvoiceTypeN] = 2)
                       OR EXISTS (SELECT 1 FROM [InvoiceAdvanceDeductions] WHERE [CreditNotes] IS NOT NULL)
                       THROW 51049, N''Връщането ще загуби кредитни известия или техните данни в крайните фактури.'', 1;');
                """);

            migrationBuilder.DropTable(
                name: "InvoiceCreditNotes");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoices_Amounts",
                table: "Invoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoices_Number",
                table: "Invoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoices_SalePayment",
                table: "Invoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_InvoiceAdvanceDeductions_CreditNotes",
                table: "InvoiceAdvanceDeductions");

            migrationBuilder.DropColumn(
                name: "CreditNotes",
                table: "InvoiceAdvanceDeductions");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Invoices_Amounts",
                table: "Invoices",
                sql: "[NetAmount] >= 0 AND [VatAmount] >= 0 AND [NetAmount] + [VatAmount] = [TotalAmount] AND ([TotalAmount] > 0 OR [InvoiceTypeN] = 1)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Invoices_Number",
                table: "Invoices",
                sql: "LEN(LTRIM([Number])) > 0 AND [Direction] IN (1, 2) AND ([InvoiceTypeN] NOT IN (1, 4) OR ([Direction] = 2 AND [InvoiceNumberN] = 1 AND DATALENGTH([Number]) = 20 AND [Number] COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9]%' AND [Number] <> N'0000000000'))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Invoices_SalePayment",
                table: "Invoices",
                sql: "[InvoiceTypeN] NOT IN (1, 4) OR ([PayType] IS NOT NULL AND NULLIF(LTRIM(RTRIM(REPLACE(REPLACE(REPLACE([PaymentMethod], NCHAR(9), N''), NCHAR(10), N''), NCHAR(13), N''))), N'') IS NOT NULL)");
        }
    }
}
