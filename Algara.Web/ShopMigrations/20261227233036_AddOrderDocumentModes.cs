using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddOrderDocumentModes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_DocumentItems_Stock",
                table: "DocumentItems");

            migrationBuilder.AddColumn<bool>(
                name: "AccountingDocumentsEnabled",
                table: "WarehouseActivations",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "StockDocumentsEnabled",
                table: "WarehouseActivations",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "HandoverOn",
                table: "Documents",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsCatalogueIssue",
                table: "DocumentItems",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.InsertData(
                table: "DocumentTypes",
                columns: new[] { "N", "Name" },
                values: new object[] { 12, "Изписване по поръчка" });

            // SQL Server also compiles a generated upgrade script as a single batch.
            // Defer the checks until the referenced columns have been added.
            migrationBuilder.Sql("""
                EXEC(N'ALTER TABLE [WarehouseActivations] WITH CHECK ADD CONSTRAINT [CK_WarehouseActivations_DocumentMode]
                    CHECK ([AccountingDocumentsEnabled] = 0 OR [StockDocumentsEnabled] = 1)');
                """);

            migrationBuilder.CreateIndex(
                name: "UX_OrderIssue_Order",
                table: "Documents",
                column: "OrderN",
                unique: true,
                filter: "[DocumentTypeN] = 12");

            migrationBuilder.Sql("""
                EXEC(N'ALTER TABLE [Documents] WITH CHECK ADD CONSTRAINT [CK_Documents_HandoverOn]
                    CHECK ([HandoverOn] IS NULL OR ([DocumentTypeN] = 1 AND [Direction] = 2 AND [OrderN] IS NOT NULL AND [HandoverOn] <= [DocumentDate]))');
                """);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Documents_OrderIssue",
                table: "Documents",
                sql: "[DocumentTypeN] <> 12 OR ([OrderN] IS NOT NULL AND [Direction] = 2 AND [IsCancelled] = 0 AND [SourceDocumentN] IS NULL AND [PartnerN] IS NULL)");

            migrationBuilder.Sql("""
                EXEC(N'ALTER TABLE [DocumentItems] WITH CHECK ADD CONSTRAINT [CK_DocumentItems_CatalogueIssue]
                    CHECK ([IsCatalogueIssue] = 0 OR ([OrderItemN] IS NOT NULL AND [IsService] = 0 AND [ValueOnly] = 0 AND [OriginalItemN] IS NULL AND [Quantity] < 0 AND [StockValue] IS NULL AND [CostPrice] IS NULL))');
                """);

            migrationBuilder.Sql("""
                EXEC(N'ALTER TABLE [DocumentItems] WITH CHECK ADD CONSTRAINT [CK_DocumentItems_Stock]
                    CHECK (([StockValue] IS NULL AND [CostPrice] IS NULL AND ([IsService] = 1 OR [ValueOnly] = 1 OR [OriginalItemN] IS NOT NULL OR [IsCatalogueIssue] = 1)) OR ([StockValue] IS NOT NULL AND [CostPrice] IS NOT NULL AND [CostPrice] >= 0 AND [IsService] = 0 AND [ValueOnly] = 0 AND [OriginalItemN] IS NULL AND (([Quantity] < 0 AND [StockValue] <= 0) OR ([Quantity] > 0 AND [StockValue] >= 0))))');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM WarehouseActivations WHERE StockDocumentsEnabled = 0 OR AccountingDocumentsEnabled = 0)
                   OR EXISTS (SELECT 1 FROM Documents WHERE DocumentTypeN = 12 OR HandoverOn IS NOT NULL)
                   OR EXISTS (SELECT 1 FROM DocumentItems WHERE IsCatalogueIssue = 1)
                    THROW 51079, 'Order modes or subsequent receipts are in use. Downgrade refused.', 1;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "CK_WarehouseActivations_DocumentMode",
                table: "WarehouseActivations");

            migrationBuilder.DropIndex(
                name: "UX_OrderIssue_Order",
                table: "Documents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Documents_HandoverOn",
                table: "Documents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Documents_OrderIssue",
                table: "Documents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DocumentItems_CatalogueIssue",
                table: "DocumentItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DocumentItems_Stock",
                table: "DocumentItems");

            migrationBuilder.DeleteData(
                table: "DocumentTypes",
                keyColumn: "N",
                keyValue: 12);

            migrationBuilder.DropColumn(
                name: "AccountingDocumentsEnabled",
                table: "WarehouseActivations");

            migrationBuilder.DropColumn(
                name: "StockDocumentsEnabled",
                table: "WarehouseActivations");

            migrationBuilder.DropColumn(
                name: "HandoverOn",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "IsCatalogueIssue",
                table: "DocumentItems");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DocumentItems_Stock",
                table: "DocumentItems",
                sql: "([StockValue] IS NULL AND [CostPrice] IS NULL AND ([IsService] = 1 OR [ValueOnly] = 1 OR [OriginalItemN] IS NOT NULL)) OR ([StockValue] IS NOT NULL AND [CostPrice] IS NOT NULL AND [CostPrice] >= 0 AND [IsService] = 0 AND [ValueOnly] = 0 AND [OriginalItemN] IS NULL AND (([Quantity] < 0 AND [StockValue] <= 0) OR ([Quantity] > 0 AND [StockValue] >= 0)))");
        }
    }
}
