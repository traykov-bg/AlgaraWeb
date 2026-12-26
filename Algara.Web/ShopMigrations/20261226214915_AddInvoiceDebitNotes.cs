using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddInvoiceDebitNotes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [Invoices] WHERE [InvoiceTypeN] = 3)
                    THROW 51000, 'Review legacy debit notes before upgrading.', 1;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "CK_Orders_Credits",
                table: "Orders");

            migrationBuilder.AddColumn<decimal>(
                name: "DebitedAmount",
                table: "StandaloneInvoices",
                type: "decimal(19,2)",
                precision: 19,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "DebitedAmount",
                table: "Orders",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "InvoiceDebitNotes",
                columns: table => new
                {
                    InvoiceN = table.Column<int>(type: "int", nullable: false),
                    CompanyN = table.Column<int>(type: "int", nullable: false),
                    SourceInvoiceN = table.Column<int>(type: "int", nullable: false),
                    SourceNumber = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    SourceDate = table.Column<DateOnly>(type: "date", nullable: false),
                    StandaloneInvoiceN = table.Column<int>(type: "int", nullable: true),
                    ReceiptN = table.Column<int>(type: "int", nullable: true),
                    ReceiptNumber = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    OrderN = table.Column<int>(type: "int", nullable: true),
                    Reason = table.Column<string>(type: "nvarchar(250)", maxLength: 250, nullable: false),
                    DueBefore = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceDebitNotes", x => x.InvoiceN);
                    table.CheckConstraint("CK_InvoiceDebitNotes_Source", "[InvoiceN] <> [SourceInvoiceN] AND LEN(LTRIM([Reason])) > 0 AND LEN(LTRIM([SourceNumber])) > 0 AND (([OrderN] IS NOT NULL AND [ReceiptN] IS NOT NULL AND [ReceiptNumber] IS NOT NULL AND LEN(LTRIM([ReceiptNumber])) > 0 AND [StandaloneInvoiceN] IS NULL) OR ([OrderN] IS NULL AND [ReceiptN] IS NULL AND [ReceiptNumber] IS NULL AND [StandaloneInvoiceN] IS NOT NULL AND [StandaloneInvoiceN] = [SourceInvoiceN]))");
                    table.ForeignKey(
                        name: "FK_InvoiceDebitNotes_InvoiceReceipts_SourceInvoiceN_ReceiptN",
                        columns: x => new { x.SourceInvoiceN, x.ReceiptN },
                        principalTable: "InvoiceReceipts",
                        principalColumns: new[] { "InvoiceN", "DocumentN" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceDebitNotes_Invoices_InvoiceN_CompanyN",
                        columns: x => new { x.InvoiceN, x.CompanyN },
                        principalTable: "Invoices",
                        principalColumns: new[] { "N", "CompanyN" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceDebitNotes_Invoices_SourceInvoiceN_CompanyN",
                        columns: x => new { x.SourceInvoiceN, x.CompanyN },
                        principalTable: "Invoices",
                        principalColumns: new[] { "N", "CompanyN" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceDebitNotes_Orders_OrderN",
                        column: x => x.OrderN,
                        principalTable: "Orders",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceDebitNotes_StandaloneInvoices_StandaloneInvoiceN",
                        column: x => x.StandaloneInvoiceN,
                        principalTable: "StandaloneInvoices",
                        principalColumn: "InvoiceN",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceDebitLines",
                columns: table => new
                {
                    N = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    InvoiceN = table.Column<int>(type: "int", nullable: false),
                    SourceInvoiceItemN = table.Column<int>(type: "int", nullable: true),
                    Name = table.Column<string>(type: "nvarchar(800)", maxLength: 800, nullable: false),
                    Specification = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Unit = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    IsService = table.Column<bool>(type: "bit", nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    PreviousTotal = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    PreviousPrice = table.Column<decimal>(type: "decimal(22,6)", precision: 22, scale: 6, nullable: false),
                    Price = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    VatRate = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: false),
                    NetAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    VatAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    TotalAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceDebitLines", x => x.N);
                    table.CheckConstraint("CK_InvoiceDebitLines_Amounts", "[PreviousTotal] >= 0 AND [PreviousPrice] >= 0 AND [Price] > [PreviousPrice] AND ROUND([PreviousPrice] * [Quantity], 2) = [PreviousTotal] AND [NetAmount] >= 0 AND [VatAmount] >= 0 AND [VatRate] = 20 AND [NetAmount] + [VatAmount] = [TotalAmount] AND [TotalAmount] > 0 AND [TotalAmount] + [PreviousTotal] = [Quantity] * [Price]");
                    table.CheckConstraint("CK_InvoiceDebitLines_Source", "LEN(LTRIM([Name])) > 0 AND LEN(LTRIM([Unit])) > 0 AND [Quantity] > 0 AND ([SourceInvoiceItemN] IS NOT NULL OR ([IsService] = 1 AND [Quantity] = 1 AND [PreviousTotal] = 0))");
                    table.ForeignKey(
                        name: "FK_InvoiceDebitLines_InvoiceDebitNotes_InvoiceN",
                        column: x => x.InvoiceN,
                        principalTable: "InvoiceDebitNotes",
                        principalColumn: "InvoiceN",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceDebitLines_InvoiceItems_SourceInvoiceItemN",
                        column: x => x.SourceInvoiceItemN,
                        principalTable: "InvoiceItems",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_StandaloneInvoices_Debits",
                table: "StandaloneInvoices",
                sql: "[DebitedAmount] >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Orders_Credits",
                table: "Orders",
                sql: "[DebitedAmount] >= 0 AND [CreditedAmount] >= 0 AND ([CreditedAmount] = 0 OR [CreditedAmount] <= [TotalAmount] + [DebitedAmount])");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Invoices_Debit",
                table: "Invoices",
                sql: "[InvoiceTypeN] <> 3 OR ([Direction] = 2 AND [InvoiceNumberN] = 1 AND [TaxDate] <= [InvoiceDate] AND DATALENGTH([Number]) = 20 AND [Number] COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9]%' AND [Number] <> N'0000000000' AND ([PayType] IS NOT NULL AND NULLIF(LTRIM(RTRIM(REPLACE(REPLACE(REPLACE([PaymentMethod], NCHAR(9), N''), NCHAR(10), N''), NCHAR(13), N''))), N'') IS NOT NULL))");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDebitLines_InvoiceN_SourceInvoiceItemN",
                table: "InvoiceDebitLines",
                columns: new[] { "InvoiceN", "SourceInvoiceItemN" },
                unique: true,
                filter: "[SourceInvoiceItemN] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDebitLines_SourceInvoiceItemN",
                table: "InvoiceDebitLines",
                column: "SourceInvoiceItemN");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDebitNotes_InvoiceN_CompanyN",
                table: "InvoiceDebitNotes",
                columns: new[] { "InvoiceN", "CompanyN" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDebitNotes_OrderN",
                table: "InvoiceDebitNotes",
                column: "OrderN");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDebitNotes_ReceiptN",
                table: "InvoiceDebitNotes",
                column: "ReceiptN");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDebitNotes_SourceInvoiceN_CompanyN",
                table: "InvoiceDebitNotes",
                columns: new[] { "SourceInvoiceN", "CompanyN" });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDebitNotes_SourceInvoiceN_ReceiptN",
                table: "InvoiceDebitNotes",
                columns: new[] { "SourceInvoiceN", "ReceiptN" });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDebitNotes_StandaloneInvoiceN",
                table: "InvoiceDebitNotes",
                column: "StandaloneInvoiceN");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [Invoices] WHERE [InvoiceTypeN] = 3)
                    OR EXISTS (SELECT 1 FROM [InvoiceDebitNotes])
                    OR EXISTS (SELECT 1 FROM [Orders] WHERE [DebitedAmount] <> 0)
                    OR EXISTS (SELECT 1 FROM [StandaloneInvoices] WHERE [DebitedAmount] <> 0)
                    THROW 51000, 'Cannot remove existing debit notes or increases.', 1;
                """);

            migrationBuilder.DropTable(
                name: "InvoiceDebitLines");

            migrationBuilder.DropTable(
                name: "InvoiceDebitNotes");

            migrationBuilder.DropCheckConstraint(
                name: "CK_StandaloneInvoices_Debits",
                table: "StandaloneInvoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Orders_Credits",
                table: "Orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoices_Debit",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "DebitedAmount",
                table: "StandaloneInvoices");

            migrationBuilder.DropColumn(
                name: "DebitedAmount",
                table: "Orders");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Orders_Credits",
                table: "Orders",
                sql: "[CreditedAmount] >= 0 AND ([CreditedAmount] = 0 OR [CreditedAmount] <= [TotalAmount])");
        }
    }
}
