using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddMonthlySalesReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoices_Amounts",
                table: "Invoices");

            migrationBuilder.AddUniqueConstraint(
                name: "AK_Invoices_N_CompanyN",
                table: "Invoices",
                columns: new[] { "N", "CompanyN" });

            migrationBuilder.CreateTable(
                name: "SalesReports",
                columns: table => new
                {
                    InvoiceN = table.Column<int>(type: "int", nullable: false),
                    CompanyN = table.Column<int>(type: "int", nullable: false),
                    Period = table.Column<DateOnly>(type: "date", nullable: false),
                    Snapshot = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Fingerprint = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalesReports", x => x.InvoiceN);
                    table.CheckConstraint("CK_SalesReports_Period", "DAY([Period]) = 1");
                    table.CheckConstraint("CK_SalesReports_Snapshot", "ISJSON([Snapshot]) = 1 AND LEN(LTRIM([Fingerprint])) > 0");
                    table.ForeignKey(
                        name: "FK_SalesReports_Invoices_InvoiceN_CompanyN",
                        columns: x => new { x.InvoiceN, x.CompanyN },
                        principalTable: "Invoices",
                        principalColumns: new[] { "N", "CompanyN" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SalesReportSources",
                columns: table => new
                {
                    N = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    InvoiceN = table.Column<int>(type: "int", nullable: false),
                    DocumentN = table.Column<int>(type: "int", nullable: true),
                    PaymentN = table.Column<long>(type: "bigint", nullable: true),
                    OrderN = table.Column<int>(type: "int", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    NetAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    VatAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    TotalAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalesReportSources", x => x.N);
                    table.CheckConstraint("CK_SalesReportSources_Amounts", "[NetAmount] + [VatAmount] = [TotalAmount] AND (([Kind] IN ('Sale','Deposit') AND [TotalAmount] >= 0) OR ([Kind] IN ('Credit','Deduction','Refund') AND [TotalAmount] <= 0))");
                    table.CheckConstraint("CK_SalesReportSources_Source", "([Kind] IN ('Sale','Credit') AND [DocumentN] IS NOT NULL AND [PaymentN] IS NULL) OR ([Kind] IN ('Deposit','Deduction','Refund') AND [DocumentN] IS NULL AND [PaymentN] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_SalesReportSources_Documents_DocumentN",
                        column: x => x.DocumentN,
                        principalTable: "Documents",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SalesReportSources_OrderPayments_PaymentN_OrderN",
                        columns: x => new { x.PaymentN, x.OrderN },
                        principalTable: "OrderPayments",
                        principalColumns: new[] { "N", "OrderN" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SalesReportSources_Orders_OrderN",
                        column: x => x.OrderN,
                        principalTable: "Orders",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SalesReportSources_SalesReports_InvoiceN",
                        column: x => x.InvoiceN,
                        principalTable: "SalesReports",
                        principalColumn: "InvoiceN",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Invoices_Amounts",
                table: "Invoices",
                sql: "[NetAmount] + [VatAmount] = [TotalAmount] AND ([InvoiceTypeN] = 6 OR ([InvoiceTypeN] = 2 AND [NetAmount] <= 0 AND [VatAmount] <= 0 AND [TotalAmount] < 0) OR ([InvoiceTypeN] <> 2 AND [NetAmount] >= 0 AND [VatAmount] >= 0 AND ([TotalAmount] > 0 OR [InvoiceTypeN] = 1)))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Invoices_ReportSeries",
                table: "Invoices",
                sql: "[InvoiceTypeN] <> 6 OR ([Direction] = 2 AND [InvoiceNumberN] = 3)");

            migrationBuilder.CreateIndex(
                name: "IX_SalesReports_CompanyN_Period",
                table: "SalesReports",
                columns: new[] { "CompanyN", "Period" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SalesReports_InvoiceN_CompanyN",
                table: "SalesReports",
                columns: new[] { "InvoiceN", "CompanyN" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SalesReportSources_DocumentN",
                table: "SalesReportSources",
                column: "DocumentN",
                unique: true,
                filter: "[DocumentN] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SalesReportSources_InvoiceN",
                table: "SalesReportSources",
                column: "InvoiceN");

            migrationBuilder.CreateIndex(
                name: "IX_SalesReportSources_OrderN",
                table: "SalesReportSources",
                column: "OrderN");

            migrationBuilder.CreateIndex(
                name: "IX_SalesReportSources_PaymentN_Kind",
                table: "SalesReportSources",
                columns: new[] { "PaymentN", "Kind" },
                unique: true,
                filter: "[PaymentN] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SalesReportSources_PaymentN_OrderN",
                table: "SalesReportSources",
                columns: new[] { "PaymentN", "OrderN" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM SalesReports)
                    THROW 51000, 'Cannot remove monthly sales reports with existing reports.', 1;
                """);

            migrationBuilder.DropTable(
                name: "SalesReportSources");

            migrationBuilder.DropTable(
                name: "SalesReports");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_Invoices_N_CompanyN",
                table: "Invoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoices_Amounts",
                table: "Invoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoices_ReportSeries",
                table: "Invoices");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Invoices_Amounts",
                table: "Invoices",
                sql: "[NetAmount] + [VatAmount] = [TotalAmount] AND (([InvoiceTypeN] = 2 AND [NetAmount] <= 0 AND [VatAmount] <= 0 AND [TotalAmount] < 0) OR ([InvoiceTypeN] <> 2 AND [NetAmount] >= 0 AND [VatAmount] >= 0 AND ([TotalAmount] > 0 OR [InvoiceTypeN] = 1)))");
        }
    }
}
