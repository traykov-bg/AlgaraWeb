using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    private sealed class CreditReceiptTotal
    {
        public int DocumentN { get; init; }
        public decimal Total { get; init; }
        public decimal PriceIncreases { get; init; }
        public decimal Remaining { get; init; }
    }

    // One row per linked sale, shared by the receipt picker and the waiting queue. A combined
    // invoice has one amount per receipt. Its deductions already include the signed advance credits.
    private IQueryable<CreditReceiptTotal> CreditReceiptTotals(int companyN) =>
        db.Database.SqlQuery<CreditReceiptTotal>($"""
            SELECT r.DocumentN, part.Total, COALESCE(debits.PriceIncreases, 0) AS PriceIncreases,
                   part.Total + COALESCE(notes.Amount, 0) AS Remaining
            FROM InvoiceReceipts r
            JOIN Invoices i ON i.N = r.InvoiceN AND i.CompanyN = {companyN} AND i.Status = N'Issued'
                AND i.Direction = {(int)DocumentDirection.Outgoing} AND i.InvoiceTypeN = {InvoiceType.Sale}
            OUTER APPLY (
                SELECT CAST(SUM(l.TotalAmount) AS decimal(19,2)) AS Amount
                FROM InvoiceItems l
                WHERE l.InvoiceN = r.InvoiceN AND l.ReceiptDocumentN = r.DocumentN
                    AND l.LineType IN ({(int)InvoiceLineType.Sale}, {(int)InvoiceLineType.AdvanceDeduction})
            ) lines
            OUTER APPLY (
                SELECT CAST(SUM(l.TotalAmount) AS decimal(19,2)) AS Amount,
                       CAST(SUM(CASE WHEN l.LineType = {(int)InvoiceLineType.Debit} THEN l.TotalAmount ELSE 0 END)
                            AS decimal(19,2)) AS PriceIncreases
                FROM InvoiceDetails dn
                JOIN Invoices n ON n.N = dn.InvoiceN AND n.CompanyN = {companyN} AND n.Status = N'Issued'
                    AND n.InvoiceTypeN = {InvoiceType.Debit} AND n.Direction = {(int)DocumentDirection.Outgoing}
                JOIN InvoiceItems l ON l.InvoiceN = dn.InvoiceN
                    AND l.LineType IN ({(int)InvoiceLineType.Debit}, {(int)InvoiceLineType.AdditionalService})
                WHERE dn.InvoiceTypeN = {InvoiceType.Debit} AND dn.SourceInvoiceN = r.InvoiceN
                    AND dn.DocumentN = r.DocumentN AND dn.OrderN = r.OrderN
            ) debits
            CROSS APPLY (
                SELECT CASE WHEN r.DocumentDate IS NULL THEN i.TotalAmount
                       ELSE COALESCE(lines.Amount, 0) END +
                       COALESCE(debits.Amount, 0) AS Total
            ) part
            OUTER APPLY (
                SELECT CAST(SUM(n.TotalAmount) AS decimal(19,2)) AS Amount
                FROM InvoiceDetails cn
                JOIN Invoices n ON n.N = cn.InvoiceN AND n.CompanyN = {companyN} AND n.Status = N'Issued'
                    AND n.Direction = {(int)DocumentDirection.Outgoing} AND n.InvoiceTypeN = {InvoiceType.Credit}
                JOIN Documents d ON d.N = cn.DocumentN AND d.Direction = {(int)DocumentDirection.Outgoing}
                WHERE cn.InvoiceTypeN = {InvoiceType.Credit} AND cn.SourceInvoiceN = r.InvoiceN
                    AND d.SourceDocumentN = r.DocumentN
            ) notes
            WHERE r.IsCancelled = 0
            """);

    // Both branches return one row per actual correction. Keep the queue, its counts and all
    // contextual links on the same projection, with the filters and pagination applied in SQL.
    private IQueryable<CreditNoteLink> CreditSources(int companyN, bool active)
    {
        var candidates = db.Database.SqlQuery<CreditNoteLink>($"""
            SELECT s.DocumentN, s.DocumentNumber, s.SaleN, s.SaleNumber, s.RefundN, s.PaymentN,
                   s.OrderN, s.[Date], s.Amount, s.Reason, s.Store, s.ItemName, s.Quantity,
                   JSON_VALUE(i.PartnerSnapshot, '$.Name') COLLATE Cyrillic_General_CI_AS AS Recipient,
                   i.N AS SourceInvoiceN, i.Number AS SourceNumber, n.N AS NoteN, n.Number AS NoteNumber,
                   CASE
                     WHEN n.N IS NOT NULL AND EXISTS (SELECT 1 FROM ExternalCreditNoteFiles f WHERE f.InvoiceN = n.N)
                         THEN N'Външно кредитно известие'
                     WHEN n.N IS NOT NULL THEN N'Издадено известие'
                     WHEN i.N IS NULL THEN N'Без фактура'
                     WHEN s.Included = 1 THEN {CreditNoteLink.Included}
                     WHEN s.Amount = 0 THEN N'Без промяна на стойността'
                     WHEN s.Blocked = 2 THEN N'За проверка · приспаднат аванс'
                     WHEN s.Blocked = 1 OR {active} = 0 OR s.NoteN IS NOT NULL
                          OR s.[Date] < COALESCE(s.ReceiptDate, i.TaxDate) OR s.[Date] > {PaymentRules.Today(clock)}
                          OR i.InvoiceDate > {PaymentRules.Today(clock)} OR i.PayType IS NULL
                          OR (s.RefundN IS NOT NULL AND s.RecordedAtUtc < i.CreatedAtUtc) THEN N'За проверка'
                     WHEN s.Amount > i.TotalAmount + COALESCE((
                              SELECT CAST(SUM(n.TotalAmount) AS decimal(19,2)) FROM InvoiceDetails dn
                              JOIN Invoices n ON n.N = dn.InvoiceN AND n.CompanyN = {companyN} AND n.Status = N'Issued'
                                  AND n.InvoiceTypeN = {InvoiceType.Debit} AND n.Direction = {(int)DocumentDirection.Outgoing}
                              WHERE dn.InvoiceTypeN = {InvoiceType.Debit} AND dn.SourceInvoiceN = i.N
                                  AND i.InvoiceTypeN = {InvoiceType.Sale}
                          ), 0) + COALESCE((
                              SELECT CAST(SUM(c.TotalAmount) AS decimal(19,2)) FROM InvoiceDetails cn
                              JOIN Invoices c ON c.N = cn.InvoiceN AND c.CompanyN = {companyN}
                                  AND c.Direction = {(int)DocumentDirection.Outgoing}
                              WHERE cn.InvoiceTypeN = {InvoiceType.Credit} AND cn.SourceInvoiceN = i.N
                                  AND c.Status = N'Issued'
                          ), 0) THEN N'За проверка · над остатъка'
                     ELSE {CreditNoteLink.Waiting}
                   END AS Status
            FROM (
                SELECT d.N AS DocumentN, d.Number AS DocumentNumber, sale.N AS SaleN, sale.Number AS SaleNumber,
                       NULL AS RefundN, NULL AS PaymentN, d.OrderN, d.DocumentDate AS [Date],
                       d.TotalAmount AS Amount, d.Note AS Reason,
                       COALESCE(JSON_VALUE(d.IssuerSnapshot, '$.Site.SiteName'), site.Name) AS Store,
                       item.Name AS ItemName, CASE WHEN item.ValueOnly = 0 THEN item.Quantity END AS Quantity,
                       r.InvoiceN, cn.InvoiceN AS NoteN, d.CreatedAtUtc AS RecordedAtUtc, r.DocumentDate AS ReceiptDate,
                       CASE WHEN EXISTS (SELECT 1 FROM OPENJSON(r.CreditNumbers) j WHERE j.[value] = d.Number)
                            THEN 1 ELSE 0 END AS Included,
                       CASE WHEN item.Name IS NULL OR NULLIF(LTRIM(RTRIM(d.Note)), N'') IS NULL OR LEN(d.Note) > 1000
                            THEN 1 ELSE 0 END AS Blocked
                FROM Documents d
                JOIN Partners site ON site.N = d.StoreN AND site.CompanyPartnerN = {companyN}
                JOIN Documents sale ON sale.N = d.SourceDocumentN AND sale.StoreN = d.StoreN
                    AND sale.OrderN = d.OrderN AND sale.DocumentTypeN = {DocumentType.Receipt} AND sale.IsCancelled = 0
                    AND sale.Direction = {(int)DocumentDirection.Outgoing}
                LEFT JOIN InvoiceReceipts r ON r.DocumentN = sale.N AND r.OrderN = d.OrderN AND r.IsCancelled = 0
                LEFT JOIN InvoiceDetails cn ON cn.DocumentN = d.N AND cn.SourceInvoiceN = r.InvoiceN
                    AND cn.InvoiceTypeN = {InvoiceType.Credit} AND cn.IsCancelled = 0
                OUTER APPLY (SELECT TOP (1) t.Name, t.Quantity, t.ValueOnly
                             FROM DocumentItems t WHERE t.DocumentN = d.N ORDER BY t.N) item
                WHERE d.DocumentTypeN = {DocumentType.Credit} AND d.IsCancelled = 0 AND d.Direction = {(int)DocumentDirection.Outgoing}
                UNION ALL
                SELECT NULL, NULL, NULL, NULL, p.N, a.PaymentN, p.OrderN, p.PaidOn,
                       -p.Amount, p.Note, NULL, NULL, NULL, a.InvoiceN, cn.InvoiceN, p.RecordedAtUtc, NULL, 0,
                       CASE WHEN EXISTS (SELECT 1 FROM InvoiceItems x
                                        JOIN InvoiceItems origin ON origin.N = x.SourceInvoiceItemN
                                        WHERE x.LineType = {(int)InvoiceLineType.AdvanceDeduction} AND x.IsCancelled = 0
                                          AND origin.InvoiceN = a.InvoiceN)
                            THEN 2
                            WHEN EXISTS (SELECT 1 FROM OrderPayments t
                                   WHERE t.OrderN = p.OrderN AND t.Kind = {(int)PaymentEntryKind.Allocation}
                                     AND t.CombinedInvoiceN IS NULL)
                              OR -(SELECT SUM(t.Amount) FROM OrderPayments t WHERE t.ReversesN = a.PaymentN
                                   AND t.Kind = {(int)PaymentEntryKind.Refund}) > original.Amount
                            THEN 1 ELSE 0 END
                FROM OrderPayments p
                JOIN InvoiceDetails a ON a.PaymentN = p.ReversesN AND a.OrderN = p.OrderN
                    AND a.InvoiceTypeN = {InvoiceType.Advance} AND a.IsCancelled = 0
                JOIN OrderPayments original ON original.N = a.PaymentN AND original.Kind = {(int)PaymentEntryKind.Receipt}
                LEFT JOIN InvoiceDetails cn ON cn.PaymentN = p.N AND cn.SourceInvoiceN = a.InvoiceN
                    AND cn.InvoiceTypeN = {InvoiceType.Credit} AND cn.IsCancelled = 0
                WHERE p.Kind = {(int)PaymentEntryKind.Refund} AND p.Amount < 0
            ) s
            LEFT JOIN Invoices i ON i.N = s.InvoiceN AND i.CompanyN = {companyN} AND i.Status = N'Issued'
                AND i.Direction = {(int)DocumentDirection.Outgoing}
                AND i.InvoiceTypeN = CASE WHEN s.DocumentN IS NULL THEN {InvoiceType.Advance} ELSE {InvoiceType.Sale} END
            LEFT JOIN Invoices n ON n.N = s.NoteN AND n.CompanyN = {companyN} AND n.Status = N'Issued'
                AND n.Direction = {(int)DocumentDirection.Outgoing} AND n.InvoiceTypeN = {InvoiceType.Credit}
            WHERE s.InvoiceN IS NULL OR i.N IS NOT NULL
            """);
        // Use the same signed adjustments as the advance picker and issuance preview.
        var ledger = EffectiveOrderPayments();
        var disputed = ledger.Where(t => t.ReversesN.HasValue &&
            (t.Kind != PaymentEntryKind.Refund || ledger.Any(x => x.ReversesN == t.N)));
        return from c in candidates
               join part in CreditReceiptTotals(companyN) on c.SaleN equals part.DocumentN into parts
               from p in parts.DefaultIfEmpty()
               select new CreditNoteLink
               {
                   DocumentN = c.DocumentN, DocumentNumber = c.DocumentNumber, SaleN = c.SaleN, SaleNumber = c.SaleNumber,
                   RefundN = c.RefundN, PaymentN = c.PaymentN, OrderN = c.OrderN, Date = c.Date, Amount = c.Amount,
                   Reason = c.Reason, Store = c.Store, ItemName = c.ItemName, Quantity = c.Quantity, Recipient = c.Recipient,
                   SourceInvoiceN = c.SourceInvoiceN, SourceNumber = c.SourceNumber, NoteN = c.NoteN, NoteNumber = c.NoteNumber,
                   Status = c.Status == CreditNoteLink.Waiting && c.PaymentN != null && disputed.Any(t => t.ReversesN == c.PaymentN)
                       ? "За проверка" : c.Status == CreditNoteLink.Waiting && c.SaleN != null && c.Amount > p!.Remaining
                       ? "За проверка · над остатъка" : c.Status
               };
    }

    public async Task<CreditNotesPage?> CreditNotesAsync(int? orderN, string? q, string? state,
        int page, int pageSize, CancellationToken ct)
    {
        if (state is "invoices" or "advances")
        {
            var invoices = await CreditInvoiceSourcesAsync(state == "advances", orderN, q, page, pageSize, ct);
            return invoices == null ? null : CreditNotesPage.FromInvoices(invoices);
        }
        if (await CompanyAsync(ct) is not { } company ||
            await WarehouseCutover.ActiveCompanyAsync(db, ct) != company.N) return null;
        var sources = CreditSources(company.N, true);
        if (orderN.HasValue) sources = sources.Where(s => s.OrderN == orderN);
        var search = q?.Trim().TrimStart('#', '№', ' ');
        if (search?.Length > 120) search = search[..120];
        if (!string.IsNullOrEmpty(search))
        {
            long.TryParse(search, out var number);
            sources = sources.Where(s => s.OrderN == number || s.RefundN == number || s.PaymentN == number ||
                s.DocumentNumber != null && s.DocumentNumber.Contains(search) ||
                s.SaleNumber != null && s.SaleNumber.Contains(search) ||
                s.SourceNumber != null && s.SourceNumber.Contains(search) ||
                s.NoteNumber != null && s.NoteNumber.Contains(search) ||
                s.Recipient != null && s.Recipient.Contains(search) ||
                s.ItemName != null && s.ItemName.Contains(search) ||
                s.Reason != null && s.Reason.Contains(search));
        }
        if (state == "receipts") sources = sources.Where(s => s.DocumentN.HasValue);
        if (state == "refunds") sources = sources.Where(s => s.RefundN.HasValue);
        var singleType = state is "receipts" or "refunds";
        var total = singleType ? (int?)null : await sources.CountAsync(ct);
        var waiting = sources.Where(s => s.Status == CreditNoteLink.Waiting);
        var pending = await waiting.CountAsync(ct);
        var all = state == "all";
        var count = all ? total!.Value : pending;
        pageSize = ReportPager.Normalize(pageSize);
        page = Math.Clamp(page, 1, ReportPager.PageCount(count, pageSize));
        var rows = await (all ? sources : waiting).OrderByDescending(s => s.Date)
            .ThenByDescending(s => s.DocumentN).ThenByDescending(s => s.RefundN)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new(company.SiteName, orderN, search, state ?? "waiting", page, pageSize, count, rows,
            singleType ? null : pending, total);
    }

    private async Task<IQueryable<CreditNoteLink>?> ContextCreditsAsync(CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company) return null;
        return CreditSources(company.N, await WarehouseCutover.ActiveCompanyAsync(db, ct) == company.N);
    }

    public async Task<List<CreditNoteLink>> InvoiceCreditLinksAsync(int invoiceN, CancellationToken ct, bool all = false)
    {
        if (await ContextCreditsAsync(ct) is not { } sources) return [];
        return await sources.Where(s => s.SourceInvoiceN == invoiceN &&
                (all || s.Status == CreditNoteLink.Waiting || s.NoteN != null))
            .OrderBy(s => s.Date).ThenBy(s => s.DocumentN).ThenBy(s => s.RefundN).ToListAsync(ct);
    }

    public async Task<Dictionary<int, CreditNoteLink>> DocumentCreditLinksAsync(IEnumerable<int> documentNs, CancellationToken ct)
    {
        var ids = documentNs.Distinct().ToArray();
        if (ids.Length == 0 || await ContextCreditsAsync(ct) is not { } sources) return [];
        return await sources.Where(s => s.DocumentN.HasValue && ids.Contains(s.DocumentN.Value))
            .ToDictionaryAsync(s => s.DocumentN!.Value, ct);
    }

    public async Task<Dictionary<long, CreditNoteLink>> RefundCreditLinksAsync(IEnumerable<long> refundNs, CancellationToken ct)
    {
        var ids = refundNs.Distinct().ToArray();
        if (ids.Length == 0 || await ContextCreditsAsync(ct) is not { } sources) return [];
        return await sources.Where(s => s.RefundN.HasValue && ids.Contains(s.RefundN.Value))
            .ToDictionaryAsync(s => s.RefundN!.Value, ct);
    }
}
