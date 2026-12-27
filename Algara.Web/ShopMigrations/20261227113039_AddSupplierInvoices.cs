using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddSupplierInvoices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_InvoiceItems_SingleLine",
                table: "InvoiceItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_InvoiceItems_Source",
                table: "InvoiceItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_InvoiceItems_Values",
                table: "InvoiceItems");

            migrationBuilder.AlterColumn<int>(
                name: "DocumentN",
                table: "SupplierPayments",
                type: "int",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "int");

            migrationBuilder.AddColumn<int>(
                name: "InvoiceN",
                table: "SupplierPayments",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SupplierInvoiceN",
                table: "InvoiceItems",
                type: "int",
                nullable: true);

            // SQL Server compiles the entire EF script as one batch. Defer references to
            // the new columns until the preceding ALTER TABLE statements have run.
            migrationBuilder.Sql("""
                EXEC(N'ALTER TABLE [SupplierPayments] ADD [InvoiceIsExpense] AS CASE WHEN [InvoiceN] IS NOT NULL THEN CONVERT(bit, 1) END PERSISTED;');
                """);

            migrationBuilder.CreateTable(
                name: "SupplierInvoiceDetails",
                columns: table => new
                {
                    InvoiceN = table.Column<int>(type: "int", nullable: false),
                    IsExpense = table.Column<bool>(type: "bit", nullable: false),
                    SourceInvoiceN = table.Column<int>(type: "int", nullable: true),
                    Reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    FileName = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true),
                    Contents = table.Column<byte[]>(type: "varbinary(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupplierInvoiceDetails", x => x.InvoiceN);
                    table.UniqueConstraint("AK_SupplierInvoiceDetails_InvoiceN_IsExpense", x => new { x.InvoiceN, x.IsExpense });
                    table.CheckConstraint("CK_SupplierInvoiceDetails_File", "([Contents] IS NULL AND [FileName] IS NULL) OR ([Contents] IS NOT NULL AND [FileName] IS NOT NULL AND DATALENGTH([Contents]) BETWEEN 1 AND 5242880 AND LEN(LTRIM([FileName])) > 0)");
                    table.CheckConstraint("CK_SupplierInvoiceDetails_Source", "([SourceInvoiceN] IS NULL AND [Reason] IS NULL) OR ([SourceInvoiceN] IS NOT NULL AND [SourceInvoiceN] <> [InvoiceN] AND [IsExpense] = 0 AND [Reason] IS NOT NULL AND LEN(LTRIM([Reason])) > 0)");
                    table.ForeignKey(
                        name: "FK_SupplierInvoiceDetails_Invoices_InvoiceN",
                        column: x => x.InvoiceN,
                        principalTable: "Invoices",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SupplierInvoiceDetails_Invoices_SourceInvoiceN",
                        column: x => x.SourceInvoiceN,
                        principalTable: "Invoices",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.Sql("""
                EXEC(N'CREATE INDEX [IX_SupplierPayments_InvoiceN_InvoiceIsExpense] ON [SupplierPayments] ([InvoiceN], [InvoiceIsExpense]);');
                EXEC(N'ALTER TABLE [SupplierPayments] ADD CONSTRAINT [CK_SupplierPayments_Source] CHECK (([DocumentN] IS NULL AND [InvoiceN] IS NOT NULL) OR ([DocumentN] IS NOT NULL AND [InvoiceN] IS NULL));');
                EXEC(N'CREATE INDEX [IX_InvoiceItems_SupplierInvoiceN] ON [InvoiceItems] ([SupplierInvoiceN]);');
                EXEC(N'CREATE UNIQUE INDEX [UX_InvoiceItems_SingleLine] ON [InvoiceItems] ([InvoiceN]) WHERE [LineType] IN (2, 4) AND [SupplierInvoiceN] IS NULL;');
                EXEC(N'ALTER TABLE [InvoiceItems] ADD CONSTRAINT [CK_InvoiceItems_Source] CHECK (([SupplierInvoiceN] IS NULL AND (([LineType] = 1 AND [SourceInvoiceItemN] IS NULL AND (([ProformaN] IS NULL AND [StandaloneInvoiceN] IS NULL AND [GrossUnitPrice] IS NULL AND [DocumentItemN] IS NOT NULL AND [ProductN] IS NOT NULL) OR ((([ProformaN] IS NULL AND [StandaloneInvoiceN] IS NOT NULL AND [StandaloneInvoiceN] = [InvoiceN]) OR ([StandaloneInvoiceN] IS NULL AND [ProformaN] IS NOT NULL AND [ProformaN] = [InvoiceN])) AND [DocumentItemN] IS NULL AND [ReceiptDocumentN] IS NULL AND [GrossUnitPrice] IS NOT NULL AND [GrossUnitPrice] >= 0 AND ([ProductN] IS NOT NULL OR ([IsService] = 1 AND [VariantN] IS NULL))))) OR ([DocumentItemN] IS NULL AND [GrossUnitPrice] IS NULL AND [ProformaN] IS NULL AND [StandaloneInvoiceN] IS NULL AND ([ReceiptDocumentN] IS NULL OR [LineType] = 3) AND (([LineType] IN (2,6) AND [SourceInvoiceItemN] IS NULL AND [IsService] = 1 AND [Quantity] = 1) OR ([LineType] IN (3,4,5) AND [SourceInvoiceItemN] IS NOT NULL AND [SourceInvoiceItemN] <> [N]))))) OR ([SupplierInvoiceN] IS NOT NULL AND [SupplierInvoiceN] = [InvoiceN] AND [ReceiptDocumentN] IS NULL AND [StandaloneInvoiceN] IS NULL AND [ProformaN] IS NULL AND [GrossUnitPrice] IS NULL AND [IsCancelled] = 0 AND (([IsService] = 1 AND [ProductN] IS NULL AND [VariantN] IS NULL AND [Quantity] = 1) OR ([IsService] = 0 AND [ProductN] IS NOT NULL)) AND (([LineType] = 1 AND [SourceInvoiceItemN] IS NULL AND (([IsService] = 1 AND [DocumentItemN] IS NULL) OR ([IsService] = 0 AND [DocumentItemN] IS NOT NULL))) OR ([LineType] IN (4,5) AND [Quantity] = 1 AND [DocumentItemN] IS NULL AND [SourceInvoiceItemN] IS NOT NULL AND [SourceInvoiceItemN] <> [N]))));');
                EXEC(N'ALTER TABLE [InvoiceItems] ADD CONSTRAINT [CK_InvoiceItems_Values] CHECK (([Quantity] > 0 OR ([LineType] = 4 AND [Quantity] = 0)) AND [Discount] BETWEEN 0 AND 100 AND [VatRate] IN (0,20) AND ([LineType] = 1 OR ([Discount] = 0 AND ([VatRate] = 20 OR [SupplierInvoiceN] IS NOT NULL) AND LEN(LTRIM([Name])) > 0 AND LEN(LTRIM([Unit])) > 0)) AND ([LineType] <> 3 OR ([Quantity] = 1 AND [IsService] = 1)));');
                """);

            migrationBuilder.CreateIndex(
                name: "IX_SupplierInvoiceDetails_SourceInvoiceN",
                table: "SupplierInvoiceDetails",
                column: "SourceInvoiceN");

            migrationBuilder.AddForeignKey(
                name: "FK_InvoiceItems_SupplierInvoiceDetails_SupplierInvoiceN",
                table: "InvoiceItems",
                column: "SupplierInvoiceN",
                principalTable: "SupplierInvoiceDetails",
                principalColumn: "InvoiceN",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SupplierPayments_Invoices_InvoiceN",
                table: "SupplierPayments",
                column: "InvoiceN",
                principalTable: "Invoices",
                principalColumn: "N",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SupplierPayments_SupplierInvoiceDetails_InvoiceN_InvoiceIsExpense",
                table: "SupplierPayments",
                columns: new[] { "InvoiceN", "InvoiceIsExpense" },
                principalTable: "SupplierInvoiceDetails",
                principalColumns: new[] { "InvoiceN", "IsExpense" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                EXEC(N'IF EXISTS (SELECT 1 FROM [SupplierInvoiceDetails] WITH (UPDLOCK, HOLDLOCK))
                    OR EXISTS (SELECT 1 FROM [SupplierPayments] WHERE [InvoiceN] IS NOT NULL)
                    OR EXISTS (SELECT 1 FROM [InvoiceItems] WHERE [SupplierInvoiceN] IS NOT NULL)
                    THROW 51000, ''Cannot downgrade after registering supplier invoices, corrections or expense payments.'', 1;');
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_InvoiceItems_SupplierInvoiceDetails_SupplierInvoiceN",
                table: "InvoiceItems");

            migrationBuilder.DropForeignKey(
                name: "FK_SupplierPayments_Invoices_InvoiceN",
                table: "SupplierPayments");

            migrationBuilder.DropForeignKey(
                name: "FK_SupplierPayments_SupplierInvoiceDetails_InvoiceN_InvoiceIsExpense",
                table: "SupplierPayments");

            migrationBuilder.DropTable(
                name: "SupplierInvoiceDetails");

            migrationBuilder.DropIndex(
                name: "IX_SupplierPayments_InvoiceN_InvoiceIsExpense",
                table: "SupplierPayments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SupplierPayments_Source",
                table: "SupplierPayments");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceItems_SupplierInvoiceN",
                table: "InvoiceItems");

            migrationBuilder.DropIndex(
                name: "UX_InvoiceItems_SingleLine",
                table: "InvoiceItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_InvoiceItems_Source",
                table: "InvoiceItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_InvoiceItems_Values",
                table: "InvoiceItems");

            migrationBuilder.DropColumn(
                name: "InvoiceIsExpense",
                table: "SupplierPayments");

            migrationBuilder.DropColumn(
                name: "InvoiceN",
                table: "SupplierPayments");

            migrationBuilder.DropColumn(
                name: "SupplierInvoiceN",
                table: "InvoiceItems");

            migrationBuilder.AlterColumn<int>(
                name: "DocumentN",
                table: "SupplierPayments",
                type: "int",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "int",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "UX_InvoiceItems_SingleLine",
                table: "InvoiceItems",
                column: "InvoiceN",
                unique: true,
                filter: "[LineType] IN (2, 4)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_InvoiceItems_Source",
                table: "InvoiceItems",
                sql: "([LineType] = 1 AND [SourceInvoiceItemN] IS NULL AND (([ProformaN] IS NULL AND [StandaloneInvoiceN] IS NULL AND [GrossUnitPrice] IS NULL AND [DocumentItemN] IS NOT NULL AND [ProductN] IS NOT NULL) OR ((([ProformaN] IS NULL AND [StandaloneInvoiceN] IS NOT NULL AND [StandaloneInvoiceN] = [InvoiceN]) OR ([StandaloneInvoiceN] IS NULL AND [ProformaN] IS NOT NULL AND [ProformaN] = [InvoiceN])) AND [DocumentItemN] IS NULL AND [ReceiptDocumentN] IS NULL AND [GrossUnitPrice] IS NOT NULL AND [GrossUnitPrice] >= 0 AND ([ProductN] IS NOT NULL OR ([IsService] = 1 AND [VariantN] IS NULL))))) OR ([DocumentItemN] IS NULL AND [GrossUnitPrice] IS NULL AND [ProformaN] IS NULL AND [StandaloneInvoiceN] IS NULL AND ([ReceiptDocumentN] IS NULL OR [LineType] = 3) AND (([LineType] IN (2,6) AND [SourceInvoiceItemN] IS NULL AND [IsService] = 1 AND [Quantity] = 1) OR ([LineType] IN (3,4,5) AND [SourceInvoiceItemN] IS NOT NULL AND [SourceInvoiceItemN] <> [N])))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_InvoiceItems_Values",
                table: "InvoiceItems",
                sql: "([Quantity] > 0 OR ([LineType] = 4 AND [Quantity] = 0)) AND [Discount] BETWEEN 0 AND 100 AND [VatRate] IN (0,20) AND ([LineType] = 1 OR ([Discount] = 0 AND [VatRate] = 20 AND LEN(LTRIM([Name])) > 0 AND LEN(LTRIM([Unit])) > 0)) AND ([LineType] <> 3 OR ([Quantity] = 1 AND [IsService] = 1))");
        }
    }
}
