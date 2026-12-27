using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddSupplierReturns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_SupplierPayments_Amount",
                table: "SupplierPayments");

            migrationBuilder.AddColumn<int>(
                name: "ReturnDocumentN",
                table: "SupplierInvoiceDetails",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "SupplierOffsets",
                columns: table => new
                {
                    N = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    DocumentN = table.Column<int>(type: "int", nullable: true),
                    InvoiceN = table.Column<int>(type: "int", nullable: true),
                    TargetDocumentN = table.Column<int>(type: "int", nullable: true),
                    TargetInvoiceN = table.Column<int>(type: "int", nullable: true),
                    Amount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    SubmissionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PaidOn = table.Column<DateOnly>(type: "date", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false, computedColumnSql: "CONVERT(datetime2(7), SWITCHOFFSET([CreatedAt], '+00:00'))"),
                    ActorId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    ActorName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Note = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    InvoiceIsExpense = table.Column<bool>(type: "bit", nullable: true, computedColumnSql: "CASE WHEN [InvoiceN] IS NOT NULL THEN CONVERT(bit, 1) END", stored: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false, defaultValueSql: "SYSDATETIMEOFFSET()"),
                    TargetInvoiceIsExpense = table.Column<bool>(type: "bit", nullable: true, computedColumnSql: "CASE WHEN [TargetInvoiceN] IS NOT NULL THEN CONVERT(bit, 1) END", stored: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupplierOffsets", x => x.N);
                    table.CheckConstraint("CK_SupplierOffsets_Amount", "[Amount] > 0");
                    table.CheckConstraint("CK_SupplierOffsets_Distinct", "([DocumentN] IS NULL OR [TargetDocumentN] IS NULL OR [DocumentN] <> [TargetDocumentN]) AND ([InvoiceN] IS NULL OR [TargetInvoiceN] IS NULL OR [InvoiceN] <> [TargetInvoiceN])");
                    table.CheckConstraint("CK_SupplierOffsets_Source", "([DocumentN] IS NULL AND [InvoiceN] IS NOT NULL) OR ([DocumentN] IS NOT NULL AND [InvoiceN] IS NULL)");
                    table.CheckConstraint("CK_SupplierOffsets_Target", "([TargetDocumentN] IS NULL AND [TargetInvoiceN] IS NOT NULL) OR ([TargetDocumentN] IS NOT NULL AND [TargetInvoiceN] IS NULL)");
                    table.ForeignKey(
                        name: "FK_SupplierOffsets_Documents_DocumentN",
                        column: x => x.DocumentN,
                        principalTable: "Documents",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SupplierOffsets_Documents_TargetDocumentN",
                        column: x => x.TargetDocumentN,
                        principalTable: "Documents",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SupplierOffsets_Invoices_InvoiceN",
                        column: x => x.InvoiceN,
                        principalTable: "Invoices",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SupplierOffsets_Invoices_TargetInvoiceN",
                        column: x => x.TargetInvoiceN,
                        principalTable: "Invoices",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SupplierOffsets_SupplierInvoiceDetails_InvoiceN_InvoiceIsExpense",
                        columns: x => new { x.InvoiceN, x.InvoiceIsExpense },
                        principalTable: "SupplierInvoiceDetails",
                        principalColumns: new[] { "InvoiceN", "IsExpense" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SupplierOffsets_SupplierInvoiceDetails_TargetInvoiceN_TargetInvoiceIsExpense",
                        columns: x => new { x.TargetInvoiceN, x.TargetInvoiceIsExpense },
                        principalTable: "SupplierInvoiceDetails",
                        principalColumns: new[] { "InvoiceN", "IsExpense" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SupplierReturnLines",
                columns: table => new
                {
                    DocumentItemN = table.Column<int>(type: "int", nullable: false),
                    InvoiceItemN = table.Column<int>(type: "int", nullable: true),
                    NetAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    VatAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupplierReturnLines", x => x.DocumentItemN);
                    table.CheckConstraint("CK_SupplierReturnLines_Amounts", "[NetAmount] >= 0 AND [VatAmount] >= 0");
                    table.ForeignKey(
                        name: "FK_SupplierReturnLines_DocumentItems_DocumentItemN",
                        column: x => x.DocumentItemN,
                        principalTable: "DocumentItems",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SupplierReturnLines_InvoiceItems_InvoiceItemN",
                        column: x => x.InvoiceItemN,
                        principalTable: "InvoiceItems",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_SupplierPayments_Amount",
                table: "SupplierPayments",
                sql: "[Amount] <> 0");

            // SQL Server compiles the entire migration script batch before adding
            // ReturnDocumentN. Delay binding the new column until it exists.
            migrationBuilder.Sql("""
                EXEC(N'CREATE UNIQUE INDEX [IX_SupplierInvoiceDetails_ReturnDocumentN_SourceInvoiceN]
                    ON [SupplierInvoiceDetails] ([ReturnDocumentN], [SourceInvoiceN]) WHERE [ReturnDocumentN] IS NOT NULL;
                    ALTER TABLE [SupplierInvoiceDetails] ADD CONSTRAINT [CK_SupplierInvoiceDetails_Return]
                    CHECK ([ReturnDocumentN] IS NULL OR ([SourceInvoiceN] IS NOT NULL AND [IsExpense] = 0));
                    ALTER TABLE [SupplierInvoiceDetails] ADD CONSTRAINT [FK_SupplierInvoiceDetails_Documents_ReturnDocumentN]
                    FOREIGN KEY ([ReturnDocumentN]) REFERENCES [Documents] ([N]) ON DELETE NO ACTION;');
                """);

            migrationBuilder.CreateIndex(
                name: "IX_SupplierOffsets_DocumentN",
                table: "SupplierOffsets",
                column: "DocumentN");

            migrationBuilder.CreateIndex(
                name: "IX_SupplierOffsets_InvoiceN_InvoiceIsExpense",
                table: "SupplierOffsets",
                columns: new[] { "InvoiceN", "InvoiceIsExpense" });

            migrationBuilder.CreateIndex(
                name: "IX_SupplierOffsets_PaidOn_N",
                table: "SupplierOffsets",
                columns: new[] { "PaidOn", "N" });

            migrationBuilder.CreateIndex(
                name: "IX_SupplierOffsets_SubmissionId",
                table: "SupplierOffsets",
                column: "SubmissionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SupplierOffsets_TargetDocumentN",
                table: "SupplierOffsets",
                column: "TargetDocumentN");

            migrationBuilder.CreateIndex(
                name: "IX_SupplierOffsets_TargetInvoiceN_TargetInvoiceIsExpense",
                table: "SupplierOffsets",
                columns: new[] { "TargetInvoiceN", "TargetInvoiceIsExpense" });

            migrationBuilder.CreateIndex(
                name: "IX_SupplierReturnLines_InvoiceItemN",
                table: "SupplierReturnLines",
                column: "InvoiceItemN");

            // The general document trigger derives totals from quantity and unit price.
            // A partial return instead shares the remaining net and gross cents independently.
            // Each batch of dependent rows runs after its stock lines. The final batch
            // recomputes the full receipt, including returns split across two invoices.
            const string trigger = """
                CREATE OR ALTER TRIGGER [dbo].[TR_SupplierReturnLines_Totals] ON [dbo].[SupplierReturnLines]
                AFTER INSERT, UPDATE, DELETE AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM deleted)
                        THROW 51142, 'Posted supplier return amounts are immutable.', 1;
                    IF EXISTS (
                        SELECT 1 FROM inserted r
                        WHERE NOT EXISTS (
                            SELECT 1 FROM dbo.DocumentItems i
                            JOIN dbo.Documents d ON d.N = i.DocumentN
                            JOIN dbo.DocumentItems src ON src.N = i.SourceDocumentItemN
                            JOIN dbo.Documents delivery ON delivery.N = src.DocumentN AND delivery.N = d.SourceDocumentN
                            WHERE i.N = r.DocumentItemN AND i.Quantity < 0 AND i.StockValue IS NOT NULL
                                AND d.Direction = 1 AND d.DocumentTypeN = 2 AND d.IsCancelled = 0
                                AND delivery.Direction = 1 AND delivery.DocumentTypeN = 1 AND delivery.IsCancelled = 0
                                AND d.StoreN = delivery.StoreN AND d.PartnerN = delivery.PartnerN
                                AND src.Quantity >= -i.Quantity AND src.StockValue IS NOT NULL
                                AND src.ProductN = i.ProductN AND src.VatRate = i.VatRate
                                AND (src.VariantN = i.VariantN OR (src.VariantN IS NULL AND i.VariantN IS NULL))
                                AND (r.InvoiceItemN IS NULL OR EXISTS (
                                    SELECT 1 FROM dbo.InvoiceItems li
                                    JOIN dbo.Invoices inv ON inv.N = li.InvoiceN AND inv.N = li.SupplierInvoiceN
                                    JOIN dbo.Partners store ON store.N = d.StoreN AND store.CompanyPartnerN = inv.CompanyN
                                    JOIN dbo.Partners supplier ON supplier.N = d.PartnerN AND supplier.CompanyPartnerN = inv.PartnerN
                                    WHERE li.N = r.InvoiceItemN AND li.DocumentItemN = src.N AND li.IsCancelled = 0
                                        AND li.Quantity >= -i.Quantity AND inv.Direction = 1
                                        AND inv.InvoiceTypeN = 1 AND inv.Status = N'Received'))))
                        THROW 51141, 'Supplier return must match its original delivery and billed row.', 1;

                    WITH affected AS (
                        SELECT DISTINCT i.DocumentN
                        FROM inserted r JOIN dbo.DocumentItems i ON i.N = r.DocumentItemN
                    ), totals AS (
                        SELECT a.DocumentN, SUM(r.NetAmount) AS net, SUM(r.VatAmount) AS vat,
                            SUM(r.NetAmount + r.VatAmount) AS gross
                        FROM affected a
                        JOIN dbo.DocumentItems i ON i.DocumentN = a.DocumentN
                        JOIN dbo.SupplierReturnLines r ON r.DocumentItemN = i.N
                        GROUP BY a.DocumentN
                    )
                    UPDATE d SET NetAmount = t.net, VatAmount = t.vat, TotalAmount = t.gross
                    FROM dbo.Documents d JOIN totals t ON d.N = t.DocumentN;
                END;
                """;
            migrationBuilder.Sql("EXEC(N'" + trigger.Replace("'", "''") + "');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                EXEC(N'IF EXISTS (SELECT 1 FROM dbo.SupplierReturnLines)
                    OR EXISTS (SELECT 1 FROM dbo.SupplierOffsets)
                    OR EXISTS (SELECT 1 FROM dbo.SupplierPayments WHERE Amount < 0)
                    OR EXISTS (SELECT 1 FROM dbo.SupplierInvoiceDetails WHERE ReturnDocumentN IS NOT NULL)
                    THROW 51000, ''Cannot downgrade after supplier returns, linked credits, refunds or offsets.'', 1;');
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_SupplierInvoiceDetails_Documents_ReturnDocumentN",
                table: "SupplierInvoiceDetails");

            migrationBuilder.DropTable(
                name: "SupplierOffsets");

            migrationBuilder.DropTable(
                name: "SupplierReturnLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SupplierPayments_Amount",
                table: "SupplierPayments");

            migrationBuilder.DropIndex(
                name: "IX_SupplierInvoiceDetails_ReturnDocumentN_SourceInvoiceN",
                table: "SupplierInvoiceDetails");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SupplierInvoiceDetails_Return",
                table: "SupplierInvoiceDetails");

            migrationBuilder.DropColumn(
                name: "ReturnDocumentN",
                table: "SupplierInvoiceDetails");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SupplierPayments_Amount",
                table: "SupplierPayments",
                sql: "[Amount] > 0");
        }
    }
}
