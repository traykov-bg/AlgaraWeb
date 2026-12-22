using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddIssuedInvoices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Invoices",
                columns: table => new
                {
                    N = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CompanyN = table.Column<int>(type: "int", nullable: false),
                    PartnerN = table.Column<int>(type: "int", nullable: false),
                    InvoiceTypeN = table.Column<int>(type: "int", nullable: false),
                    InvoiceNumberN = table.Column<int>(type: "int", nullable: false),
                    Number = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Direction = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    InvoiceDate = table.Column<DateOnly>(type: "date", nullable: false),
                    TaxDate = table.Column<DateOnly>(type: "date", nullable: false),
                    DueOn = table.Column<DateOnly>(type: "date", nullable: true),
                    IssuerSnapshot = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    PartnerSnapshot = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    PaymentMethod = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    NetAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    VatAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    TotalAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    SubmissionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ActorId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    ActorName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Invoices", x => x.N);
                    table.CheckConstraint("CK_Invoices_Amounts", "[NetAmount] >= 0 AND [VatAmount] >= 0 AND [NetAmount] + [VatAmount] = [TotalAmount] AND [TotalAmount] > 0");
                    table.CheckConstraint("CK_Invoices_Number", "LEN(LTRIM([Number])) > 0 AND [Direction] IN (1, 2) AND ([InvoiceTypeN] <> 1 OR ([Direction] = 2 AND [InvoiceNumberN] = 1 AND DATALENGTH([Number]) = 20 AND [Number] COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9]%' AND [Number] <> N'0000000000'))");
                    table.CheckConstraint("CK_Invoices_Parties", "ISJSON([IssuerSnapshot]) = 1 AND ISJSON([PartnerSnapshot]) = 1");
                    table.ForeignKey(
                        name: "FK_Invoices_InvoiceNumbers_CompanyN_InvoiceNumberN",
                        columns: x => new { x.CompanyN, x.InvoiceNumberN },
                        principalTable: "InvoiceNumbers",
                        principalColumns: new[] { "CompanyN", "N" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Invoices_InvoiceTypes_InvoiceTypeN",
                        column: x => x.InvoiceTypeN,
                        principalTable: "InvoiceTypes",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Invoices_Partners_CompanyN",
                        column: x => x.CompanyN,
                        principalTable: "Partners",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Invoices_Partners_PartnerN",
                        column: x => x.PartnerN,
                        principalTable: "Partners",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceHistory",
                columns: table => new
                {
                    N = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    InvoiceN = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ActorId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    ActorName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Action = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    Details = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceHistory", x => x.N);
                    table.ForeignKey(
                        name: "FK_InvoiceHistory_Invoices_InvoiceN",
                        column: x => x.InvoiceN,
                        principalTable: "Invoices",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceItems",
                columns: table => new
                {
                    N = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    InvoiceN = table.Column<int>(type: "int", nullable: false),
                    DocumentItemN = table.Column<int>(type: "int", nullable: false),
                    ProductN = table.Column<int>(type: "int", nullable: false),
                    VariantN = table.Column<int>(type: "int", nullable: true),
                    Name = table.Column<string>(type: "nvarchar(800)", maxLength: 800, nullable: false),
                    Sku = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    Specification = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Unit = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    UnitPrice = table.Column<decimal>(type: "decimal(22,6)", precision: 22, scale: 6, nullable: false),
                    Discount = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: false),
                    VatRate = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: false),
                    NetAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    VatAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    TotalAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    Adjusted = table.Column<bool>(type: "bit", nullable: false),
                    IsService = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceItems", x => x.N);
                    table.CheckConstraint("CK_InvoiceItems_Amounts", "[NetAmount] >= 0 AND [VatAmount] >= 0 AND [NetAmount] + [VatAmount] = [TotalAmount]");
                    table.CheckConstraint("CK_InvoiceItems_Values", "[Quantity] > 0 AND [UnitPrice] >= 0 AND [Discount] BETWEEN 0 AND 100 AND [VatRate] IN (0,20)");
                    table.ForeignKey(
                        name: "FK_InvoiceItems_DocumentItems_DocumentItemN",
                        column: x => x.DocumentItemN,
                        principalTable: "DocumentItems",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceItems_Invoices_InvoiceN",
                        column: x => x.InvoiceN,
                        principalTable: "Invoices",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceItems_ProductVariants_VariantN",
                        column: x => x.VariantN,
                        principalTable: "ProductVariants",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceItems_Products_ProductN",
                        column: x => x.ProductN,
                        principalTable: "Products",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceReceipts",
                columns: table => new
                {
                    InvoiceN = table.Column<int>(type: "int", nullable: false),
                    DocumentN = table.Column<int>(type: "int", nullable: false),
                    OrderN = table.Column<int>(type: "int", nullable: false),
                    Number = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Store = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false),
                    CreditNumbers = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    DepositAtIssue = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceReceipts", x => new { x.InvoiceN, x.DocumentN });
                    table.CheckConstraint("CK_InvoiceReceipts_Snapshot", "[DepositAtIssue] >= 0 AND ISJSON([CreditNumbers]) = 1 AND LEFT(LTRIM([CreditNumbers]), 1) = N'['");
                    table.ForeignKey(
                        name: "FK_InvoiceReceipts_Documents_DocumentN",
                        column: x => x.DocumentN,
                        principalTable: "Documents",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceReceipts_Invoices_InvoiceN",
                        column: x => x.InvoiceN,
                        principalTable: "Invoices",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceReceipts_Orders_OrderN",
                        column: x => x.OrderN,
                        principalTable: "Orders",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceHistory_InvoiceN_CreatedAtUtc_N",
                table: "InvoiceHistory",
                columns: new[] { "InvoiceN", "CreatedAtUtc", "N" });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceItems_DocumentItemN",
                table: "InvoiceItems",
                column: "DocumentItemN");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceItems_InvoiceN_DocumentItemN",
                table: "InvoiceItems",
                columns: new[] { "InvoiceN", "DocumentItemN" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceItems_ProductN",
                table: "InvoiceItems",
                column: "ProductN");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceItems_VariantN",
                table: "InvoiceItems",
                column: "VariantN");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceReceipts_DocumentN",
                table: "InvoiceReceipts",
                column: "DocumentN",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceReceipts_OrderN",
                table: "InvoiceReceipts",
                column: "OrderN");

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_CompanyN_InvoiceDate_N",
                table: "Invoices",
                columns: new[] { "CompanyN", "InvoiceDate", "N" });

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_CompanyN_InvoiceNumberN_Number",
                table: "Invoices",
                columns: new[] { "CompanyN", "InvoiceNumberN", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_InvoiceTypeN",
                table: "Invoices",
                column: "InvoiceTypeN");

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_PartnerN",
                table: "Invoices",
                column: "PartnerN");

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_SubmissionId",
                table: "Invoices",
                column: "SubmissionId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [Invoices])
                    THROW 51044, N'Има издадени фактури. Връщането ще загуби документите и историята им.', 1;
                """);

            migrationBuilder.DropTable(
                name: "InvoiceHistory");

            migrationBuilder.DropTable(
                name: "InvoiceItems");

            migrationBuilder.DropTable(
                name: "InvoiceReceipts");

            migrationBuilder.DropTable(
                name: "Invoices");
        }
    }
}
