using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddWarehouseOperations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Documents",
                columns: table => new
                {
                    N = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    StoreN = table.Column<int>(type: "int", nullable: false),
                    DocumentTypeN = table.Column<int>(type: "int", nullable: false),
                    PartnerN = table.Column<int>(type: "int", nullable: true),
                    OrderN = table.Column<int>(type: "int", nullable: true),
                    SourceDocumentN = table.Column<int>(type: "int", nullable: true),
                    Direction = table.Column<int>(type: "int", nullable: false),
                    Number = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    IssuerSnapshot = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedById = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    CreatedByName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    PartnerSnapshot = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Note = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    IsSupplierNumber = table.Column<bool>(type: "bit", nullable: false),
                    PricesIncludeVat = table.Column<bool>(type: "bit", nullable: false),
                    DocumentDate = table.Column<DateOnly>(type: "date", nullable: false),
                    PostedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    DueOn = table.Column<DateOnly>(type: "date", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    SubmissionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    NetAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    VatAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    TotalAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Documents", x => x.N);
                    table.CheckConstraint("CK_Documents_Amounts", "[NetAmount] + [VatAmount] = [TotalAmount]");
                    table.CheckConstraint("CK_Documents_Delivery", "[DocumentTypeN] <> 3 OR [PartnerN] IS NOT NULL");
                    table.CheckConstraint("CK_Documents_Number", "LEN(LTRIM([Number])) > 0 AND [Direction] IN (1, 2) AND ([IsSupplierNumber] = 0 OR ([Direction] = 1 AND [PartnerN] IS NOT NULL))");
                    table.ForeignKey(
                        name: "FK_Documents_DocumentTypes_DocumentTypeN",
                        column: x => x.DocumentTypeN,
                        principalTable: "DocumentTypes",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Documents_Documents_SourceDocumentN",
                        column: x => x.SourceDocumentN,
                        principalTable: "Documents",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Documents_Orders_OrderN",
                        column: x => x.OrderN,
                        principalTable: "Orders",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Documents_Partners_PartnerN",
                        column: x => x.PartnerN,
                        principalTable: "Partners",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Documents_Stores_StoreN",
                        column: x => x.StoreN,
                        principalTable: "Stores",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "StoreStocks",
                columns: table => new
                {
                    N = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    StoreN = table.Column<int>(type: "int", nullable: false),
                    ProductN = table.Column<int>(type: "int", nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    ReservedQuantity = table.Column<int>(type: "int", nullable: false),
                    VariantN = table.Column<int>(type: "int", nullable: true),
                    StockValue = table.Column<decimal>(type: "decimal(22,6)", precision: 22, scale: 6, nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StoreStocks", x => x.N);
                    table.CheckConstraint("CK_StoreStocks_Reservation", "[ReservedQuantity] >= 0 AND [Quantity] >= [ReservedQuantity]");
                    table.CheckConstraint("CK_StoreStocks_Value", "[StockValue] >= 0 AND ([Quantity] > 0 OR [StockValue] = 0)");
                    table.ForeignKey(
                        name: "FK_StoreStocks_ProductVariants_VariantN",
                        column: x => x.VariantN,
                        principalTable: "ProductVariants",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StoreStocks_Products_ProductN",
                        column: x => x.ProductN,
                        principalTable: "Products",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StoreStocks_Stores_StoreN",
                        column: x => x.StoreN,
                        principalTable: "Stores",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DocumentHistory",
                columns: table => new
                {
                    N = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    DocumentN = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ActorId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    ActorName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Action = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    Details = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentHistory", x => x.N);
                    table.ForeignKey(
                        name: "FK_DocumentHistory_Documents_DocumentN",
                        column: x => x.DocumentN,
                        principalTable: "Documents",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DocumentItems",
                columns: table => new
                {
                    N = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    DocumentN = table.Column<int>(type: "int", nullable: false),
                    ProductN = table.Column<int>(type: "int", nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    VariantN = table.Column<int>(type: "int", nullable: true),
                    OrderItemN = table.Column<int>(type: "int", nullable: true),
                    SourceDocumentItemN = table.Column<int>(type: "int", nullable: true),
                    Name = table.Column<string>(type: "nvarchar(800)", maxLength: 800, nullable: false),
                    Unit = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    UnitPrice = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: false),
                    Discount = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: false),
                    VatRate = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: false),
                    UnitPriceIncludesVat = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentItems", x => x.N);
                    table.CheckConstraint("CK_DocumentItems_Values", "[Quantity] > 0 AND [UnitPrice] >= 0 AND [Discount] BETWEEN 0 AND 100 AND [VatRate] IN (0,20)");
                    table.ForeignKey(
                        name: "FK_DocumentItems_DocumentItems_SourceDocumentItemN",
                        column: x => x.SourceDocumentItemN,
                        principalTable: "DocumentItems",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DocumentItems_Documents_DocumentN",
                        column: x => x.DocumentN,
                        principalTable: "Documents",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DocumentItems_ProductVariants_VariantN",
                        column: x => x.VariantN,
                        principalTable: "ProductVariants",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DocumentItems_Products_ProductN",
                        column: x => x.ProductN,
                        principalTable: "Products",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SupplierPayments",
                columns: table => new
                {
                    N = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    DocumentN = table.Column<int>(type: "int", nullable: false),
                    MethodN = table.Column<int>(type: "int", nullable: false),
                    SubmissionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    PaidOn = table.Column<DateOnly>(type: "date", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ActorId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    ActorName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    MethodName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Note = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupplierPayments", x => x.N);
                    table.CheckConstraint("CK_SupplierPayments_Amount", "[Amount] > 0");
                    table.ForeignKey(
                        name: "FK_SupplierPayments_Documents_DocumentN",
                        column: x => x.DocumentN,
                        principalTable: "Documents",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SupplierPayments_PaymentMethods_MethodN",
                        column: x => x.MethodN,
                        principalTable: "PaymentMethods",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "StoreReservations",
                columns: table => new
                {
                    N = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    StoreStockN = table.Column<int>(type: "int", nullable: false),
                    OrderItemN = table.Column<int>(type: "int", nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ActorId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StoreReservations", x => x.N);
                    table.CheckConstraint("CK_StoreReservations_Positive", "[Quantity] > 0");
                    table.ForeignKey(
                        name: "FK_StoreReservations_OrderItems_OrderItemN",
                        column: x => x.OrderItemN,
                        principalTable: "OrderItems",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StoreReservations_StoreStocks_StoreStockN",
                        column: x => x.StoreStockN,
                        principalTable: "StoreStocks",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "StockMovements",
                columns: table => new
                {
                    N = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    StoreStockN = table.Column<int>(type: "int", nullable: false),
                    DocumentItemN = table.Column<int>(type: "int", nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    QuantityAfter = table.Column<int>(type: "int", nullable: false),
                    Value = table.Column<decimal>(type: "decimal(22,6)", precision: 22, scale: 6, nullable: false),
                    StockValueAfter = table.Column<decimal>(type: "decimal(22,6)", precision: 22, scale: 6, nullable: false),
                    Revaluation = table.Column<decimal>(type: "decimal(22,6)", precision: 22, scale: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StockMovements", x => x.N);
                    table.CheckConstraint("CK_StockMovements_Values", "[Quantity] <> 0 AND [QuantityAfter] >= 0 AND [StockValueAfter] >= 0 AND (([Quantity] < 0 AND [Value] <= 0) OR ([Quantity] > 0 AND [Value] >= 0))");
                    table.ForeignKey(
                        name: "FK_StockMovements_DocumentItems_DocumentItemN",
                        column: x => x.DocumentItemN,
                        principalTable: "DocumentItems",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StockMovements_StoreStocks_StoreStockN",
                        column: x => x.StoreStockN,
                        principalTable: "StoreStocks",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentHistory_DocumentN_CreatedAtUtc_N",
                table: "DocumentHistory",
                columns: new[] { "DocumentN", "CreatedAtUtc", "N" });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentItems_DocumentN",
                table: "DocumentItems",
                column: "DocumentN");

            migrationBuilder.CreateIndex(
                name: "IX_DocumentItems_OrderItemN",
                table: "DocumentItems",
                column: "OrderItemN");

            migrationBuilder.CreateIndex(
                name: "IX_DocumentItems_ProductN_VariantN_DocumentN",
                table: "DocumentItems",
                columns: new[] { "ProductN", "VariantN", "DocumentN" });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentItems_SourceDocumentItemN",
                table: "DocumentItems",
                column: "SourceDocumentItemN");

            migrationBuilder.CreateIndex(
                name: "IX_DocumentItems_VariantN",
                table: "DocumentItems",
                column: "VariantN");

            migrationBuilder.CreateIndex(
                name: "IX_Documents_DocumentTypeN_DueOn_N",
                table: "Documents",
                columns: new[] { "DocumentTypeN", "DueOn", "N" });

            migrationBuilder.CreateIndex(
                name: "IX_Documents_OrderN",
                table: "Documents",
                column: "OrderN");

            migrationBuilder.CreateIndex(
                name: "IX_Documents_PartnerN_DocumentTypeN_Number",
                table: "Documents",
                columns: new[] { "PartnerN", "DocumentTypeN", "Number" },
                filter: "[IsSupplierNumber] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_Documents_SourceDocumentN_DocumentTypeN",
                table: "Documents",
                columns: new[] { "SourceDocumentN", "DocumentTypeN" },
                unique: true,
                filter: "[SourceDocumentN] IS NOT NULL AND [DocumentTypeN] IN (5, 6)");

            migrationBuilder.CreateIndex(
                name: "IX_Documents_StoreN_Direction_Number",
                table: "Documents",
                columns: new[] { "StoreN", "Direction", "Number" },
                unique: true,
                filter: "[IsSupplierNumber] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_Documents_StoreN_PostedOn_N",
                table: "Documents",
                columns: new[] { "StoreN", "PostedOn", "N" });

            migrationBuilder.CreateIndex(
                name: "IX_Documents_SubmissionId",
                table: "Documents",
                column: "SubmissionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_DocumentItemN",
                table: "StockMovements",
                column: "DocumentItemN",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_StoreStockN_N",
                table: "StockMovements",
                columns: new[] { "StoreStockN", "N" });

            migrationBuilder.CreateIndex(
                name: "IX_StoreReservations_OrderItemN",
                table: "StoreReservations",
                column: "OrderItemN");

            migrationBuilder.CreateIndex(
                name: "IX_StoreReservations_StoreStockN_OrderItemN",
                table: "StoreReservations",
                columns: new[] { "StoreStockN", "OrderItemN" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StoreStocks_ProductN",
                table: "StoreStocks",
                column: "ProductN");

            migrationBuilder.CreateIndex(
                name: "IX_StoreStocks_StoreN_ProductN_VariantN",
                table: "StoreStocks",
                columns: new[] { "StoreN", "ProductN", "VariantN" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StoreStocks_VariantN",
                table: "StoreStocks",
                column: "VariantN");

            migrationBuilder.CreateIndex(
                name: "IX_SupplierPayments_DocumentN",
                table: "SupplierPayments",
                column: "DocumentN");

            migrationBuilder.CreateIndex(
                name: "IX_SupplierPayments_MethodN",
                table: "SupplierPayments",
                column: "MethodN");

            migrationBuilder.CreateIndex(
                name: "IX_SupplierPayments_PaidOn_N",
                table: "SupplierPayments",
                columns: new[] { "PaidOn", "N" });

            migrationBuilder.CreateIndex(
                name: "IX_SupplierPayments_SubmissionId",
                table: "SupplierPayments",
                column: "SubmissionId",
                unique: true);

            // In cents before VAT, retain sixths (gross / 1.20) and fifths (net * 1.20).
            // Round once after summing, even when lines retain different input price bases.
            // EXEC keeps CREATE TRIGGER first in its batch in idempotent scripts.
            migrationBuilder.Sql("""
                EXEC(N'
                CREATE OR ALTER TRIGGER [TR_DocumentItems_Totals] ON [DocumentItems]
                AFTER INSERT, UPDATE, DELETE AS
                BEGIN
                    SET NOCOUNT ON;
                    WITH affected AS (
                        SELECT [DocumentN] FROM inserted UNION SELECT [DocumentN] FROM deleted
                    ), amounts AS (
                        SELECT a.[DocumentN],
                            CONVERT(decimal(30,8), COALESCE(SUM(l.cents *
                                CASE WHEN i.[VatRate] = 20 AND i.[UnitPriceIncludesVat] = 1 THEN 5 ELSE 6 END), 0)) AS net6,
                            CONVERT(decimal(30,8), COALESCE(SUM(l.cents *
                                CASE WHEN i.[VatRate] = 20 AND i.[UnitPriceIncludesVat] = 0 THEN 6 ELSE 5 END), 0)) AS gross5
                        FROM affected a
                        LEFT JOIN [DocumentItems] i ON i.[DocumentN] = a.[DocumentN]
                        CROSS APPLY (VALUES (CONVERT(decimal(26,8), i.[UnitPrice] * i.[Quantity] * (100.00 - i.[Discount])))) l(cents)
                        GROUP BY a.[DocumentN]
                    ), totals AS (
                        SELECT [DocumentN],
                            CONVERT(decimal(19,2), (net6 + 3 - (net6 + 3) % 6) / 600) AS net,
                            CONVERT(decimal(19,2), (gross5 + 2.5 - (gross5 + 2.5) % 5) / 500) AS gross
                        FROM amounts
                    )
                    UPDATE d SET [NetAmount] = t.net, [VatAmount] = t.gross - t.net, [TotalAmount] = t.gross
                    FROM [Documents] d JOIN totals t ON d.[N] = t.[DocumentN];
                END;');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [Documents]) OR EXISTS (SELECT 1 FROM [StoreStocks])
                    THROW 51042, N'Има въведени документи или складови наличности. Връщането ще загуби данни.', 1;
                """);

            migrationBuilder.DropTable(
                name: "DocumentHistory");

            migrationBuilder.DropTable(
                name: "StockMovements");

            migrationBuilder.DropTable(
                name: "StoreReservations");

            migrationBuilder.DropTable(
                name: "SupplierPayments");

            migrationBuilder.DropTable(
                name: "DocumentItems");

            migrationBuilder.DropTable(
                name: "StoreStocks");

            migrationBuilder.DropTable(
                name: "Documents");
        }
    }
}
