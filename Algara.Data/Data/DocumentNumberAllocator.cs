using System.Globalization;
using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Data.Data;

/// <summary>
/// For final posting only. The caller must save the documents, lines and history
/// in this same transaction and roll it back if posting fails.
/// </summary>
public sealed class DocumentNumberAllocator(ShopDbContext db)
{
    public async Task<string> AllocateDocumentAsync(int storeN, int documentTypeN, DocumentDirection direction,
        string? suppliedNumber = null, CancellationToken ct = default)
    {
        RequireTransaction();
        if (documentTypeN == DocumentType.Transfer)
            throw new InvalidOperationException("Двата номера за прехвърляне се издават заедно.");
        if (!DocumentType.SupportsDirection(documentTypeN, direction))
            throw new InvalidOperationException("Невалидна посока за вида на стоковия документ.");

        await LockStoreAsync(storeN, documentTypeN, ct);
        if (UseSupplierNumber(direction, suppliedNumber))
        {
            if (documentTypeN is not (DocumentType.Receipt or DocumentType.Credit))
                throw new InvalidOperationException("Номер от доставчик е допустим само за входяща стокова или кредитна разписка.");
            return suppliedNumber!;
        }

        var next = direction == DocumentDirection.Incoming
            ? await AdvanceAsync($"""
                UPDATE [DocumentNumbers] SET [InNumber] = [InNumber] + 1
                OUTPUT INSERTED.[InNumber] AS [Value]
                WHERE [StoreN] = {storeN} AND [InNumber] < {long.MaxValue}
                """, ct)
            : await AdvanceAsync($"""
                UPDATE [DocumentNumbers] SET [OutNumber] = [OutNumber] + 1
                OUTPUT INSERTED.[OutNumber] AS [Value]
                WHERE [StoreN] = {storeN} AND [OutNumber] < {long.MaxValue}
                """, ct);
        return next.ToString(CultureInfo.InvariantCulture);
    }

    public async Task<string> AllocateInvoiceAsync(int companyN, int invoiceTypeN, DocumentDirection direction,
        string? suppliedNumber = null, CancellationToken ct = default)
    {
        RequireTransaction();
        var series = InvoiceNumber.SeriesFor(invoiceTypeN, direction)
            ?? throw new InvalidOperationException("Невалидна посока за вида на фактурния документ.");
        var counter = await db.Database.SqlQuery<int>($"""
            SELECT c.[N] AS [Value]
            FROM [OwnCompanyRegisters] r WITH (HOLDLOCK)
            JOIN [Partners] p WITH (HOLDLOCK) ON p.[N] = r.[CompanyN] AND p.[CompanyPartnerN] = p.[N]
            JOIN [InvoiceNumbers] c WITH (UPDLOCK, HOLDLOCK) ON c.[CompanyN] = p.[N]
            CROSS JOIN [InvoiceTypes] t WITH (HOLDLOCK)
            WHERE r.[N] = {OwnCompanyRegister.SingletonN} AND p.[N] = {companyN}
              AND p.[IsActive] = 1 AND t.[N] = {invoiceTypeN} AND c.[N] = {series}
            """).SingleOrDefaultAsync(ct);
        if (counter != series)
            throw new InvalidOperationException("Проверете собствената фирма, вида на документа и наличието на фактурен брояч.");
        if (UseSupplierNumber(direction, suppliedNumber))
            return suppliedNumber!;

        var issued = series == InvoiceNumber.Issued;
        var limit = issued ? InvoiceNumber.MaxIssuedNumber : long.MaxValue;
        var next = await AdvanceAsync($"""
            UPDATE [InvoiceNumbers] SET [LastNumber] = [LastNumber] + 1
            OUTPUT INSERTED.[LastNumber] AS [Value]
            WHERE [CompanyN] = {companyN} AND [N] = {series} AND [LastNumber] < {limit}
            """, ct);
        return next.ToString(issued ? "D10" : "D", CultureInfo.InvariantCulture);
    }

