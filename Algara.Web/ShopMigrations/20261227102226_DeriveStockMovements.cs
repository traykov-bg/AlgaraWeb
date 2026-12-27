using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class DeriveStockMovements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // A movement now takes its identity from the line. Never reorder an existing
            // stock history or silently attach it to a different position during the upgrade.
            Batch(migrationBuilder, $$"""
                IF EXISTS (
                    SELECT 1 FROM (
                        SELECT i.N, LAG(i.N) OVER (PARTITION BY i.StoreStockN ORDER BY i.PostingOrder) AS PreviousN
                        FROM dbo.DocumentItems i WHERE i.StockValue IS NOT NULL
                    ) ordered WHERE PreviousN >= N)
                    THROW 51130, 'Document line order would change a stock history. Review it before upgrading.', 1;
                IF EXISTS (
                    SELECT 1 FROM dbo.DocumentItems i JOIN dbo.Documents d ON d.N=i.DocumentN
                    WHERE i.StockValue IS NOT NULL AND NOT EXISTS (
                        SELECT 1 FROM dbo.StoreStocks s WHERE s.N=i.StoreStockN AND {{Position}}))
                    THROW 51131, 'The stored position differs from the warehouse, product or variant.', 1;
                """);

            // Compare all values, including the running balances, before removing the old keys.
            migrationBuilder.Sql("""
                SELECT DocumentItemN, StoreStockN, Quantity, QuantityAfter, [Value], StockValueAfter, Revaluation
                INTO #PreviousLedger FROM dbo.StockMovements;
                """);
            ConfigureView(migrationBuilder, derived: true);
            Batch(migrationBuilder, """
                IF (SELECT COUNT_BIG(*) FROM #PreviousLedger) <> (SELECT COUNT_BIG(*) FROM dbo.StockMovements)
                   OR EXISTS (SELECT * FROM #PreviousLedger EXCEPT
                              SELECT DocumentItemN, StoreStockN, Quantity, QuantityAfter, [Value], StockValueAfter, Revaluation
                              FROM dbo.StockMovements)
                    THROW 51132, 'The derived movement view differs from the previous history.', 1;
                DROP TABLE #PreviousLedger;
                """);
            ConfigureTotals(migrationBuilder, derived: true);
            Batch(migrationBuilder, $$"""
                CREATE OR ALTER TRIGGER [dbo].[TR_StoreStocks_Position] ON [dbo].[StoreStocks]
                AFTER UPDATE, DELETE AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (
                        SELECT 1 FROM deleted s
                        WHERE NOT EXISTS (SELECT 1 FROM inserted n WHERE n.N=s.N AND n.StoreN=s.StoreN
                            AND n.ProductN=s.ProductN AND (n.VariantN=s.VariantN OR (n.VariantN IS NULL AND s.VariantN IS NULL)))
                        AND EXISTS (SELECT 1 FROM dbo.DocumentItems i WITH (HOLDLOCK)
                            JOIN dbo.Documents d ON d.N=i.DocumentN WHERE i.StockValue IS NOT NULL AND {{Position}}))
                        THROW 51133, 'A stock position with movement history cannot be removed or reassigned.', 1;
                END;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_DocumentItems_StoreStocks_StoreStockN",
                table: "DocumentItems");

            migrationBuilder.DropIndex(
                name: "IX_DocumentItems_StoreStockN_PostingOrder",
                table: "DocumentItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DocumentItems_Stock",
                table: "DocumentItems");

            migrationBuilder.DropColumn(
                name: "PostingOrder",
                table: "DocumentItems");

            migrationBuilder.DropColumn(
                name: "StoreStockN",
                table: "DocumentItems");

            migrationBuilder.DropSequence(
                name: "DocumentItemPostingOrder");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DocumentItems_Stock",
                table: "DocumentItems",
                sql: "([StockValue] IS NULL AND [CostPrice] IS NULL AND ([IsService] = 1 OR [ValueOnly] = 1 OR [OriginalItemN] IS NOT NULL)) OR ([StockValue] IS NOT NULL AND [CostPrice] IS NOT NULL AND [CostPrice] >= 0 AND [IsService] = 0 AND [ValueOnly] = 0 AND [OriginalItemN] IS NULL AND (([Quantity] < 0 AND [StockValue] <= 0) OR ([Quantity] > 0 AND [StockValue] >= 0)))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_DocumentItems_Stock",
                table: "DocumentItems");

            migrationBuilder.CreateSequence(
                name: "DocumentItemPostingOrder");

            migrationBuilder.AddColumn<long>(
                name: "PostingOrder",
                table: "DocumentItems",
                type: "bigint",
                nullable: false,
                defaultValueSql: "NEXT VALUE FOR [DocumentItemPostingOrder]");

            migrationBuilder.AddColumn<int>(
                name: "StoreStockN",
                table: "DocumentItems",
                type: "int",
                nullable: true);

            migrationBuilder.Sql("DROP TRIGGER [dbo].[TR_DocumentItems_Totals]; DROP TRIGGER [dbo].[TR_StoreStocks_Position];");
            Batch(migrationBuilder, $$"""
                UPDATE i SET PostingOrder=CONVERT(bigint,i.N), StoreStockN=s.N
                FROM dbo.DocumentItems i JOIN dbo.Documents d ON d.N=i.DocumentN
                LEFT JOIN dbo.StoreStocks s ON i.StockValue IS NOT NULL AND {{Position}};
                DECLARE @next bigint = (SELECT ISNULL(MAX(PostingOrder),0)+1 FROM dbo.DocumentItems);
                DECLARE @restart nvarchar(200)=N'ALTER SEQUENCE [dbo].[DocumentItemPostingOrder] RESTART WITH '+CONVERT(nvarchar(30),@next);
                EXEC (@restart);
                CREATE UNIQUE INDEX [IX_DocumentItems_StoreStockN_PostingOrder] ON dbo.DocumentItems(StoreStockN,PostingOrder)
                    WHERE StoreStockN IS NOT NULL;
                ALTER TABLE dbo.DocumentItems ADD CONSTRAINT [CK_DocumentItems_Stock] CHECK (([StockValue] IS NULL AND [StoreStockN] IS NULL AND [CostPrice] IS NULL AND ([IsService] = 1 OR [ValueOnly] = 1 OR [OriginalItemN] IS NOT NULL)) OR ([StockValue] IS NOT NULL AND [StoreStockN] IS NOT NULL AND [CostPrice] IS NOT NULL AND [CostPrice] >= 0 AND [IsService] = 0 AND [ValueOnly] = 0 AND [OriginalItemN] IS NULL AND (([Quantity] < 0 AND [StockValue] <= 0) OR ([Quantity] > 0 AND [StockValue] >= 0))));
                ALTER TABLE dbo.DocumentItems ADD CONSTRAINT [FK_DocumentItems_StoreStocks_StoreStockN]
                    FOREIGN KEY (StoreStockN) REFERENCES dbo.StoreStocks(N);
                """);
            ConfigureTotals(migrationBuilder, derived: false);
            ConfigureView(migrationBuilder, derived: false);
        }

        // SQL Server must compile view and trigger definitions after the schema changes,
        // including when EF generates a single idempotent batch.
        private static void Batch(MigrationBuilder migrationBuilder, string sql) =>
            migrationBuilder.Sql("EXEC(N'" + sql.Replace("'", "''") + "');");

        private const string Position = """
            s.StoreN = d.StoreN AND s.ProductN = i.ProductN
            AND (s.VariantN = i.VariantN OR (s.VariantN IS NULL AND i.VariantN IS NULL))
            """;

        private static void ConfigureView(MigrationBuilder migrationBuilder, bool derived)
        {
            var key = derived ? "CONVERT(bigint, i.N)" : "i.PostingOrder";
            var stock = derived ? "s.N" : "i.StoreStockN";
            var join = derived ? $"""
                JOIN [dbo].[Documents] d ON d.N = i.DocumentN
                JOIN [dbo].[StoreStocks] s ON {Position}
                """ : "";
            Batch(migrationBuilder, $$"""
                CREATE OR ALTER VIEW [dbo].[StockMovements] AS
                WITH ledger AS (
                    SELECT {{key}} AS [N], {{stock}} AS [StoreStockN], i.N AS [DocumentItemN], i.DocumentN,
                        i.Quantity, i.StockValue AS [Value],
                        CONVERT(int, SUM(CONVERT(bigint, i.Quantity)) OVER (
                            PARTITION BY {{stock}} ORDER BY {{key}} ROWS UNBOUNDED PRECEDING)) AS QuantityAfter,
                        CONVERT(decimal(22,6), SUM(i.StockValue) OVER (
                            PARTITION BY {{stock}} ORDER BY {{key}} ROWS UNBOUNDED PRECEDING)) AS StockValueAfter
                    FROM [dbo].[DocumentItems] i
                    {{join}}
                    WHERE i.StockValue IS NOT NULL
                )
                SELECT l.N, l.StoreStockN, l.DocumentItemN, l.Quantity, l.QuantityAfter, l.[Value], l.StockValueAfter,
                    CONVERT(decimal(22,6), ISNULL(l.[Value] + dest.StockValue, 0)) AS [Revaluation]
                FROM ledger l
                LEFT JOIN [dbo].[Documents] mirror ON mirror.SourceDocumentN = l.DocumentN
                    AND mirror.DocumentTypeN = 5 AND mirror.Direction = 1
                LEFT JOIN [dbo].[DocumentItems] dest ON dest.DocumentN = mirror.N AND dest.SourceDocumentItemN = l.DocumentItemN;
                """);
        }

        private static void ConfigureTotals(MigrationBuilder migrationBuilder, bool derived)
        {
            // Moved or removed rows must not clear the original header's historical totals.
            var active = derived ? "WHERE d.IsCancelled = 0" : "";
            var position = derived ? Position : "s.N = i.StoreStockN AND " + Position;
            Batch(migrationBuilder, $$"""
                CREATE OR ALTER TRIGGER [dbo].[TR_DocumentItems_Totals] ON [dbo].[DocumentItems]
                AFTER INSERT, UPDATE, DELETE AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (
                        SELECT 1 FROM inserted i
                        JOIN [dbo].[Documents] d ON d.N = i.DocumentN
                        WHERE i.StockValue IS NOT NULL AND
                            (NOT EXISTS (SELECT 1 FROM [dbo].[StoreStocks] s WITH (HOLDLOCK) WHERE {{position}})
                             OR (d.DocumentTypeN IN (1,5,7,8,11) AND SIGN(i.Quantity) <> CASE d.Direction WHEN 1 THEN 1 ELSE -1 END)
                             OR (d.DocumentTypeN = 2 AND SIGN(i.Quantity) <> CASE d.Direction WHEN 1 THEN -1 ELSE 1 END)))
                        THROW 51128, 'Stock item, store or sign does not match its document.', 1;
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
                        CROSS APPLY (VALUES (CONVERT(decimal(26,8), CASE
                            WHEN h.[Direction] = 2 AND h.[DocumentTypeN] = 1 THEN
                                ROUND(i.[UnitPrice] * (100.00 - i.[Discount]), 0) * ABS(i.[Quantity])
                            WHEN h.[Direction] = 2 AND h.[DocumentTypeN] = 2 THEN
                                ROUND(i.[UnitPrice] * ABS(i.[Quantity]) * (100.00 - i.[Discount]), 0)
                            ELSE i.[UnitPrice] * ABS(i.[Quantity]) * (100.00 - i.[Discount]) END))) l(cents)
                        GROUP BY a.[DocumentN]
                    ), totals AS (
                        SELECT [DocumentN],
                            CONVERT(decimal(19,2), (net6 + 3 - (net6 + 3) % 6) / 600) AS net,
                            CONVERT(decimal(19,2), (gross5 + 2.5 - (gross5 + 2.5) % 5) / 500) AS gross
                        FROM amounts
                    )
                    UPDATE d SET [NetAmount] = t.net, [VatAmount] = t.gross - t.net, [TotalAmount] = t.gross
                    FROM [Documents] d JOIN totals t ON d.[N] = t.[DocumentN] {{active}};
                END;
                """);
        }
    }
}
