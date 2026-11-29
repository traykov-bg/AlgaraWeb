using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class UseOrderItemTotals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<decimal>(
                name: "TotalAmount",
                table: "Orders",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m,
                oldClrType: typeof(decimal),
                oldType: "decimal(18,2)");

            migrationBuilder.AlterColumn<decimal>(
                name: "DeliveryAmount",
                table: "Orders",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m,
                oldClrType: typeof(decimal),
                oldType: "decimal(18,2)");

            migrationBuilder.AddColumn<bool>(
                name: "DepositRecheckRequired",
                table: "Orders",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsService",
                table: "OrderItems",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ServiceRole",
                table: "OrderItems",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.Sql("""
                EXEC(N'IF EXISTS (SELECT 1 FROM [Orders] WHERE [ServicesJson] IS NOT NULL AND
                    (ISJSON([ServicesJson]) <> 1 OR LEFT(LTRIM([ServicesJson]),1) <> N''[''))
                    THROW 51020, ''Invalid order service JSON. Correct it before converting order lines.'', 1;
                
                IF EXISTS (SELECT 1 FROM [Orders] o CROSS APPLY OPENJSON(o.[ServicesJson]) j
                    WHERE JSON_VALUE(j.[value], ''$.Name'') IS NULL
                       OR LEN(LTRIM(RTRIM(JSON_VALUE(j.[value], ''$.Name'')))) = 0
                       OR LEN(JSON_VALUE(j.[value], ''$.Name'')) > 300
                       OR TRY_CONVERT(decimal(18,2), JSON_VALUE(j.[value], ''$.Amount'')) IS NULL
                       OR TRY_CONVERT(decimal(18,2), JSON_VALUE(j.[value], ''$.Amount'')) < 0
                       OR TRY_CONVERT(decimal(28,8), JSON_VALUE(j.[value], ''$.Amount'')) <> TRY_CONVERT(decimal(18,2), JSON_VALUE(j.[value], ''$.Amount'')))
                    THROW 51020, ''Invalid order service name or amount. Correct it before converting order lines.'', 1;
                
                DECLARE @additional int = (SELECT r.[ProductN] FROM [ServiceProductRegisters] r JOIN [Products] p ON p.[N]=r.[ProductN]
                    WHERE r.[Register]=N''Stoka.DrugaUsluga'' AND p.[IsService]=1 AND p.[IsActive]=1);
                DECLARE @delivery int = (SELECT r.[ProductN] FROM [ServiceProductRegisters] r JOIN [Products] p ON p.[N]=r.[ProductN]
                    WHERE r.[Register]=N''Stoka.Dostavka'' AND p.[IsService]=1 AND p.[IsActive]=1);
                IF @additional IS NULL AND EXISTS (SELECT 1 FROM [Orders] o CROSS APPLY OPENJSON(o.[ServicesJson]) j)
                    THROW 51020, ''Configure Stoka.DrugaUsluga before converting existing order services.'', 1;
                IF @delivery IS NULL AND EXISTS (SELECT 1 FROM [Orders] WHERE [DeliveryAmount] <> 0 OR
                    TRY_CONVERT(int, JSON_VALUE(CASE WHEN ISJSON([DeliverySnapshot])=1 THEN [DeliverySnapshot] ELSE N''{}'' END, ''$.Method'')) BETWEEN 1 AND 5)
                    THROW 51020, ''Configure Stoka.Dostavka before converting existing order delivery.'', 1;
                
                INSERT INTO [OrderItems] ([OrderN],[ProductN],[Quantity],[ProductName],[Sku],[UnitPrice],[IsService],[ServiceRole],
                    [ReservedQuantity],[DeductedQuantity],[IndividualManufacture],[ReadyQuantity],[RequiresManufacturing],[CatalogUnitPrice])
                SELECT o.[N], @additional, 1, JSON_VALUE(j.[value],''$.Name''), p.[Sku], CONVERT(decimal(18,2),JSON_VALUE(j.[value],''$.Amount'')),
                    1,N''Stoka.DrugaUsluga'',0,0,0,0,0,p.[Price]
                FROM [Orders] o CROSS APPLY OPENJSON(o.[ServicesJson]) j JOIN [Products] p ON p.[N]=@additional;
                
                INSERT INTO [OrderItems] ([OrderN],[ProductN],[Quantity],[ProductName],[Sku],[UnitPrice],[IsService],[ServiceRole],
                    [ReservedQuantity],[DeductedQuantity],[IndividualManufacture],[ReadyQuantity],[RequiresManufacturing],[CatalogUnitPrice])
                SELECT o.[N], @delivery,1,p.[Name],p.[Sku],o.[DeliveryAmount],1,N''Stoka.Dostavka'',0,0,0,0,0,p.[Price]
                FROM [Orders] o JOIN [Products] p ON p.[N]=@delivery
                WHERE o.[DeliveryAmount] <> 0 OR TRY_CONVERT(int, JSON_VALUE(CASE WHEN ISJSON(o.[DeliverySnapshot])=1 THEN o.[DeliverySnapshot] ELSE N''{}'' END,''$.Method'')) BETWEEN 1 AND 5;
                
                UPDATE o SET [TotalAmount]=COALESCE(t.Total,0),[DeliveryAmount]=COALESCE(t.Delivery,0)
                FROM [Orders] o CROSS APPLY (SELECT SUM(CONVERT(decimal(18,2),i.[Quantity])*i.[UnitPrice]) Total,
                    SUM(CASE WHEN i.[IsService]=1 AND i.[ServiceRole]=N''Stoka.Dostavka'' THEN i.[Quantity]*i.[UnitPrice] ELSE 0 END) Delivery
                    FROM [OrderItems] i WHERE i.[OrderN]=o.[N]) t;');
                """);

            migrationBuilder.CreateTable(
                name: "OrderRevisions",
                columns: table => new
                {
                    N = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    OrderN = table.Column<int>(type: "int", nullable: false),
                    BeforeJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    AfterJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    ActorId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    AgreedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    BeforeTotal = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    AfterTotal = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderRevisions", x => x.N);
                    table.ForeignKey(
                        name: "FK_OrderRevisions_Orders_OrderN",
                        column: x => x.OrderN,
                        principalTable: "Orders",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.Sql("EXEC(N'CREATE UNIQUE INDEX [IX_OrderItems_OrderN_ServiceRole] ON [OrderItems] ([OrderN], [ServiceRole]) WHERE [IsService] = 1 AND [ServiceRole] = N''Stoka.Dostavka'';');");

            migrationBuilder.AddCheckConstraint(
                name: "CK_OrderItems_Amount",
                table: "OrderItems",
                sql: "[Quantity] > 0 AND [UnitPrice] >= 0");

            migrationBuilder.Sql("EXEC(N'ALTER TABLE [OrderItems] ADD CONSTRAINT [CK_OrderItems_Service] CHECK (([IsService] = 0 AND [ServiceRole] IS NULL) OR ([IsService] = 1 AND [ServiceRole] IS NOT NULL AND [ServiceRole] IN (N''Stoka.Dostavka'',N''Stoka.Montaj'',N''Stoka.DrugaUsluga'') AND [Quantity] = 1 AND [VariantN] IS NULL AND [ReservedQuantity] = 0 AND [DeductedQuantity] = 0 AND [ReadyQuantity] = 0 AND [IndividualManufacture] = 0 AND [RequiresManufacturing] = 0))');");

            migrationBuilder.Sql("""
                EXEC(N'CREATE OR ALTER TRIGGER [TR_OrderItems_OrderTotals] ON [OrderItems]
                AFTER INSERT, UPDATE, DELETE
                AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM inserted i JOIN [Products] p ON p.[N]=i.[ProductN] WHERE i.[IsService]<>p.[IsService])
                        THROW 51021, ''Order item service type must match its product.'', 1;
                
                    DECLARE @affected TABLE ([N] int PRIMARY KEY);
                    INSERT INTO @affected SELECT [OrderN] FROM inserted UNION SELECT [OrderN] FROM deleted;
                    -- Lock parents before reading their aggregate, including when rows move between orders.
                    DECLARE @locked int;
                    SELECT @locked=o.[N] FROM [Orders] o WITH (UPDLOCK,HOLDLOCK) JOIN @affected a ON a.[N]=o.[N] ORDER BY o.[N];
                    UPDATE o SET [TotalAmount]=COALESCE(t.Total,0),[DeliveryAmount]=COALESCE(t.Delivery,0)
                    FROM [Orders] o JOIN @affected a ON a.[N]=o.[N]
                    CROSS APPLY (SELECT SUM(CONVERT(decimal(18,2),i.[Quantity])*i.[UnitPrice]) Total,
                        SUM(CASE WHEN i.[IsService]=1 AND i.[ServiceRole]=N''Stoka.Dostavka'' THEN i.[Quantity]*i.[UnitPrice] ELSE 0 END) Delivery
                        FROM [OrderItems] i WHERE i.[OrderN]=o.[N]) t;
                END;');
                """);
            migrationBuilder.DropColumn(name: "ServicesJson", table: "Orders");

            migrationBuilder.CreateIndex(
                name: "IX_OrderRevisions_OrderN_N",
                table: "OrderRevisions",
                columns: new[] { "OrderN", "N" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("IF EXISTS (SELECT 1 FROM [Orders]) THROW 51020, 'Order line conversion cannot be reverted while orders exist.', 1;");
            migrationBuilder.Sql("DROP TRIGGER [TR_OrderItems_OrderTotals];");
            migrationBuilder.DropTable(
                name: "OrderRevisions");

            migrationBuilder.DropIndex(
                name: "IX_OrderItems_OrderN_ServiceRole",
                table: "OrderItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_OrderItems_Amount",
                table: "OrderItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_OrderItems_Service",
                table: "OrderItems");

            migrationBuilder.DropColumn(
                name: "DepositRecheckRequired",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "IsService",
                table: "OrderItems");

            migrationBuilder.DropColumn(
                name: "ServiceRole",
                table: "OrderItems");

            migrationBuilder.AlterColumn<decimal>(
                name: "TotalAmount",
                table: "Orders",
                type: "decimal(18,2)",
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "decimal(18,2)",
                oldDefaultValue: 0m);

            migrationBuilder.AlterColumn<decimal>(
                name: "DeliveryAmount",
                table: "Orders",
                type: "decimal(18,2)",
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "decimal(18,2)",
                oldDefaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "ServicesJson",
                table: "Orders",
                type: "nvarchar(max)",
                nullable: true);

        }
    }
}
