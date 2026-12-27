using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddPaymentSettlementDocument : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "SettlementDocumentN",
                table: "OrderPayments",
                type: "int",
                nullable: true);

            // Defer compilation until ALTER TABLE has run, including in generated SQL scripts.
            // A payment received at or after handover has one possible active sale.
            // For an earlier deposit, check the amount still held at handover, including
            // refunds, corrections and their cancellations. An untraced split is ambiguous.
            migrationBuilder.Sql("""
                EXEC(N'
                UPDATE payment
                SET [SettlementDocumentN] = sale.[N]
                FROM [OrderPayments] payment
                JOIN [Documents] sale ON sale.[OrderN] = payment.[OrderN] AND sale.[StandaloneInvoiceN] IS NULL
                    AND sale.[DocumentTypeN] = 1 AND sale.[Direction] = 2 AND sale.[IsCancelled] = 0
                CROSS APPLY (SELECT COALESCE(sale.[OriginalCreatedAtUtc], sale.[CreatedAtUtc]) AS [Cutoff]) h
                WHERE payment.[Kind] = 0 AND payment.[Amount] > 0
                  AND (payment.[CombinedInvoiceN] IS NULL OR EXISTS (SELECT 1 FROM [InvoiceReceipts] link
                      WHERE link.[InvoiceN] = payment.[CombinedInvoiceN] AND link.[DocumentN] = sale.[N]
                        AND link.[OrderN] = payment.[OrderN] AND link.[IsCancelled] = 0))
                  AND NOT EXISTS (SELECT 1 FROM [Documents] other
                      WHERE other.[OrderN] = sale.[OrderN] AND other.[N] <> sale.[N]
                        AND other.[DocumentTypeN] = 1 AND other.[Direction] = 2 AND other.[IsCancelled] = 0)
                  AND (payment.[SubmissionId] = COALESCE(sale.[OriginalSubmissionId], sale.[SubmissionId])
                    OR payment.[RecordedAtUtc] > h.[Cutoff]
                    OR (sale.[PaidAtIssue] > 0
                      AND NOT EXISTS (SELECT 1 FROM [OrderPayments] splitEntry
                          WHERE splitEntry.[OrderN] = payment.[OrderN] AND splitEntry.[Kind] = 3
                            AND splitEntry.[RecordedAtUtc] <= h.[Cutoff])
                      AND payment.[Amount] > -COALESCE((
                          SELECT SUM(movement.[Amount])
                          FROM [OrderPayments] movement
                          LEFT JOIN [OrderPayments] parent ON parent.[N] = movement.[ReversesN]
                              AND parent.[OrderN] = movement.[OrderN]
                          LEFT JOIN [OrderPayments] grandparent ON grandparent.[N] = parent.[ReversesN]
                              AND grandparent.[OrderN] = parent.[OrderN]
                          WHERE movement.[OrderN] = payment.[OrderN] AND movement.[Kind] IN (1, 2)
                            AND movement.[RecordedAtUtc] <= h.[Cutoff]
                            AND (movement.[ReversesN] = payment.[N] OR parent.[ReversesN] = payment.[N]
                              OR grandparent.[ReversesN] = payment.[N])), 0)));
                ');
                """);

            // Only a unique full refund after a single credit can be inferred without
            // an explicit choice. Both dates and recording timestamps must agree.
            migrationBuilder.Sql("""
                EXEC(N'
                UPDATE refund
                SET [SettlementDocumentN] = credit.[N]
                FROM [OrderPayments] refund
                JOIN [OrderPayments] original ON original.[N] = refund.[ReversesN]
                    AND original.[OrderN] = refund.[OrderN] AND original.[Kind] = 0
                    AND original.[Amount] >= -refund.[Amount]
                    AND original.[PaidOn] <= refund.[PaidOn]
                    AND original.[RecordedAtUtc] <= refund.[RecordedAtUtc]
                JOIN [Documents] credit ON credit.[OrderN] = refund.[OrderN]
                    AND credit.[DocumentTypeN] = 2 AND credit.[Direction] = 2 AND credit.[IsCancelled] = 0
                    AND credit.[TotalAmount] = -refund.[Amount]
                    AND credit.[DocumentDate] <= refund.[PaidOn]
                    AND COALESCE(credit.[OriginalCreatedAtUtc], credit.[CreatedAtUtc]) <= refund.[RecordedAtUtc]
                JOIN [Documents] sale ON sale.[N] = credit.[SourceDocumentN]
                    AND sale.[OrderN] = credit.[OrderN] AND sale.[StoreN] = credit.[StoreN]
                    AND sale.[DocumentTypeN] = 1 AND sale.[Direction] = 2 AND sale.[IsCancelled] = 0
                WHERE refund.[Kind] = 2 AND refund.[Amount] < 0
                  AND sale.[StandaloneInvoiceN] IS NULL AND original.[SettlementDocumentN] = sale.[N]
                  AND NOT EXISTS (SELECT 1 FROM [Documents] other
                      WHERE other.[OrderN] = credit.[OrderN] AND other.[N] <> credit.[N]
                        AND other.[DocumentTypeN] = 2 AND other.[Direction] = 2 AND other.[IsCancelled] = 0)
                  AND NOT EXISTS (SELECT 1 FROM [OrderPayments] other
                      WHERE other.[OrderN] = refund.[OrderN] AND other.[N] <> refund.[N] AND other.[Kind] = 2
                        AND other.[PaidOn] >= credit.[DocumentDate] AND other.[RecordedAtUtc] >= COALESCE(credit.[OriginalCreatedAtUtc], credit.[CreatedAtUtc]));
                ');
                """);

            // Follow only known links. A cancellation must be a unique, exact reversal.
            migrationBuilder.Sql("""
                EXEC(N'
                UPDATE adjustment
                SET [SettlementDocumentN] = original.[SettlementDocumentN]
                FROM [OrderPayments] adjustment
                JOIN [OrderPayments] original ON original.[N] = adjustment.[ReversesN]
                    AND original.[OrderN] = adjustment.[OrderN] AND original.[N] < adjustment.[N]
                WHERE adjustment.[Kind] = 1 AND original.[SettlementDocumentN] IS NOT NULL
                  AND ((original.[Kind] = 0 AND adjustment.[Amount] < 0 AND -adjustment.[Amount] <= original.[Amount])
                    OR (original.[Kind] = 2 AND adjustment.[Amount] > 0 AND adjustment.[Amount] <= -original.[Amount]));

                UPDATE counterentry
                SET [SettlementDocumentN] = adjustment.[SettlementDocumentN]
                FROM [OrderPayments] counterentry
                JOIN [OrderPayments] adjustment ON adjustment.[N] = counterentry.[ReversesN]
                    AND adjustment.[OrderN] = counterentry.[OrderN] AND adjustment.[N] < counterentry.[N]
                WHERE counterentry.[Kind] = 1 AND adjustment.[Kind] = 1 AND counterentry.[Amount] = -adjustment.[Amount]
                  AND adjustment.[SettlementDocumentN] IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM [OrderPayments] other WHERE other.[ReversesN] = counterentry.[N]
                      OR other.[ReversesN] = adjustment.[N] AND other.[N] <> counterentry.[N]);
                ');
                """);

            migrationBuilder.CreateIndex(
                name: "IX_OrderPayments_SettlementDocumentN",
                table: "OrderPayments",
                column: "SettlementDocumentN");

            migrationBuilder.AddForeignKey(
                name: "FK_OrderPayments_Documents_SettlementDocumentN",
                table: "OrderPayments",
                column: "SettlementDocumentN",
                principalTable: "Documents",
                principalColumn: "N",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [OrderPayments] WHERE [SettlementDocumentN] IS NOT NULL)
                    THROW 51000, 'Payment settlement document links must be preserved.', 1;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_OrderPayments_Documents_SettlementDocumentN",
                table: "OrderPayments");

            migrationBuilder.DropIndex(
                name: "IX_OrderPayments_SettlementDocumentN",
                table: "OrderPayments");

            migrationBuilder.DropColumn(
                name: "SettlementDocumentN",
                table: "OrderPayments");
        }
    }
}
