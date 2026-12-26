using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class UnifyInvoiceItems : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_InvoiceItems_Amounts",
                table: "InvoiceItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_InvoiceItems_Source",
                table: "InvoiceItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_InvoiceItems_Values",
                table: "InvoiceItems");

            // Populate existing rows via a temporary default without changing any original keys.
            migrationBuilder.Sql("""
                ALTER TABLE [InvoiceItems] ADD [LineType] int NOT NULL
                    CONSTRAINT [DF_InvoiceItems_LegacySale] DEFAULT (1);
                ALTER TABLE [InvoiceItems] DROP CONSTRAINT [DF_InvoiceItems_LegacySale];
                """);

            migrationBuilder.AddColumn<int>(
                name: "SourceInvoiceItemN",
                table: "InvoiceItems",
                type: "int",
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_Invoices_N_CompanyN_InvoiceTypeN",
                table: "Invoices",
                columns: new[] { "N", "CompanyN", "InvoiceTypeN" });

            migrationBuilder.CreateTable(
                name: "InvoiceDetails",
                columns: table => new
                {
                    InvoiceN = table.Column<int>(type: "int", nullable: false),
                    CompanyN = table.Column<int>(type: "int", nullable: false),
                    InvoiceTypeN = table.Column<int>(type: "int", nullable: false),
                    SourceInvoiceN = table.Column<int>(type: "int", nullable: true),
                    SourceNumber = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    SourceDate = table.Column<DateOnly>(type: "date", nullable: true),
                    OrderN = table.Column<int>(type: "int", nullable: true),
                    DocumentN = table.Column<int>(type: "int", nullable: true),
                    DocumentNumber = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    PaymentN = table.Column<long>(type: "bigint", nullable: true),
                    Reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    DueBefore = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: true),
                    SaleReceiptN = table.Column<int>(type: "int", nullable: true, computedColumnSql: "CASE WHEN [InvoiceTypeN] = 3 THEN [DocumentN] END", stored: true),
                    StandaloneN = table.Column<int>(type: "int", nullable: true, computedColumnSql: "CASE WHEN [InvoiceTypeN] = 3 AND [OrderN] IS NULL THEN [SourceInvoiceN] END", stored: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceDetails", x => x.InvoiceN);
                    table.CheckConstraint("CK_InvoiceDetails_Source", "(([DocumentN] IS NULL AND [DocumentNumber] IS NULL) OR ([DocumentN] IS NOT NULL AND [DocumentNumber] IS NOT NULL AND LEN(LTRIM([DocumentNumber])) > 0)) AND (([InvoiceTypeN] = 4 AND [SourceInvoiceN] IS NULL AND [SourceNumber] IS NULL AND [SourceDate] IS NULL AND [OrderN] IS NOT NULL AND [PaymentN] IS NOT NULL AND [DocumentN] IS NULL AND [DueBefore] IS NULL AND [Reason] IS NULL) OR ([SourceInvoiceN] IS NOT NULL AND [SourceInvoiceN] <> [InvoiceN] AND [SourceNumber] IS NOT NULL AND LEN(LTRIM([SourceNumber])) > 0 AND [SourceDate] IS NOT NULL AND [Reason] IS NOT NULL AND LEN(LTRIM([Reason])) > 0 AND (([InvoiceTypeN] = 2 AND [OrderN] IS NOT NULL AND [DueBefore] IS NULL AND (([DocumentN] IS NOT NULL AND [PaymentN] IS NULL) OR ([DocumentN] IS NULL AND [PaymentN] IS NOT NULL))) OR ([InvoiceTypeN] = 3 AND [PaymentN] IS NULL AND [DueBefore] IS NOT NULL AND LEN([Reason]) <= 250 AND (([OrderN] IS NULL AND [DocumentN] IS NULL) OR ([OrderN] IS NOT NULL AND [DocumentN] IS NOT NULL))))))");
                    table.ForeignKey(
                        name: "FK_InvoiceDetails_Documents_DocumentN",
                        column: x => x.DocumentN,
                        principalTable: "Documents",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceDetails_InvoiceReceipts_SourceInvoiceN_SaleReceiptN",
                        columns: x => new { x.SourceInvoiceN, x.SaleReceiptN },
                        principalTable: "InvoiceReceipts",
                        principalColumns: new[] { "InvoiceN", "DocumentN" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceDetails_Invoices_InvoiceN_CompanyN_InvoiceTypeN",
                        columns: x => new { x.InvoiceN, x.CompanyN, x.InvoiceTypeN },
                        principalTable: "Invoices",
                        principalColumns: new[] { "N", "CompanyN", "InvoiceTypeN" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceDetails_Invoices_SourceInvoiceN_CompanyN",
                        columns: x => new { x.SourceInvoiceN, x.CompanyN },
                        principalTable: "Invoices",
                        principalColumns: new[] { "N", "CompanyN" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceDetails_OrderPayments_PaymentN_OrderN",
                        columns: x => new { x.PaymentN, x.OrderN },
                        principalTable: "OrderPayments",
                        principalColumns: new[] { "N", "OrderN" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceDetails_Orders_OrderN",
                        column: x => x.OrderN,
                        principalTable: "Orders",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceDetails_StandaloneInvoices_StandaloneN",
                        column: x => x.StandaloneN,
                        principalTable: "StandaloneInvoices",
                        principalColumn: "InvoiceN",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceItemDetails",
                columns: table => new
                {
                    InvoiceItemN = table.Column<int>(type: "int", nullable: false),
                    PreviousPrice = table.Column<decimal>(type: "decimal(22,6)", precision: 22, scale: 6, nullable: true),
                    NewPrice = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: true),
                    PreviousTotal = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: true),
                    CreditNotes = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceItemDetails", x => x.InvoiceItemN);
                    table.CheckConstraint("CK_InvoiceItemDetails_Value", "([CreditNotes] IS NULL AND [PreviousPrice] IS NOT NULL AND [PreviousPrice] >= 0 AND [NewPrice] IS NOT NULL AND [NewPrice] > [PreviousPrice] AND [PreviousTotal] IS NOT NULL AND [PreviousTotal] >= 0) OR ([PreviousPrice] IS NULL AND [NewPrice] IS NULL AND [PreviousTotal] IS NULL AND [CreditNotes] IS NOT NULL AND ISJSON([CreditNotes]) = 1 AND LEFT(LTRIM([CreditNotes]),1) = N'[')");
                    table.ForeignKey(
                        name: "FK_InvoiceItemDetails_InvoiceItems_InvoiceItemN",
                        column: x => x.InvoiceItemN,
                        principalTable: "InvoiceItems",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDetails_DocumentN",
                table: "InvoiceDetails",
                column: "DocumentN",
                unique: true,
                filter: "[InvoiceTypeN] = 2 AND [DocumentN] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDetails_InvoiceN_CompanyN_InvoiceTypeN",
                table: "InvoiceDetails",
                columns: new[] { "InvoiceN", "CompanyN", "InvoiceTypeN" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDetails_OrderN",
                table: "InvoiceDetails",
                column: "OrderN");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDetails_PaymentN",
                table: "InvoiceDetails",
                column: "PaymentN",
                unique: true,
                filter: "[PaymentN] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDetails_PaymentN_OrderN",
                table: "InvoiceDetails",
                columns: new[] { "PaymentN", "OrderN" });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDetails_SourceInvoiceN_CompanyN",
                table: "InvoiceDetails",
                columns: new[] { "SourceInvoiceN", "CompanyN" });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDetails_SourceInvoiceN_SaleReceiptN",
                table: "InvoiceDetails",
                columns: new[] { "SourceInvoiceN", "SaleReceiptN" });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDetails_StandaloneN",
                table: "InvoiceDetails",
                column: "StandaloneN");

            // A plain EF script can send ALTER TABLE and all dependent statements in one
            // batch. Compile the indexes, checks and self-reference only after both columns exist.
            const string lineConstraints = """
                CREATE UNIQUE INDEX [IX_InvoiceItems_InvoiceN_SourceInvoiceItemN] ON [InvoiceItems] ([InvoiceN], [SourceInvoiceItemN]) WHERE [SourceInvoiceItemN] IS NOT NULL;
                CREATE UNIQUE INDEX [UX_InvoiceItems_DeductedAdvance] ON [InvoiceItems] ([SourceInvoiceItemN]) WHERE [LineType] = 3;
                CREATE UNIQUE INDEX [UX_InvoiceItems_SingleLine] ON [InvoiceItems] ([InvoiceN]) WHERE [LineType] IN (2, 4);
                ALTER TABLE [InvoiceItems] ADD CONSTRAINT [CK_InvoiceItems_Amounts] CHECK ([NetAmount] + [VatAmount] = [TotalAmount] AND (([LineType] IN (3,4) AND [NetAmount] <= 0 AND [VatAmount] <= 0 AND [UnitPrice] <= 0) OR ([LineType] IN (1,2,5,6) AND [NetAmount] >= 0 AND [VatAmount] >= 0 AND [UnitPrice] >= 0)) AND ([LineType] IN (1,3) OR [TotalAmount] <> 0));
                ALTER TABLE [InvoiceItems] ADD CONSTRAINT [CK_InvoiceItems_Source] CHECK (([LineType] = 1 AND [SourceInvoiceItemN] IS NULL AND (([ProformaN] IS NULL AND [StandaloneInvoiceN] IS NULL AND [GrossUnitPrice] IS NULL AND [DocumentItemN] IS NOT NULL AND [ProductN] IS NOT NULL) OR ((([ProformaN] IS NULL AND [StandaloneInvoiceN] IS NOT NULL AND [StandaloneInvoiceN] = [InvoiceN]) OR ([StandaloneInvoiceN] IS NULL AND [ProformaN] IS NOT NULL AND [ProformaN] = [InvoiceN])) AND [DocumentItemN] IS NULL AND [ReceiptDocumentN] IS NULL AND [GrossUnitPrice] IS NOT NULL AND [GrossUnitPrice] >= 0 AND ([ProductN] IS NOT NULL OR ([IsService] = 1 AND [VariantN] IS NULL))))) OR ([DocumentItemN] IS NULL AND [GrossUnitPrice] IS NULL AND [ProformaN] IS NULL AND [StandaloneInvoiceN] IS NULL AND ([ReceiptDocumentN] IS NULL OR [LineType] = 3) AND (([LineType] IN (2,6) AND [SourceInvoiceItemN] IS NULL AND [IsService] = 1 AND [Quantity] = 1) OR ([LineType] IN (3,4,5) AND [SourceInvoiceItemN] IS NOT NULL AND [SourceInvoiceItemN] <> [N]))));
                ALTER TABLE [InvoiceItems] ADD CONSTRAINT [CK_InvoiceItems_Values] CHECK (([Quantity] > 0 OR ([LineType] = 4 AND [Quantity] = 0)) AND [Discount] BETWEEN 0 AND 100 AND [VatRate] IN (0,20) AND ([LineType] = 1 OR ([Discount] = 0 AND [VatRate] = 20 AND LEN(LTRIM([Name])) > 0 AND LEN(LTRIM([Unit])) > 0)) AND ([LineType] <> 3 OR ([Quantity] = 1 AND [IsService] = 1)));
                ALTER TABLE [InvoiceItems] ADD CONSTRAINT [FK_InvoiceItems_InvoiceItems_SourceInvoiceItemN] FOREIGN KEY ([SourceInvoiceItemN]) REFERENCES [InvoiceItems] ([N]) ON DELETE NO ACTION;
                """;
            migrationBuilder.Sql("EXEC(N'" + lineConstraints.Replace("'", "''") + "');");

            // Delay SQL binding until after the new columns and tables exist, also in idempotent scripts.
            const string transfer = """
                -- Existing identifiers are still used by receipt, handover and correction lines.
                -- Leave these rows in place and let the identity assign keys only to the new lines.
                IF EXISTS (SELECT 1 FROM InvoiceItems l JOIN Invoices i ON i.N = l.InvoiceN
                           WHERE i.InvoiceTypeN NOT IN (1, 5) OR l.LineType <> 1)
                    THROW 51053, 'Review legacy invoice lines before consolidating the registers.', 1;

                INSERT INTO InvoiceDetails
                    (InvoiceN, CompanyN, InvoiceTypeN, OrderN, SourceInvoiceN, SourceNumber, SourceDate,
                     DocumentN, DocumentNumber, PaymentN, Reason, DueBefore)
                SELECT a.InvoiceN, i.CompanyN, 4, a.OrderN, NULL, NULL, NULL,
                       NULL, NULL, a.PaymentN, NULL, NULL
                FROM InvoiceAdvances a JOIN Invoices i ON i.N = a.InvoiceN
                UNION ALL
                SELECT c.InvoiceN, i.CompanyN, 2, c.OrderN, c.SourceInvoiceN, c.SourceNumber, c.SourceDate,
                       c.DocumentN, c.DocumentNumber, c.RefundN, c.Reason, NULL
                FROM InvoiceCreditNotes c JOIN Invoices i ON i.N = c.InvoiceN
                UNION ALL
                SELECT d.InvoiceN, d.CompanyN, 3, d.OrderN, d.SourceInvoiceN, d.SourceNumber, d.SourceDate,
                       d.ReceiptN, d.ReceiptNumber, NULL, d.Reason, d.DueBefore
                FROM InvoiceDebitNotes d;

                IF EXISTS (SELECT 1 FROM Invoices i LEFT JOIN InvoiceDetails d ON d.InvoiceN = i.N
                           WHERE i.InvoiceTypeN IN (2, 3, 4) AND d.InvoiceN IS NULL)
                   OR EXISTS (SELECT 1 FROM InvoiceDetails d JOIN Invoices s ON s.N = d.SourceInvoiceN
                              WHERE s.InvoiceTypeN <> CASE WHEN d.InvoiceTypeN = 2 AND d.PaymentN IS NOT NULL THEN 4 ELSE 1 END)
                    THROW 51054, 'An advance or correction is missing its original document details.', 1;

                -- An advance has exactly one source line, shared by its refunds and final deduction.
                INSERT INTO InvoiceItems
                    (InvoiceN, LineType, [Name], Unit, Quantity, UnitPrice, Discount, VatRate,
                     NetAmount, VatAmount, TotalAmount, Adjusted, IsService)
                SELECT a.InvoiceN, 2, a.[Name], N'бр.', 1, i.NetAmount, 0, a.VatRate,
                       i.NetAmount, i.VatAmount, i.TotalAmount, 0, 1
                FROM InvoiceAdvances a JOIN Invoices i ON i.N = a.InvoiceN
                ORDER BY a.InvoiceN;

                -- A value-only credit has zero units. Its entire signed basis is the line price.
                INSERT INTO InvoiceItems
                    (InvoiceN, LineType, SourceInvoiceItemN, ProductN, VariantN, Sku, [Name], Specification,
                     Unit, Quantity, UnitPrice, Discount, VatRate, NetAmount, VatAmount, TotalAmount, Adjusted, IsService)
                SELECT c.InvoiceN, 4, s.N, s.ProductN, s.VariantN, s.Sku, c.[Name], c.Specification,
                       c.Unit, c.Quantity, ROUND(i.NetAmount / CASE WHEN c.Quantity = 0 THEN 1 ELSE c.Quantity END, 6),
                       0, c.VatRate, i.NetAmount, i.VatAmount, i.TotalAmount, 0, s.IsService
                FROM InvoiceCreditNotes c JOIN Invoices i ON i.N = c.InvoiceN
                JOIN InvoiceItems s ON s.InvoiceN = c.SourceInvoiceN AND
                    ((c.RefundN IS NULL AND s.N = c.SourceInvoiceItemN AND s.LineType = 1) OR
                     (c.RefundN IS NOT NULL AND s.LineType = 2))
                ORDER BY c.InvoiceN;

                IF EXISTS (
                    SELECT 1 FROM InvoiceDebitLines l
                    JOIN InvoiceDebitNotes d ON d.InvoiceN = l.InvoiceN
                    JOIN InvoiceItems s ON s.N = l.SourceInvoiceItemN
                    WHERE s.InvoiceN <> d.SourceInvoiceN OR s.LineType <> 1 OR s.IsService <> l.IsService
                        OR s.ReceiptDocumentN IS NOT NULL AND s.ReceiptDocumentN <> d.ReceiptN)
                    THROW 51055, 'A debit line does not match the selected source invoice and receipt.', 1;

                -- Preserve the original print order, including repeated extra services without source keys.
                INSERT INTO InvoiceItems
                    (InvoiceN, LineType, SourceInvoiceItemN, ProductN, VariantN, Sku, [Name], Specification,
                     Unit, Quantity, UnitPrice, Discount, VatRate, NetAmount, VatAmount, TotalAmount, Adjusted, IsService)
                SELECT l.InvoiceN, CASE WHEN l.SourceInvoiceItemN IS NULL THEN 6 ELSE 5 END, l.SourceInvoiceItemN,
                       s.ProductN, s.VariantN, s.Sku, l.[Name], l.Specification, l.Unit, l.Quantity,
                       ROUND(l.NetAmount / l.Quantity, 6), 0, l.VatRate, l.NetAmount, l.VatAmount, l.TotalAmount,
                       0, COALESCE(s.IsService, 1)
                FROM InvoiceDebitLines l LEFT JOIN InvoiceItems s ON s.N = l.SourceInvoiceItemN
                ORDER BY l.N;

                INSERT INTO InvoiceItemDetails (InvoiceItemN, PreviousPrice, NewPrice, PreviousTotal)
                SELECT t.N, l.PreviousPrice, l.Price, l.PreviousTotal
                FROM InvoiceDebitLines l JOIN InvoiceItems t ON t.InvoiceN = l.InvoiceN
                    AND t.SourceInvoiceItemN = l.SourceInvoiceItemN AND t.LineType = 5;

                -- Reprints will recover these fields through the immutable advance. Stop if a snapshot differs.
                IF EXISTS (
                    SELECT 1 FROM InvoiceAdvanceDeductions d
                    JOIN Invoices i ON i.N = d.InvoiceN
                    JOIN Invoices a ON a.N = d.AdvanceInvoiceN
                    JOIN InvoiceAdvances p ON p.InvoiceN = a.N
                    WHERE i.InvoiceTypeN <> 1 OR i.CompanyN <> a.CompanyN
                        OR d.Number <> a.Number OR d.InvoiceDate <> a.InvoiceDate
                        OR d.NetAmount <> a.NetAmount OR d.VatAmount <> a.VatAmount OR d.TotalAmount <> a.TotalAmount
                        OR NOT EXISTS (SELECT 1 FROM InvoiceReceipts r
                                       WHERE r.InvoiceN = d.InvoiceN AND r.OrderN = p.OrderN
                                         AND (r.DocumentN = d.ReceiptDocumentN OR
                                              (d.ReceiptDocumentN IS NULL AND r.DocumentDate IS NULL))))
                    THROW 51056, 'An advance deduction differs from its original invoice or receipt.', 1;

                -- Only the frozen credits affect the deduction. Reject duplicate, missing or different notes.
                DECLARE @Credits TABLE (
                    AdvanceInvoiceN int NOT NULL, InvoiceN int NOT NULL, Number nvarchar(64) NOT NULL,
                    InvoiceDate date NOT NULL, Net decimal(19,2) NOT NULL, Vat decimal(19,2) NOT NULL,
                    Total decimal(19,2) NOT NULL, PRIMARY KEY (AdvanceInvoiceN, InvoiceN)
                );
                INSERT INTO @Credits
                SELECT d.AdvanceInvoiceN, j.InvoiceN, j.Number, j.InvoiceDate, j.Net, j.Vat, j.Total
                FROM InvoiceAdvanceDeductions d
                CROSS APPLY OPENJSON(d.CreditNotes) WITH
                    (InvoiceN int, Number nvarchar(64), InvoiceDate date, Net decimal(19,2),
                     Vat decimal(19,2), Total decimal(19,2)) j;

                IF EXISTS (
                    SELECT * FROM @Credits
                    EXCEPT
                    SELECT c.SourceInvoiceN, c.InvoiceN, i.Number, i.InvoiceDate, i.NetAmount, i.VatAmount, i.TotalAmount
                    FROM InvoiceCreditNotes c JOIN Invoices i ON i.N = c.InvoiceN WHERE c.RefundN IS NOT NULL)
                   OR EXISTS (
                    SELECT c.SourceInvoiceN, c.InvoiceN FROM InvoiceCreditNotes c
                    JOIN InvoiceAdvanceDeductions d ON d.AdvanceInvoiceN = c.SourceInvoiceN
                    EXCEPT
                    SELECT AdvanceInvoiceN, InvoiceN FROM @Credits)
                    THROW 51057, 'The frozen credits on a deducted advance require review.', 1;

                -- Narrow each SUM before addition so SQL Server retains the last cent.
                INSERT INTO InvoiceItems
                    (InvoiceN, LineType, SourceInvoiceItemN, ReceiptDocumentN, [Name], Unit, Quantity,
                     UnitPrice, Discount, VatRate, NetAmount, VatAmount, TotalAmount, Adjusted, IsService)
                SELECT d.InvoiceN, 3, s.N, d.ReceiptDocumentN, N'Приспаднат аванс', N'бр.', 1,
                       -d.NetAmount - COALESCE(c.Net, 0), 0, s.VatRate,
                       -d.NetAmount - COALESCE(c.Net, 0), -d.VatAmount - COALESCE(c.Vat, 0),
                       -d.TotalAmount - COALESCE(c.Total, 0), 0, 1
                FROM InvoiceAdvanceDeductions d
                JOIN InvoiceItems s ON s.InvoiceN = d.AdvanceInvoiceN AND s.LineType = 2
                LEFT JOIN (
                    SELECT AdvanceInvoiceN, CAST(SUM(Net) AS decimal(19,2)) AS Net,
                           CAST(SUM(Vat) AS decimal(19,2)) AS Vat, CAST(SUM(Total) AS decimal(19,2)) AS Total
                    FROM @Credits GROUP BY AdvanceInvoiceN
                ) c ON c.AdvanceInvoiceN = d.AdvanceInvoiceN
                ORDER BY d.AdvanceInvoiceN;

                INSERT INTO InvoiceItemDetails (InvoiceItemN, CreditNotes)
                SELECT t.N, d.CreditNotes
                FROM InvoiceAdvanceDeductions d JOIN InvoiceItems s ON s.InvoiceN = d.AdvanceInvoiceN AND s.LineType = 2
                JOIN InvoiceItems t ON t.SourceInvoiceItemN = s.N AND t.LineType = 3
                WHERE d.CreditNotes IS NOT NULL;

                IF (SELECT COUNT_BIG(*) FROM InvoiceItems WHERE LineType = 2) <> (SELECT COUNT_BIG(*) FROM InvoiceAdvances)
                    OR (SELECT COUNT_BIG(*) FROM InvoiceItems WHERE LineType = 3) <> (SELECT COUNT_BIG(*) FROM InvoiceAdvanceDeductions)
                    OR (SELECT COUNT_BIG(*) FROM InvoiceItems WHERE LineType = 4) <> (SELECT COUNT_BIG(*) FROM InvoiceCreditNotes)
                    OR (SELECT COUNT_BIG(*) FROM InvoiceItems WHERE LineType IN (5, 6)) <> (SELECT COUNT_BIG(*) FROM InvoiceDebitLines)
                    OR (SELECT COUNT_BIG(*) FROM InvoiceItemDetails WHERE PreviousPrice IS NOT NULL)
                        <> (SELECT COUNT_BIG(*) FROM InvoiceDebitLines WHERE SourceInvoiceItemN IS NOT NULL)
                    OR (SELECT COUNT_BIG(*) FROM InvoiceItemDetails WHERE CreditNotes IS NOT NULL)
                        <> (SELECT COUNT_BIG(*) FROM InvoiceAdvanceDeductions WHERE CreditNotes IS NOT NULL)
                    THROW 51058, 'Invoice item or detail counts differ after conversion.', 1;

                -- Reports (type 6) retain their own signed SalesReportSources.
                IF EXISTS (
                    SELECT 1 FROM Invoices i
                    LEFT JOIN (
                        SELECT InvoiceN, SUM(NetAmount) AS Net, SUM(VatAmount) AS Vat, SUM(TotalAmount) AS Total
                        FROM InvoiceItems GROUP BY InvoiceN
                    ) l ON l.InvoiceN = i.N
                    WHERE i.InvoiceTypeN IN (1, 2, 3, 4, 5) AND (l.InvoiceN IS NULL OR l.Net <> i.NetAmount
                        OR l.Vat <> i.VatAmount OR l.Total <> i.TotalAmount))
                    THROW 51059, 'Invoice net, VAT or gross amount differs from its signed lines.', 1;
                """;
            migrationBuilder.Sql("EXEC(N'" + transfer.Replace("'", "''") + "');");

            migrationBuilder.AddForeignKey(
                name: "FK_ExternalAdvanceFiles_InvoiceDetails_InvoiceN",
                table: "ExternalAdvanceFiles",
                column: "InvoiceN",
                principalTable: "InvoiceDetails",
                principalColumn: "InvoiceN",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ExternalCreditNoteFiles_InvoiceDetails_InvoiceN",
                table: "ExternalCreditNoteFiles",
                column: "InvoiceN",
                principalTable: "InvoiceDetails",
                principalColumn: "InvoiceN",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.DropForeignKey(
                name: "FK_ExternalAdvanceFiles_InvoiceAdvances_InvoiceN",
                table: "ExternalAdvanceFiles");

            migrationBuilder.DropForeignKey(
                name: "FK_ExternalCreditNoteFiles_InvoiceCreditNotes_InvoiceN",
                table: "ExternalCreditNoteFiles");

            migrationBuilder.DropTable(
                name: "InvoiceAdvanceDeductions");

            migrationBuilder.DropTable(
                name: "InvoiceCreditNotes");

            migrationBuilder.DropTable(
                name: "InvoiceDebitLines");

            migrationBuilder.DropTable(
                name: "InvoiceAdvances");

            migrationBuilder.DropTable(
                name: "InvoiceDebitNotes");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            const string verifyDown = """
                -- The old five tables cannot retain the item keys assigned to advances and corrections.
                IF EXISTS (SELECT 1 FROM InvoiceDetails) OR EXISTS (SELECT 1 FROM InvoiceItemDetails)
                    OR EXISTS (SELECT 1 FROM InvoiceItems WHERE LineType <> 1 OR SourceInvoiceItemN IS NOT NULL)
                    OR EXISTS (SELECT 1 FROM Invoices WHERE InvoiceTypeN IN (2, 3, 4))
                    THROW 51060, 'Cannot downgrade without losing advance or correction line identities.', 1;
                """;
            migrationBuilder.Sql("EXEC(N'" + verifyDown.Replace("'", "''") + "');");

            migrationBuilder.DropForeignKey(
                name: "FK_ExternalAdvanceFiles_InvoiceDetails_InvoiceN",
                table: "ExternalAdvanceFiles");

            migrationBuilder.DropForeignKey(
                name: "FK_ExternalCreditNoteFiles_InvoiceDetails_InvoiceN",
                table: "ExternalCreditNoteFiles");

            migrationBuilder.DropForeignKey(
                name: "FK_InvoiceItems_InvoiceItems_SourceInvoiceItemN",
                table: "InvoiceItems");

            migrationBuilder.DropTable(
                name: "InvoiceDetails");

            migrationBuilder.DropTable(
                name: "InvoiceItemDetails");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_Invoices_N_CompanyN_InvoiceTypeN",
                table: "Invoices");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceItems_InvoiceN_SourceInvoiceItemN",
                table: "InvoiceItems");

            migrationBuilder.DropIndex(
                name: "UX_InvoiceItems_DeductedAdvance",
                table: "InvoiceItems");

            migrationBuilder.DropIndex(
                name: "UX_InvoiceItems_SingleLine",
                table: "InvoiceItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_InvoiceItems_Amounts",
                table: "InvoiceItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_InvoiceItems_Source",
                table: "InvoiceItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_InvoiceItems_Values",
                table: "InvoiceItems");

            migrationBuilder.DropColumn(
                name: "LineType",
                table: "InvoiceItems");

            migrationBuilder.DropColumn(
                name: "SourceInvoiceItemN",
                table: "InvoiceItems");

            migrationBuilder.CreateTable(
                name: "InvoiceAdvances",
                columns: table => new
                {
                    InvoiceN = table.Column<int>(type: "int", nullable: false),
                    OrderN = table.Column<int>(type: "int", nullable: false),
                    PaymentN = table.Column<long>(type: "bigint", nullable: false),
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
                name: "InvoiceCreditNotes",
                columns: table => new
                {
                    InvoiceN = table.Column<int>(type: "int", nullable: false),
                    DocumentN = table.Column<int>(type: "int", nullable: true),
                    RefundN = table.Column<long>(type: "bigint", nullable: true),
                    SourceInvoiceItemN = table.Column<int>(type: "int", nullable: true),
                    SourceInvoiceN = table.Column<int>(type: "int", nullable: false),
                    OrderN = table.Column<int>(type: "int", nullable: false),
                    DocumentNumber = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    Name = table.Column<string>(type: "nvarchar(800)", maxLength: 800, nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    SourceDate = table.Column<DateOnly>(type: "date", nullable: false),
                    SourceNumber = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Specification = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Unit = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    VatRate = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceCreditNotes", x => x.InvoiceN);
                    table.CheckConstraint("CK_InvoiceCreditNotes_Line", "LEN(LTRIM([Reason])) > 0 AND LEN(LTRIM([Name])) > 0 AND [Quantity] >= 0 AND [VatRate] = 20");
                    table.CheckConstraint("CK_InvoiceCreditNotes_Source", "[InvoiceN] <> [SourceInvoiceN] AND LEN(LTRIM([SourceNumber])) > 0 AND (([DocumentN] IS NOT NULL AND [DocumentNumber] IS NOT NULL AND LEN(LTRIM([DocumentNumber])) > 0 AND [SourceInvoiceItemN] IS NOT NULL AND [RefundN] IS NULL) OR ([DocumentN] IS NULL AND [DocumentNumber] IS NULL AND [SourceInvoiceItemN] IS NULL AND [RefundN] IS NOT NULL AND [Quantity] = 0))");
                    table.ForeignKey(
                        name: "FK_InvoiceCreditNotes_Documents_DocumentN",
                        column: x => x.DocumentN,
                        principalTable: "Documents",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceCreditNotes_InvoiceItems_SourceInvoiceItemN",
                        column: x => x.SourceInvoiceItemN,
                        principalTable: "InvoiceItems",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceCreditNotes_Invoices_InvoiceN",
                        column: x => x.InvoiceN,
                        principalTable: "Invoices",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceCreditNotes_Invoices_SourceInvoiceN",
                        column: x => x.SourceInvoiceN,
                        principalTable: "Invoices",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceCreditNotes_OrderPayments_RefundN_OrderN",
                        columns: x => new { x.RefundN, x.OrderN },
                        principalTable: "OrderPayments",
                        principalColumns: new[] { "N", "OrderN" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceCreditNotes_Orders_OrderN",
                        column: x => x.OrderN,
                        principalTable: "Orders",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceDebitNotes",
                columns: table => new
                {
                    InvoiceN = table.Column<int>(type: "int", nullable: false),
                    SourceInvoiceN = table.Column<int>(type: "int", nullable: false),
                    CompanyN = table.Column<int>(type: "int", nullable: false),
                    DueBefore = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    OrderN = table.Column<int>(type: "int", nullable: true),
                    Reason = table.Column<string>(type: "nvarchar(250)", maxLength: 250, nullable: false),
                    ReceiptN = table.Column<int>(type: "int", nullable: true),
                    ReceiptNumber = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    SourceDate = table.Column<DateOnly>(type: "date", nullable: false),
                    SourceNumber = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    StandaloneInvoiceN = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceDebitNotes", x => x.InvoiceN);
                    table.CheckConstraint("CK_InvoiceDebitNotes_Source", "[InvoiceN] <> [SourceInvoiceN] AND LEN(LTRIM([Reason])) > 0 AND LEN(LTRIM([SourceNumber])) > 0 AND (([OrderN] IS NOT NULL AND [ReceiptN] IS NOT NULL AND [ReceiptNumber] IS NOT NULL AND LEN(LTRIM([ReceiptNumber])) > 0 AND [StandaloneInvoiceN] IS NULL) OR ([OrderN] IS NULL AND [ReceiptN] IS NULL AND [ReceiptNumber] IS NULL AND [StandaloneInvoiceN] IS NOT NULL AND [StandaloneInvoiceN] = [SourceInvoiceN]))");
                    table.ForeignKey(
                        name: "FK_InvoiceDebitNotes_InvoiceReceipts_SourceInvoiceN_ReceiptN",
                        columns: x => new { x.SourceInvoiceN, x.ReceiptN },
                        principalTable: "InvoiceReceipts",
                        principalColumns: new[] { "InvoiceN", "DocumentN" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceDebitNotes_Invoices_InvoiceN_CompanyN",
                        columns: x => new { x.InvoiceN, x.CompanyN },
                        principalTable: "Invoices",
                        principalColumns: new[] { "N", "CompanyN" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceDebitNotes_Invoices_SourceInvoiceN_CompanyN",
                        columns: x => new { x.SourceInvoiceN, x.CompanyN },
                        principalTable: "Invoices",
                        principalColumns: new[] { "N", "CompanyN" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceDebitNotes_Orders_OrderN",
                        column: x => x.OrderN,
                        principalTable: "Orders",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceDebitNotes_StandaloneInvoices_StandaloneInvoiceN",
                        column: x => x.StandaloneInvoiceN,
                        principalTable: "StandaloneInvoices",
                        principalColumn: "InvoiceN",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceAdvanceDeductions",
                columns: table => new
                {
                    AdvanceInvoiceN = table.Column<int>(type: "int", nullable: false),
                    InvoiceN = table.Column<int>(type: "int", nullable: false),
                    CreditNotes = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    InvoiceDate = table.Column<DateOnly>(type: "date", nullable: false),
                    NetAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    Number = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ReceiptDocumentN = table.Column<int>(type: "int", nullable: true),
                    TotalAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    VatAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceAdvanceDeductions", x => x.AdvanceInvoiceN);
                    table.CheckConstraint("CK_InvoiceAdvanceDeductions_Amounts", "[NetAmount] >= 0 AND [VatAmount] >= 0 AND [NetAmount] + [VatAmount] = [TotalAmount] AND [TotalAmount] > 0");
                    table.CheckConstraint("CK_InvoiceAdvanceDeductions_CreditNotes", "[CreditNotes] IS NULL OR (ISJSON([CreditNotes]) = 1 AND LEFT(LTRIM([CreditNotes]), 1) = N'[')");
                    table.CheckConstraint("CK_InvoiceAdvanceDeductions_Source", "[InvoiceN] <> [AdvanceInvoiceN] AND LEN(LTRIM([Number])) > 0");
                    table.ForeignKey(
                        name: "FK_InvoiceAdvanceDeductions_InvoiceAdvances_AdvanceInvoiceN",
                        column: x => x.AdvanceInvoiceN,
                        principalTable: "InvoiceAdvances",
                        principalColumn: "InvoiceN",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceAdvanceDeductions_InvoiceReceipts_InvoiceN_ReceiptDocumentN",
                        columns: x => new { x.InvoiceN, x.ReceiptDocumentN },
                        principalTable: "InvoiceReceipts",
                        principalColumns: new[] { "InvoiceN", "DocumentN" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceAdvanceDeductions_Invoices_InvoiceN",
                        column: x => x.InvoiceN,
                        principalTable: "Invoices",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceDebitLines",
                columns: table => new
                {
                    N = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    InvoiceN = table.Column<int>(type: "int", nullable: false),
                    SourceInvoiceItemN = table.Column<int>(type: "int", nullable: true),
                    IsService = table.Column<bool>(type: "bit", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(800)", maxLength: 800, nullable: false),
                    NetAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    PreviousPrice = table.Column<decimal>(type: "decimal(22,6)", precision: 22, scale: 6, nullable: false),
                    PreviousTotal = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    Price = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    Specification = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    TotalAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    Unit = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    VatAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    VatRate = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceDebitLines", x => x.N);
                    table.CheckConstraint("CK_InvoiceDebitLines_Amounts", "[PreviousTotal] >= 0 AND [PreviousPrice] >= 0 AND [Price] > [PreviousPrice] AND ROUND([PreviousPrice] * [Quantity], 2) = [PreviousTotal] AND [NetAmount] >= 0 AND [VatAmount] >= 0 AND [VatRate] = 20 AND [NetAmount] + [VatAmount] = [TotalAmount] AND [TotalAmount] > 0 AND [TotalAmount] + [PreviousTotal] = [Quantity] * [Price]");
                    table.CheckConstraint("CK_InvoiceDebitLines_Source", "LEN(LTRIM([Name])) > 0 AND LEN(LTRIM([Unit])) > 0 AND [Quantity] > 0 AND ([SourceInvoiceItemN] IS NOT NULL OR ([IsService] = 1 AND [Quantity] = 1 AND [PreviousTotal] = 0))");
                    table.ForeignKey(
                        name: "FK_InvoiceDebitLines_InvoiceDebitNotes_InvoiceN",
                        column: x => x.InvoiceN,
                        principalTable: "InvoiceDebitNotes",
                        principalColumn: "InvoiceN",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceDebitLines_InvoiceItems_SourceInvoiceItemN",
                        column: x => x.SourceInvoiceItemN,
                        principalTable: "InvoiceItems",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_InvoiceItems_Amounts",
                table: "InvoiceItems",
                sql: "[NetAmount] >= 0 AND [VatAmount] >= 0 AND [NetAmount] + [VatAmount] = [TotalAmount]");

            migrationBuilder.AddCheckConstraint(
                name: "CK_InvoiceItems_Source",
                table: "InvoiceItems",
                sql: "([ProformaN] IS NULL AND [StandaloneInvoiceN] IS NULL AND [GrossUnitPrice] IS NULL AND [DocumentItemN] IS NOT NULL AND [ProductN] IS NOT NULL) OR ((([ProformaN] IS NULL AND [StandaloneInvoiceN] IS NOT NULL AND [StandaloneInvoiceN] = [InvoiceN]) OR ([StandaloneInvoiceN] IS NULL AND [ProformaN] IS NOT NULL AND [ProformaN] = [InvoiceN])) AND [DocumentItemN] IS NULL AND [ReceiptDocumentN] IS NULL AND [GrossUnitPrice] IS NOT NULL AND [GrossUnitPrice] >= 0 AND ([ProductN] IS NOT NULL OR ([IsService] = 1 AND [VariantN] IS NULL)))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_InvoiceItems_Values",
                table: "InvoiceItems",
                sql: "[Quantity] > 0 AND [UnitPrice] >= 0 AND [Discount] BETWEEN 0 AND 100 AND [VatRate] IN (0,20)");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceAdvanceDeductions_InvoiceN_ReceiptDocumentN",
                table: "InvoiceAdvanceDeductions",
                columns: new[] { "InvoiceN", "ReceiptDocumentN" });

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

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceCreditNotes_DocumentN",
                table: "InvoiceCreditNotes",
                column: "DocumentN",
                unique: true,
                filter: "[DocumentN] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceCreditNotes_OrderN",
                table: "InvoiceCreditNotes",
                column: "OrderN");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceCreditNotes_RefundN",
                table: "InvoiceCreditNotes",
                column: "RefundN",
                unique: true,
                filter: "[RefundN] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceCreditNotes_RefundN_OrderN",
                table: "InvoiceCreditNotes",
                columns: new[] { "RefundN", "OrderN" },
                unique: true,
                filter: "[RefundN] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceCreditNotes_SourceInvoiceItemN",
                table: "InvoiceCreditNotes",
                column: "SourceInvoiceItemN");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceCreditNotes_SourceInvoiceN",
                table: "InvoiceCreditNotes",
                column: "SourceInvoiceN");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDebitLines_InvoiceN_SourceInvoiceItemN",
                table: "InvoiceDebitLines",
                columns: new[] { "InvoiceN", "SourceInvoiceItemN" },
                unique: true,
                filter: "[SourceInvoiceItemN] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDebitLines_SourceInvoiceItemN",
                table: "InvoiceDebitLines",
                column: "SourceInvoiceItemN");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDebitNotes_InvoiceN_CompanyN",
                table: "InvoiceDebitNotes",
                columns: new[] { "InvoiceN", "CompanyN" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDebitNotes_OrderN",
                table: "InvoiceDebitNotes",
                column: "OrderN");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDebitNotes_ReceiptN",
                table: "InvoiceDebitNotes",
                column: "ReceiptN");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDebitNotes_SourceInvoiceN_CompanyN",
                table: "InvoiceDebitNotes",
                columns: new[] { "SourceInvoiceN", "CompanyN" });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDebitNotes_SourceInvoiceN_ReceiptN",
                table: "InvoiceDebitNotes",
                columns: new[] { "SourceInvoiceN", "ReceiptN" });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDebitNotes_StandaloneInvoiceN",
                table: "InvoiceDebitNotes",
                column: "StandaloneInvoiceN");

            migrationBuilder.AddForeignKey(
                name: "FK_ExternalAdvanceFiles_InvoiceAdvances_InvoiceN",
                table: "ExternalAdvanceFiles",
                column: "InvoiceN",
                principalTable: "InvoiceAdvances",
                principalColumn: "InvoiceN",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ExternalCreditNoteFiles_InvoiceCreditNotes_InvoiceN",
                table: "ExternalCreditNoteFiles",
                column: "InvoiceN",
                principalTable: "InvoiceCreditNotes",
                principalColumn: "InvoiceN",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