    public async Task<(string Outgoing, string Incoming)> AllocateTransferAsync(int fromStoreN, int toStoreN,
        CancellationToken ct = default)
    {
        RequireTransaction();
        if (fromStoreN == toStoreN)
            throw new InvalidOperationException("Изберете два различни склада за прехвърляне.");

        // Lock by key in separate statements. Opposite transfers must take the same lock order.
        foreach (var storeN in new[] { Math.Min(fromStoreN, toStoreN), Math.Max(fromStoreN, toStoreN) })
        {
            var source = storeN == fromStoreN;
            var counter = await LockStoreAsync(storeN, DocumentType.Transfer, ct);
            if ((source ? counter.OutNumber : counter.InNumber) == long.MaxValue)
                throw new InvalidOperationException("Броячът на складови документи е изчерпан.");
        }

        // Both keys have been checked and locked. Even a failed UPDATE cannot advance just one side.
        var rows = await db.Database.SqlQuery<TransferNumber>($"""
            UPDATE [DocumentNumbers]
            SET [OutNumber] = [OutNumber] + CASE WHEN [StoreN] = {fromStoreN} THEN 1 ELSE 0 END,
                [InNumber] = [InNumber] + CASE WHEN [StoreN] = {toStoreN} THEN 1 ELSE 0 END
            OUTPUT INSERTED.[StoreN], CASE WHEN INSERTED.[StoreN] = {fromStoreN}
                THEN INSERTED.[OutNumber] ELSE INSERTED.[InNumber] END AS [Number]
            WHERE [StoreN] IN ({fromStoreN}, {toStoreN})
            """).ToArrayAsync(ct);
        return (rows.Single(r => r.StoreN == fromStoreN).Number.ToString(CultureInfo.InvariantCulture),
            rows.Single(r => r.StoreN == toStoreN).Number.ToString(CultureInfo.InvariantCulture));
    }

    private async Task<StoreCounter> LockStoreAsync(int storeN, int typeN, CancellationToken ct) =>
        await db.Database.SqlQuery<StoreCounter>($"""
            SELECT c.[InNumber], c.[OutNumber]
            FROM [OwnCompanyRegisters] r WITH (HOLDLOCK)
            JOIN [Partners] p WITH (HOLDLOCK) ON p.[N] = r.[CompanyN] AND p.[CompanyPartnerN] = p.[N]
            JOIN [Partners] s WITH (HOLDLOCK) ON s.[CompanyPartnerN] = p.[N] AND s.[N] <> p.[N]
            JOIN [DocumentNumbers] c WITH (UPDLOCK, HOLDLOCK) ON c.[StoreN] = s.[N]
            CROSS JOIN [DocumentTypes] t WITH (HOLDLOCK)
            WHERE r.[N] = {OwnCompanyRegister.SingletonN} AND p.[IsActive] = 1 AND s.[IsActive] = 1
              AND c.[StoreN] = {storeN} AND t.[N] = {typeN}
            """).SingleOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("Проверете собственика на склада, вида на документа и наличието на складов брояч.");

    private async Task<long> AdvanceAsync(FormattableString update, CancellationToken ct)
    {
        // Execute the UPDATE ... OUTPUT directly without composing a SELECT around the statement.
        var result = await db.Database.SqlQuery<long>(update).ToArrayAsync(ct);
        return result.Length == 1 ? result[0] : throw new InvalidOperationException("Броячът за този документ е изчерпан.");
    }

    private void RequireTransaction()
    {
        if (db.Database.CurrentTransaction == null)
            throw new InvalidOperationException("Номерът се издава само в транзакцията на документа.");
    }

    private static bool UseSupplierNumber(DocumentDirection direction, string? number)
    {
        if (string.IsNullOrWhiteSpace(number)) return false;
        if (direction != DocumentDirection.Incoming)
            throw new InvalidOperationException("Само за входящ документ може да се въведе номер от доставчик.");
        return true;
    }

    private sealed record StoreCounter(long InNumber, long OutNumber);
    private sealed record TransferNumber(int StoreN, long Number);
}
