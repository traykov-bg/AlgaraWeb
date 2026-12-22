using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddInvoiceAdvances : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoices_Amounts",
                table: "Invoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoices_Number",
                table: "Invoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoices_SalePayment",
                table: "Invoices");

            migrationBuilder.AddUniqueConstraint(
                name: "AK_OrderPayments_N_OrderN",
                table: "OrderPayments",
                columns: new[] { "N", "OrderN" });

            migrationBuilder.CreateTable(
                name: "InvoiceAdvances",
                columns: table => new
                {
                    InvoiceN = table.Column<int>(type: "int", nullable: false),
                    PaymentN = table.Column<long>(type: "bigint", nullable: false),
                    OrderN = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(800)", maxLength: 800, nullable: false),
                    VatRate = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceAdvances", x => x.InvoiceN);
                    table.CheckConstraint("CK_InvoiceAdvances_Line", "LEN(LTRIM([Name])) > 0 AND [VatRate] = 20");
                    table.ForeignKey(
                        name: "FK_InvoiceAdvances_Invoices_InvoiceN",
                        column: x => x.InvoiceN,
                        principalTable: "Invoices",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceAdvances_OrderPayments_PaymentN_OrderN",
                        columns: x => new { x.PaymentN, x.OrderN },
                        principalTable: "OrderPayments",
                        principalColumns: new[] { "N", "OrderN" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceAdvances_Orders_OrderN",
                        column: x => x.OrderN,
                        principalTable: "Orders",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceAdvanceDeductions",
                columns: table => new
                {
                    AdvanceInvoiceN = table.Column<int>(type: "int", nullable: false),
                    InvoiceN = table.Column<int>(type: "int", nullable: false),
                    Number = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    InvoiceDate = table.Column<DateOnly>(type: "date", nullable: false),
                    NetAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    VatAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    TotalAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceAdvanceDeductions", x => x.AdvanceInvoiceN);
                    table.CheckConstraint("CK_InvoiceAdvanceDeductions_Amounts", "[NetAmount] >= 0 AND [VatAmount] >= 0 AND [NetAmount] + [VatAmount] = [TotalAmount] AND [TotalAmount] > 0");
                    table.CheckConstraint("CK_InvoiceAdvanceDeductions_Source", "[InvoiceN] <> [AdvanceInvoiceN] AND LEN(LTRIM([Number])) > 0");
                    table.ForeignKey(
                        name: "FK_InvoiceAdvanceDeductions_InvoiceAdvances_AdvanceInvoiceN",
                        column: x => x.AdvanceInvoiceN,
                        principalTable: "InvoiceAdvances",
                        principalColumn: "InvoiceN",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceAdvanceDeductions_Invoices_InvoiceN",
                        column: x => x.InvoiceN,
                        principalTable: "Invoices",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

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

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceAdvanceDeductions_InvoiceN",
                table: "InvoiceAdvanceDeductions",
                column: "InvoiceN");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceAdvances_OrderN",
                table: "InvoiceAdvances",
                column: "OrderN");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceAdvances_PaymentN",
                table: "InvoiceAdvances",
                column: "PaymentN",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceAdvances_PaymentN_OrderN",
                table: "InvoiceAdvances",
                columns: new[] { "PaymentN", "OrderN" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                EXEC(N'IF EXISTS (SELECT 1 FROM [InvoiceAdvanceDeductions])
                       OR EXISTS (SELECT 1 FROM [InvoiceAdvances])
                       OR EXISTS (SELECT 1 FROM [Invoices] WHERE [InvoiceTypeN] = 4 OR [TotalAmount] = 0)
                       THROW 51047, N''Има авансови фактури, приспадания или фактури с нулева стойност. Връщането на миграцията е спряно.'', 1;');
                """);

            migrationBuilder.DropTable(
                name: "InvoiceAdvanceDeductions");

            migrationBuilder.DropTable(
                name: "InvoiceAdvances");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_OrderPayments_N_OrderN",
                table: "OrderPayments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoices_Amounts",
                table: "Invoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoices_Number",
                table: "Invoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoices_SalePayment",
                table: "Invoices");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Invoices_Amounts",
                table: "Invoices",
                sql: "[NetAmount] >= 0 AND [VatAmount] >= 0 AND [NetAmount] + [VatAmount] = [TotalAmount] AND [TotalAmount] > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Invoices_Number",
                table: "Invoices",
                sql: "LEN(LTRIM([Number])) > 0 AND [Direction] IN (1, 2) AND ([InvoiceTypeN] <> 1 OR ([Direction] = 2 AND [InvoiceNumberN] = 1 AND DATALENGTH([Number]) = 20 AND [Number] COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9]%' AND [Number] <> N'0000000000'))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Invoices_SalePayment",
                table: "Invoices",
                sql: "[InvoiceTypeN] <> 1 OR ([PayType] IS NOT NULL AND NULLIF(LTRIM(RTRIM(REPLACE(REPLACE(REPLACE([PaymentMethod], NCHAR(9), N''), NCHAR(10), N''), NCHAR(13), N''))), N'') IS NOT NULL)");
        }
    }
}
