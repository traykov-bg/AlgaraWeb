using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class UnifyStockDocuments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            Batch(migrationBuilder, """
                IF EXISTS (
                    SELECT 1 FROM [StockMovements] m
                    JOIN [DocumentItems] i ON i.N = m.DocumentItemN
                    JOIN [Documents] d ON d.N = i.DocumentN
                    JOIN [StoreStocks] s ON s.N = m.StoreStockN
                    WHERE s.StoreN <> d.StoreN OR s.ProductN <> i.ProductN OR ISNULL(s.VariantN, -1) <> ISNULL(i.VariantN, -1)
                       OR ABS(m.Quantity) <> i.Quantity OR i.IsService = 1 OR i.ValueOnly = 1 OR i.OriginalItemN IS NOT NULL
                       OR (d.DocumentTypeN IN (1, 4, 5, 8, 10) AND m.Quantity >= 0)
                       OR (d.DocumentTypeN IN (2, 3, 6, 7, 9, 11) AND m.Quantity <= 0))
                    THROW 51120, 'The warehouse movement differs from its document or stock position.', 1;
                IF EXISTS (
                    SELECT 1 FROM [DocumentItems] i
                    WHERE i.IsService = 0 AND i.ValueOnly = 0 AND i.OriginalItemN IS NULL
                      AND NOT EXISTS (SELECT 1 FROM [StockMovements] m WHERE m.DocumentItemN = i.N))
                    THROW 51121, 'A physical document line has no movement. Reconcile stock first.', 1;
                IF EXISTS (
                    SELECT 1 FROM [Documents] d JOIN [DocumentTypes] t ON t.N = d.DocumentTypeN
                    WHERE t.Direction <> d.Direction)
                    THROW 51122, 'A historical document direction does not match the original type.', 1;
                IF EXISTS (
                    SELECT 1 FROM [Invoices] i JOIN [InvoiceTypes] t ON t.N = i.InvoiceTypeN
                    WHERE t.Direction <> i.Direction OR t.InvoiceNumberN <> i.InvoiceNumberN
                       OR (i.InvoiceTypeN = 8 AND i.TotalAmount >= 0))
                    THROW 51123, 'Review legacy invoice direction, series or credit amounts before upgrading.', 1;
                IF EXISTS (
                    SELECT 1 FROM [Invoices] i JOIN [InvoiceNumbers] n ON n.CompanyN = i.CompanyN AND n.N = 4
                    WHERE i.Direction = 1 AND TRY_CONVERT(bigint, i.Number) BETWEEN 1 AND n.LastNumber
                        AND i.Number = CONVERT(nvarchar(64), TRY_CONVERT(bigint, i.Number)))
                    THROW 51124, 'A supplier number may have been allocated internally. Verify its origin before upgrading.', 1;
                IF EXISTS (
                    SELECT 1 FROM [Documents] d JOIN [DocumentNumbers] n ON n.StoreN = d.StoreN
                    WHERE d.DocumentTypeN = 4 AND d.IsSupplierNumber = 0 AND TRY_CONVERT(bigint, d.Number) > n.InNumber)
                    THROW 51125, 'An outgoing supplier return needs manual review before changing the numbering direction.', 1;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "CK_InvoiceTypes_Direction",
                table: "InvoiceTypes");

            migrationBuilder.DropCheckConstraint(
                name: "CK_InvoiceTypes_Series",
                table: "InvoiceTypes");

            migrationBuilder.DropIndex(
                name: "IX_Invoices_CompanyN_InvoiceNumberN_Number",
                table: "Invoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoices_Debit",
                table: "Invoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoices_Number",
                table: "Invoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoices_SalePayment",
                table: "Invoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DocumentTypes_Direction",
                table: "DocumentTypes");

            migrationBuilder.DropIndex(
                name: "IX_Documents_SourceDocumentN_DocumentTypeN",
                table: "Documents");

            migrationBuilder.DropIndex(
                name: "UX_Sale_Order",
                table: "Documents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Documents_Delivery",
                table: "Documents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Documents_Sale",
                table: "Documents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Documents_SalePayment",
                table: "Documents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DocumentItems_Values",
                table: "DocumentItems");

            migrationBuilder.CreateSequence(
                name: "DocumentItemPostingOrder");

            migrationBuilder.AddColumn<bool>(
                name: "IsSupplierNumber",
                table: "Invoices",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "CostPrice",
                table: "DocumentItems",
                type: "decimal(22,6)",
                precision: 22,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "PostingOrder",
                table: "DocumentItems",
                type: "bigint",
                nullable: false,
                defaultValueSql: "NEXT VALUE FOR [DocumentItemPostingOrder]");

            migrationBuilder.AddColumn<decimal>(
                name: "StockValue",
                table: "DocumentItems",
                type: "decimal(22,6)",
                precision: 22,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StoreStockN",
                table: "DocumentItems",
                type: "int",
                nullable: true);

            Batch(migrationBuilder, """
                UPDATE [Documents]
                SET [DocumentTypeN] = CASE [DocumentTypeN] WHEN 3 THEN 1 WHEN 4 THEN 2 WHEN 6 THEN 5 WHEN 10 THEN 9 END,
                    [Direction] = CASE WHEN [DocumentTypeN] = 4 THEN 1 ELSE [Direction] END
                WHERE [DocumentTypeN] IN (3, 4, 6, 10);
                UPDATE [Invoices] SET [InvoiceTypeN] = [InvoiceTypeN] - 6, [IsSupplierNumber] = 1
                WHERE [InvoiceTypeN] IN (7, 8, 9);
                """);

            migrationBuilder.DeleteData(
                table: "DocumentTypes",
                keyColumn: "N",
                keyValue: 3);

            migrationBuilder.DeleteData(
                table: "DocumentTypes",
                keyColumn: "N",
                keyValue: 4);

            migrationBuilder.DeleteData(
                table: "DocumentTypes",
                keyColumn: "N",
                keyValue: 6);

            migrationBuilder.DeleteData(
                table: "DocumentTypes",
                keyColumn: "N",
                keyValue: 10);

            migrationBuilder.DeleteData(
                table: "InvoiceTypes",
                keyColumn: "N",
                keyValue: 7);

            migrationBuilder.DeleteData(
                table: "InvoiceTypes",
                keyColumn: "N",
                keyValue: 8);

            migrationBuilder.DeleteData(
                table: "InvoiceTypes",
                keyColumn: "N",
                keyValue: 9);

            migrationBuilder.DropColumn(
                name: "Direction",
                table: "InvoiceTypes");

            migrationBuilder.DropColumn(
                name: "InvoiceNumberN",
                table: "InvoiceTypes");

            migrationBuilder.DropColumn(
                name: "Direction",
                table: "DocumentTypes");

            migrationBuilder.UpdateData(
                table: "DocumentTypes",
                keyColumn: "N",
                keyValue: 5,
                column: "Name",
                value: "Прехвърляне");

            migrationBuilder.UpdateData(
                table: "DocumentTypes",
                keyColumn: "N",
                keyValue: 9,
                column: "Name",
                value: "Инвентаризация");

            // Keep historical totals and dates intact while changing the sign of issued goods.
            migrationBuilder.Sql("DROP TRIGGER [dbo].[TR_DocumentItems_Totals];");
            Batch(migrationBuilder, """
                UPDATE i SET
                    i.[StoreStockN] = m.[StoreStockN],
                    i.[PostingOrder] = m.[N],
                    i.[Quantity] = m.[Quantity],
                    i.[StockValue] = m.[Value] + m.[Revaluation],
                    i.[CostPrice] = ROUND(ABS(CONVERT(decimal(23,6), m.[Value] + m.[Revaluation])) / ABS(m.[Quantity]), 6)
                FROM [DocumentItems] i JOIN [StockMovements] m ON m.[DocumentItemN] = i.N;

                -- A replacement still prints the same goods. Only the original physically moved them.
                UPDATE i SET i.Quantity = -i.Quantity
                FROM [DocumentItems] i
                WHERE i.[OriginalItemN] IS NOT NULL AND i.IsService = 0 AND i.ValueOnly = 0;

                DECLARE @next bigint = (SELECT ISNULL(MAX([PostingOrder]), 0) + 1 FROM [DocumentItems]);
                DECLARE @restart nvarchar(200) = N'ALTER SEQUENCE [DocumentItemPostingOrder] RESTART WITH ' + CONVERT(nvarchar(30), @next);
                EXEC (@restart);
                """);

            Batch(migrationBuilder, """
                CREATE UNIQUE INDEX [IX_Invoices_CompanyN_InvoiceNumberN_Number]
                ON [Invoices] ([CompanyN], [InvoiceNumberN], [Number]) WHERE [IsSupplierNumber] = 0;
                """);

            Batch(migrationBuilder, """
                CREATE UNIQUE INDEX [IX_Invoices_CompanyN_PartnerN_InvoiceTypeN_Number]
                ON [Invoices] ([CompanyN], [PartnerN], [InvoiceTypeN], [Number]) WHERE [IsSupplierNumber] = 1;
                """);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Invoices_Debit",
                table: "Invoices",
                sql: "[InvoiceTypeN] <> 3 OR [TaxDate] <= [InvoiceDate]");

            Batch(migrationBuilder, """
                ALTER TABLE [Invoices] ADD CONSTRAINT [CK_Invoices_Number] CHECK (LEN(LTRIM([Number])) > 0 AND (([Direction] = 1 AND [InvoiceTypeN] IN (1, 2, 3) AND [InvoiceNumberN] = 4) OR ([Direction] = 2 AND [IsSupplierNumber] = 0 AND ([InvoiceTypeN] IN (5, 6) OR ([InvoiceTypeN] IN (1, 2, 3, 4) AND [InvoiceNumberN] = 1 AND DATALENGTH([Number]) = 20 AND [Number] COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9]%' AND [Number] <> N'0000000000')))));
                """);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Invoices_SalePayment",
                table: "Invoices",
                sql: "[Direction] = 1 OR [InvoiceTypeN] NOT IN (1, 2, 3, 4) OR ([PayType] IS NOT NULL AND NULLIF(LTRIM(RTRIM(REPLACE(REPLACE(REPLACE([PaymentMethod], NCHAR(9), N''), NCHAR(10), N''), NCHAR(13), N''))), N'') IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_Documents_SourceDocumentN_Direction",
                table: "Documents",
                columns: new[] { "SourceDocumentN", "Direction" },
                unique: true,
                filter: "[SourceDocumentN] IS NOT NULL AND [DocumentTypeN] = 5");

            migrationBuilder.CreateIndex(
                name: "UX_Sale_Order",
                table: "Documents",
                column: "OrderN",
                unique: true,
                filter: "[DocumentTypeN] = 1 AND [Direction] = 2 AND [OrderN] IS NOT NULL AND [IsCancelled] = 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Documents_Delivery",
                table: "Documents",
                sql: "[DocumentTypeN] NOT IN (1, 2) OR [Direction] <> 1 OR ([PartnerN] IS NOT NULL AND [OrderN] IS NULL AND [StandaloneInvoiceN] IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Documents_InternalDirection",
                table: "Documents",
                sql: "([DocumentTypeN] NOT IN (7, 11) OR [Direction] = 1) AND ([DocumentTypeN] <> 8 OR [Direction] = 2)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Documents_Sale",
                table: "Documents",
                sql: "([StandaloneInvoiceN] IS NULL AND ([DocumentTypeN] NOT IN (1, 2) OR [Direction] = 1 OR ([Direction] = 2 AND [OrderN] IS NOT NULL AND (([DocumentTypeN] = 1 AND [SourceDocumentN] IS NULL) OR ([DocumentTypeN] = 2 AND [SourceDocumentN] IS NOT NULL))))) OR ([StandaloneInvoiceN] IS NOT NULL AND [DocumentTypeN] = 1 AND [Direction] = 2 AND [OrderN] IS NULL AND [SourceDocumentN] IS NULL AND [PartnerN] IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Documents_SalePayment",
                table: "Documents",
                sql: "[DocumentTypeN] <> 1 OR [Direction] = 1 OR ([PayType] IS NOT NULL AND NULLIF(LTRIM(RTRIM(REPLACE(REPLACE(REPLACE([PaymentMethod], NCHAR(9), N''), NCHAR(10), N''), NCHAR(13), N''))), N'') IS NOT NULL)");

            Batch(migrationBuilder, """
                CREATE UNIQUE INDEX [IX_DocumentItems_StoreStockN_PostingOrder]
                ON [DocumentItems] ([StoreStockN], [PostingOrder]) WHERE [StoreStockN] IS NOT NULL;
                """);

            Batch(migrationBuilder, """
                ALTER TABLE [DocumentItems] ADD CONSTRAINT [CK_DocumentItems_Stock] CHECK (([StockValue] IS NULL AND [StoreStockN] IS NULL AND [CostPrice] IS NULL AND ([IsService] = 1 OR [ValueOnly] = 1 OR [OriginalItemN] IS NOT NULL)) OR ([StockValue] IS NOT NULL AND [StoreStockN] IS NOT NULL AND [CostPrice] IS NOT NULL AND [CostPrice] >= 0 AND [IsService] = 0 AND [ValueOnly] = 0 AND [OriginalItemN] IS NULL AND (([Quantity] < 0 AND [StockValue] <= 0) OR ([Quantity] > 0 AND [StockValue] >= 0))));
                """);

            migrationBuilder.AddCheckConstraint(
                name: "CK_DocumentItems_Values",
                table: "DocumentItems",
                sql: "[Quantity] <> 0 AND [Quantity] > -2147483648 AND [UnitPrice] >= 0 AND [Discount] BETWEEN 0 AND 100 AND [VatRate] IN (0,20)");

            migrationBuilder.AddForeignKey(
                name: "FK_DocumentItems_StoreStocks_StoreStockN",
                table: "DocumentItems",
                column: "StoreStockN",
                principalTable: "StoreStocks",
                principalColumn: "N",
                onDelete: ReferentialAction.Restrict);

            ConfigureTotals(migrationBuilder, signed: true);
            migrationBuilder.RenameTable(name: "StockMovements", newName: "PreviousStockMovements");
            Batch(migrationBuilder, """
                CREATE VIEW [dbo].[StockMovements] AS
                WITH ledger AS (
                    SELECT i.[PostingOrder] AS [N], i.[StoreStockN], i.[N] AS [DocumentItemN], i.[DocumentN],
                        i.[Quantity], i.[StockValue] AS [Value],
                        CONVERT(int, SUM(CONVERT(bigint, i.[Quantity])) OVER (
                            PARTITION BY i.[StoreStockN] ORDER BY i.[PostingOrder] ROWS UNBOUNDED PRECEDING)) AS [QuantityAfter],
                        CONVERT(decimal(22,6), SUM(i.[StockValue]) OVER (
                            PARTITION BY i.[StoreStockN] ORDER BY i.[PostingOrder] ROWS UNBOUNDED PRECEDING)) AS [StockValueAfter]
                    FROM [dbo].[DocumentItems] i
                    WHERE i.[StockValue] IS NOT NULL
                )
                SELECT l.N, l.StoreStockN, l.DocumentItemN, l.Quantity, l.QuantityAfter, l.[Value], l.StockValueAfter,
                    CONVERT(decimal(22,6), ISNULL(l.[Value] + dest.StockValue, 0)) AS [Revaluation]
                FROM ledger l
                LEFT JOIN [dbo].[Documents] mirror ON mirror.SourceDocumentN = l.DocumentN
                    AND mirror.DocumentTypeN = 5 AND mirror.Direction = 1
                LEFT JOIN [dbo].[DocumentItems] dest ON dest.DocumentN = mirror.N AND dest.SourceDocumentItemN = l.DocumentItemN;
                """);

            Batch(migrationBuilder, """
                IF (SELECT COUNT_BIG(*) FROM [StockMovements]) <> (SELECT COUNT_BIG(*) FROM [PreviousStockMovements])
                    OR EXISTS (
                        SELECT N, StoreStockN, DocumentItemN, Quantity, QuantityAfter, [Value] + Revaluation, StockValueAfter, Revaluation
                        FROM [PreviousStockMovements]
                        EXCEPT
                        SELECT N, StoreStockN, DocumentItemN, Quantity, QuantityAfter, [Value], StockValueAfter, Revaluation
                        FROM [StockMovements])
                    THROW 51126, 'The new movement view does not reproduce the original history.', 1;
                IF EXISTS (
                    SELECT s.N, s.Quantity, s.StockValue FROM [StoreStocks] s
                    EXCEPT
                    SELECT s.N, COALESCE(SUM(CONVERT(bigint,i.Quantity)),0), COALESCE(SUM(i.StockValue),0)
                    FROM [StoreStocks] s LEFT JOIN [DocumentItems] i ON i.StoreStockN = s.N
                    GROUP BY s.N)
                    THROW 51127, 'Physical balances or carrying values differ from the ledger.', 1;
                """);

            migrationBuilder.DropTable(name: "PreviousStockMovements");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            Batch(migrationBuilder, """
                IF EXISTS (SELECT 1 FROM [Invoices] WHERE Direction = 1)
                    OR EXISTS (SELECT 1 FROM [Documents] WHERE DocumentTypeN = 2 AND Direction = 1)
                    OR EXISTS (SELECT 1 FROM [Documents] d JOIN [DocumentItems] i ON i.DocumentN = d.N
                               WHERE d.DocumentTypeN = 9 AND d.Direction = 2 AND i.Quantity > 0)
                    THROW 51129, 'Supplier documents or a new inventory cannot be represented by the previous model.', 1;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_DocumentItems_StoreStocks_StoreStockN",
                table: "DocumentItems");

            migrationBuilder.DropIndex(
                name: "IX_Invoices_CompanyN_InvoiceNumberN_Number",
                table: "Invoices");

            migrationBuilder.DropIndex(
                name: "IX_Invoices_CompanyN_PartnerN_InvoiceTypeN_Number",
                table: "Invoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoices_Debit",
                table: "Invoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoices_Number",
                table: "Invoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoices_SalePayment",
                table: "Invoices");

            migrationBuilder.DropIndex(
                name: "IX_Documents_SourceDocumentN_Direction",
                table: "Documents");

            migrationBuilder.DropIndex(
                name: "UX_Sale_Order",
                table: "Documents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Documents_Delivery",
                table: "Documents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Documents_InternalDirection",
                table: "Documents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Documents_Sale",
                table: "Documents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Documents_SalePayment",
                table: "Documents");

            migrationBuilder.DropIndex(
                name: "IX_DocumentItems_StoreStockN_PostingOrder",
                table: "DocumentItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DocumentItems_Stock",
                table: "DocumentItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DocumentItems_Values",
                table: "DocumentItems");

            migrationBuilder.Sql("DROP TRIGGER [dbo].[TR_DocumentItems_Totals];");
            migrationBuilder.Sql("EXEC sp_rename N'dbo.StockMovements', N'MovementsForRollback', N'OBJECT';");
            migrationBuilder.CreateTable(
                name: "StockMovements",
                columns: table => new
                {
                    N = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    DocumentItemN = table.Column<int>(type: "int", nullable: false),
                    StoreStockN = table.Column<int>(type: "int", nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    QuantityAfter = table.Column<int>(type: "int", nullable: false),
                    Revaluation = table.Column<decimal>(type: "decimal(22,6)", precision: 22, scale: 6, nullable: false),
                    StockValueAfter = table.Column<decimal>(type: "decimal(22,6)", precision: 22, scale: 6, nullable: false),
                    Value = table.Column<decimal>(type: "decimal(22,6)", precision: 22, scale: 6, nullable: false)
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

            Batch(migrationBuilder, """
                SET IDENTITY_INSERT [StockMovements] ON;
                INSERT [StockMovements] (N,StoreStockN,DocumentItemN,Quantity,QuantityAfter,[Value],StockValueAfter,Revaluation)
                SELECT N,StoreStockN,DocumentItemN,Quantity,QuantityAfter,[Value]-Revaluation,StockValueAfter,Revaluation
                FROM [MovementsForRollback];
                SET IDENTITY_INSERT [StockMovements] OFF;
                DROP VIEW [dbo].[MovementsForRollback];
                UPDATE [DocumentItems] SET [Quantity] = ABS([Quantity]) WHERE [Quantity] < 0;
                """);

            migrationBuilder.DropColumn(
                name: "IsSupplierNumber",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "CostPrice",
                table: "DocumentItems");

            migrationBuilder.DropColumn(
                name: "PostingOrder",
                table: "DocumentItems");

            migrationBuilder.DropColumn(
                name: "StockValue",
                table: "DocumentItems");

            migrationBuilder.DropColumn(
                name: "StoreStockN",
                table: "DocumentItems");

            migrationBuilder.DropSequence(
                name: "DocumentItemPostingOrder");

            migrationBuilder.AddColumn<int>(
                name: "Direction",
                table: "InvoiceTypes",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "InvoiceNumberN",
                table: "InvoiceTypes",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "Direction",
                table: "DocumentTypes",
                type: "int",
                nullable: false,
                defaultValue: 0);

            Batch(migrationBuilder, """
                UPDATE [DocumentTypes]
                SET [Direction] = CASE WHEN N IN (7,9,11) THEN 1 ELSE 2 END,
                    [Name] = CASE N WHEN 5 THEN N'Прехвърляне от склад' WHEN 9 THEN N'Инвентаризация – излишък' ELSE [Name] END;
                INSERT [DocumentTypes](N,[Direction],[Name]) VALUES
                    (3,1,N'Доставка'),(4,2,N'Връщане към доставчик'),(6,1,N'Прехвърляне в склад'),(10,2,N'Инвентаризация – липса');
                UPDATE [InvoiceTypes] SET [Direction] = 2,
                    [InvoiceNumberN] = CASE N WHEN 5 THEN 2 WHEN 6 THEN 3 ELSE 1 END;
                INSERT [InvoiceTypes](N,[Direction],[InvoiceNumberN],[Name]) VALUES
                    (7,1,4,N'Входяща фактура'),(8,1,4,N'Входящо кредитно известие'),(9,1,4,N'Входящо дебитно известие');
                """);

            Batch(migrationBuilder, """
                UPDATE [Documents] SET DocumentTypeN = CASE
                    WHEN DocumentTypeN = 1 AND Direction = 1 THEN 3
                    WHEN DocumentTypeN = 5 AND Direction = 1 THEN 6
                    WHEN DocumentTypeN = 9 AND Direction = 2 THEN 10 END
                WHERE (DocumentTypeN IN (1,5) AND Direction = 1) OR (DocumentTypeN = 9 AND Direction = 2);
                """);

            Batch(migrationBuilder, """
                ALTER TABLE [InvoiceTypes] ADD CONSTRAINT [CK_InvoiceTypes_Direction] CHECK ([Direction] IN (1, 2));
                """);

            Batch(migrationBuilder, """
                ALTER TABLE [InvoiceTypes] ADD CONSTRAINT [CK_InvoiceTypes_Series] CHECK ([InvoiceNumberN] > 0);
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_CompanyN_InvoiceNumberN_Number",
                table: "Invoices",
                columns: new[] { "CompanyN", "InvoiceNumberN", "Number" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Invoices_Debit",
                table: "Invoices",
                sql: "[InvoiceTypeN] <> 3 OR ([Direction] = 2 AND [InvoiceNumberN] = 1 AND [TaxDate] <= [InvoiceDate] AND DATALENGTH([Number]) = 20 AND [Number] COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9]%' AND [Number] <> N'0000000000' AND ([PayType] IS NOT NULL AND NULLIF(LTRIM(RTRIM(REPLACE(REPLACE(REPLACE([PaymentMethod], NCHAR(9), N''), NCHAR(10), N''), NCHAR(13), N''))), N'') IS NOT NULL))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Invoices_Number",
                table: "Invoices",
                sql: "LEN(LTRIM([Number])) > 0 AND [Direction] IN (1, 2) AND ([InvoiceTypeN] NOT IN (1, 2, 4) OR ([Direction] = 2 AND [InvoiceNumberN] = 1 AND DATALENGTH([Number]) = 20 AND [Number] COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9]%' AND [Number] <> N'0000000000'))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Invoices_SalePayment",
                table: "Invoices",
                sql: "[InvoiceTypeN] NOT IN (1, 2, 4) OR ([PayType] IS NOT NULL AND NULLIF(LTRIM(RTRIM(REPLACE(REPLACE(REPLACE([PaymentMethod], NCHAR(9), N''), NCHAR(10), N''), NCHAR(13), N''))), N'') IS NOT NULL)");

            Batch(migrationBuilder, """
                ALTER TABLE [DocumentTypes] ADD CONSTRAINT [CK_DocumentTypes_Direction] CHECK ([Direction] IN (1, 2));
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Documents_SourceDocumentN_DocumentTypeN",
                table: "Documents",
                columns: new[] { "SourceDocumentN", "DocumentTypeN" },
                unique: true,
                filter: "[SourceDocumentN] IS NOT NULL AND [DocumentTypeN] IN (5, 6)");

            migrationBuilder.CreateIndex(
                name: "UX_Sale_Order",
                table: "Documents",
                column: "OrderN",
                unique: true,
                filter: "[DocumentTypeN] = 1 AND [OrderN] IS NOT NULL AND [IsCancelled] = 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Documents_Delivery",
                table: "Documents",
                sql: "[DocumentTypeN] <> 3 OR [PartnerN] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Documents_Sale",
                table: "Documents",
                sql: "([StandaloneInvoiceN] IS NULL AND ([DocumentTypeN] NOT IN (1, 2) OR ([Direction] = 2 AND [OrderN] IS NOT NULL AND (([DocumentTypeN] = 1 AND [SourceDocumentN] IS NULL) OR ([DocumentTypeN] = 2 AND [SourceDocumentN] IS NOT NULL))))) OR ([StandaloneInvoiceN] IS NOT NULL AND [DocumentTypeN] = 1 AND [Direction] = 2 AND [OrderN] IS NULL AND [SourceDocumentN] IS NULL AND [PartnerN] IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Documents_SalePayment",
                table: "Documents",
                sql: "[DocumentTypeN] <> 1 OR ([PayType] IS NOT NULL AND NULLIF(LTRIM(RTRIM(REPLACE(REPLACE(REPLACE([PaymentMethod], NCHAR(9), N''), NCHAR(10), N''), NCHAR(13), N''))), N'') IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DocumentItems_Values",
                table: "DocumentItems",
                sql: "[Quantity] > 0 AND [UnitPrice] >= 0 AND [Discount] BETWEEN 0 AND 100 AND [VatRate] IN (0,20)");

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_DocumentItemN",
                table: "StockMovements",
                column: "DocumentItemN",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_StoreStockN_N",
                table: "StockMovements",
                columns: new[] { "StoreStockN", "N" });
            ConfigureTotals(migrationBuilder, signed: false);
        }

        // Compile after the preceding DDL, also when the idempotent script batches operations.
        private static void Batch(MigrationBuilder migrationBuilder, string sql) =>
            migrationBuilder.Sql("EXEC(N'" + sql.Replace("'", "''") + "');");

        private static void ConfigureTotals(MigrationBuilder migrationBuilder, bool signed)
        {
            var guard = signed ? """
                IF EXISTS (
                    SELECT 1 FROM inserted i
                    JOIN [Documents] d ON d.N = i.DocumentN
                    LEFT JOIN [StoreStocks] s ON s.N = i.StoreStockN
                    WHERE i.StockValue IS NOT NULL AND
                       (s.StoreN <> d.StoreN OR s.ProductN <> i.ProductN OR ISNULL(s.VariantN,-1) <> ISNULL(i.VariantN,-1)
                        OR (d.DocumentTypeN IN (1,5,7,8,11) AND SIGN(i.Quantity) <> CASE d.Direction WHEN 1 THEN 1 ELSE -1 END)
                        OR (d.DocumentTypeN = 2 AND SIGN(i.Quantity) <> CASE d.Direction WHEN 1 THEN -1 ELSE 1 END)))
                    THROW 51128, 'Stock item, store or sign does not match its document.', 1;
                """ : "";
            var units = signed ? "ABS(i.[Quantity])" : "i.[Quantity]";
            var outgoing = signed ? "h.[Direction] = 2 AND " : "";
            var original = $"i.[UnitPrice] * {units} * (100.00 - i.[Discount])";
            var price = $"CASE WHEN {outgoing}h.[DocumentTypeN] = 1 THEN ROUND(i.[UnitPrice] * (100.00 - i.[Discount]), 0) * {units} " +
                        $"WHEN {outgoing}h.[DocumentTypeN] = 2 THEN ROUND({original}, 0) ELSE {original} END";
            Batch(migrationBuilder, $$"""
                CREATE OR ALTER TRIGGER [TR_DocumentItems_Totals] ON [DocumentItems]
                AFTER INSERT, UPDATE, DELETE AS
                BEGIN
                    SET NOCOUNT ON;
                    {{guard}}
                    WITH affected AS (
                        SELECT [DocumentN] FROM inserted UNION SELECT [DocumentN] FROM deleted
                    ), amounts AS (
                        SELECT a.[DocumentN],
                            CONVERT(decimal(30,8), COALESCE(SUM(l.cents *
                                CASE WHEN i.[VatRate] = 20 AND i.[UnitPriceIncludesVat] = 1 THEN 5 ELSE 6 END), 0)) AS net6,
                            CONVERT(decimal(30,8), COALESCE(SUM(l.cents *
                                CASE WHEN i.[VatRate] = 20 AND i.[UnitPriceIncludesVat] = 0 THEN 6 ELSE 5 END), 0)) AS gross5
                        FROM affected a
                        JOIN [Documents] h ON h.[N] = a.[DocumentN]
                        LEFT JOIN [DocumentItems] i ON i.[DocumentN] = a.[DocumentN]
                        CROSS APPLY (VALUES (CONVERT(decimal(26,8), {{price}}))) l(cents)
                        GROUP BY a.[DocumentN]
                    ), totals AS (
                        SELECT [DocumentN],
                            CONVERT(decimal(19,2), (net6 + 3 - (net6 + 3) % 6) / 600) AS net,
                            CONVERT(decimal(19,2), (gross5 + 2.5 - (gross5 + 2.5) % 5) / 500) AS gross
                        FROM amounts
                    )
                    UPDATE d SET [NetAmount] = t.net, [VatAmount] = t.gross - t.net, [TotalAmount] = t.gross
                    FROM [Documents] d JOIN totals t ON d.[N] = t.[DocumentN];
                END;
                """);
        }
    }
}
