using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    public async Task<InvoiceRegister?> InvoiceRegisterAsync(string? q, string? method, int page, int pageSize, CancellationToken ct,
        string? kind = null, bool selectDebit = false, string? status = null, bool selectCancellation = false)
    {
        if (await CompanyAsync(ct) is not { } company) return null;
        var invoices = db.Invoices.AsNoTracking().Where(i => i.CompanyN == company.N &&
            (i.InvoiceTypeN == InvoiceType.Sale || i.Details != null &&
                (i.InvoiceTypeN == InvoiceType.Advance ||
                 i.InvoiceTypeN == InvoiceType.Debit && i.Details.SourceInvoice!.CompanyN == company.N &&
                    i.Details.SourceInvoice.Direction == DocumentDirection.Outgoing && i.Details.SourceInvoice.InvoiceTypeN == InvoiceType.Sale &&
                    (i.Details.DocumentN == null || i.Details.SourceInvoice.Receipts.Any(r =>
                        r.DocumentN == i.Details.DocumentN && r.Document.Store.Partner.CompanyPartnerN == company.N)) ||
                 i.InvoiceTypeN == InvoiceType.Credit && i.Details.SourceInvoice!.CompanyN == company.N &&
                    i.Details.SourceInvoice.Direction == DocumentDirection.Outgoing &&
                    (i.Details.Document == null || i.Details.Document.Store.Partner.CompanyPartnerN == company.N))) &&
            i.Direction == DocumentDirection.Outgoing && (i.Status == "Issued" || i.Status == "Cancelled"));
        var cancellations = CancellationEvents(company.N);
        if (selectDebit || selectCancellation || status == "live")
            invoices = invoices.Where(i => i.Status == "Issued");
        else if (status == "cancelled")
            invoices = invoices.Where(i => i.Status == "Cancelled");
        else if (status == "replacement")
            invoices = invoices.Where(i => cancellations.Any(c => c.ReplacementN == i.N));
        var type = kind switch
        {
            "sale" => InvoiceType.Sale, "advance" => InvoiceType.Advance,
            "credit" => InvoiceType.Credit, "debit" => InvoiceType.Debit, _ => 0
        };
        if (type != 0) invoices = invoices.Where(i => i.InvoiceTypeN == type);
        var methods = await MethodFilterAsync(method, invoices.Select(i => i.PaymentMethod), ct);
        if (method == DocumentMethodFilter.Unspecified)
            invoices = invoices.Where(i => string.IsNullOrEmpty(i.PaymentMethod));
        else if (!string.IsNullOrEmpty(method))
            invoices = invoices.Where(i => i.PaymentMethod == method);
        var search = q?.Trim().TrimStart('#', '№', ' ');
        if (search?.Length > 120) search = search[..120];
        var orderN = 0;
        if (!string.IsNullOrEmpty(search))
        {
            // JSON_VALUE decodes the Cyrillic escape sequences in the issued snapshot.
            var matches = db.Database.SqlQuery<int>($"""
                SELECT i.N AS [Value] FROM [Invoices] AS i
                WHERE i.CompanyN = {company.N} AND i.Status IN (N'Issued', N'Cancelled')
                    AND (CHARINDEX({search}, JSON_VALUE(CASE WHEN ISJSON(i.PartnerSnapshot) = 1
                        THEN i.PartnerSnapshot ELSE NULL END, '$.Name') COLLATE Cyrillic_General_CI_AS) > 0
                        OR CHARINDEX({search}, JSON_VALUE(CASE WHEN ISJSON(i.PartnerSnapshot) = 1
                            THEN i.PartnerSnapshot ELSE NULL END, '$.RegistrationNumber')) > 0)
                """);
            // A padded invoice number must not also match an unrelated, shorter order number.
            var reference = !search.StartsWith('0') && long.TryParse(search, out var parsed) && parsed > 0 ? parsed : 0L;
            orderN = reference <= int.MaxValue ? (int)reference : 0;
            invoices = invoices.Where(i => i.Number.Contains(search) || matches.Contains(i.N) ||
                !selectDebit && cancellations.Any(c =>
                    c.InvoiceN == i.N && (c.Replacement != null && c.Replacement.Number.Contains(search) ||
                        c.Retained != null && c.Retained.Number.Contains(search)) ||
                    (c.ReplacementN == i.N || c.RetainedN == i.N) && c.Invoice.Number.Contains(search)) ||
                selectDebit && i.Items.Any(l => l.LineType == InvoiceLineType.Sale && l.Name.Contains(search)) ||
                i.Standalone != null && (i.Standalone.Receipt != null && i.Standalone.Receipt.Number.Contains(search) ||
                    reference != 0 && db.StandalonePayments.Any(p => p.N == reference &&
                        (p.StandaloneInvoice.LedgerN ?? p.InvoiceN) == (i.Standalone.LedgerN ?? i.N))) ||
                i.Details != null && (i.Details.SourceNumber != null && i.Details.SourceNumber.Contains(search) ||
                    i.Details.DocumentNumber != null && i.Details.DocumentNumber.Contains(search) ||
                    reference != 0 && (i.Details.OrderN == orderN || i.Details.PaymentN == reference)) ||
                i.Receipts.Any(r => r.Document.Store.Partner.CompanyPartnerN == company.N &&
                    (r.Number.Contains(search) || orderN != 0 && r.OrderN == orderN)));
        }

        pageSize = ReportPager.Normalize(pageSize);
        var count = await invoices.CountAsync(ct);
        page = Math.Clamp(page, 1, ReportPager.PageCount(count, pageSize));
        var records = await invoices.OrderByDescending(i => i.InvoiceDate).ThenByDescending(i => i.N)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(i => new
            {
                i.N, i.Number, i.InvoiceDate, i.Status, i.PartnerSnapshot, i.ActorName, i.TotalAmount, i.PaymentMethod,
                Standalone = i.Standalone == null ? null : new StandaloneRegistration(
                    i.Standalone.Receipt == null ? null : i.Standalone.Receipt.N,
                    i.Standalone.Receipt == null ? null : i.Standalone.Receipt.Number,
                    i.Items.Any(l => l.LineType == InvoiceLineType.Sale && !l.IsService),
                    db.StandalonePayments.Where(p => (p.StandaloneInvoice.LedgerN ?? p.InvoiceN) ==
                        (i.Standalone.LedgerN ?? i.N)).Sum(p => p.Amount), i.Standalone.DebitedAmount),
                HasDeductions = i.Items.Any(l => l.LineType == InvoiceLineType.AdvanceDeduction &&
                    l.SourceInvoiceItem!.Invoice.CompanyN == company.N),
                IsExternalSale = db.ExternalSaleFiles.Any(f => f.InvoiceN == i.N),
                Debit = i.InvoiceTypeN != InvoiceType.Debit || i.Details == null ? null :
                    new InvoiceRegisterDebit(i.Details.SourceInvoiceN!.Value, i.Details.SourceNumber!,
                        i.Details.OrderN, i.Details.Document != null && i.Details.Document.IsCancelled ? null : i.Details.DocumentN,
                        i.Details.DocumentNumber),
                Credit = i.InvoiceTypeN != InvoiceType.Credit || i.Details == null ? null :
                    new InvoiceRegisterCredit(i.Details.OrderN!.Value, i.Details.SourceInvoiceN!.Value,
                        i.Details.SourceNumber!, i.Details.DocumentN, i.Details.DocumentNumber,
                        i.Details.PaymentN, i.Details.CreditFile != null),
                Advance = i.InvoiceTypeN != InvoiceType.Advance || i.Details == null ? null :
                    new { OrderN = i.Details.OrderN!.Value, PaymentN = i.Details.PaymentN!.Value },
                Receipts = i.Receipts.Where(r => r.Document.Store.Partner.CompanyPartnerN == company.N)
                    .OrderBy(r => r.DocumentN)
                    .Select(r => new InvoiceRegisterReceipt(r.DocumentN, r.OrderN, r.Number, r.Store, r.Document.IsCancelled)).ToList()
            }).ToListAsync(ct);
        var pageIds = records.Select(i => i.N).ToArray();
        var changes = await cancellations
            .Where(c => pageIds.Contains(c.InvoiceN) || c.ReplacementN.HasValue && pageIds.Contains(c.ReplacementN.Value)
                || c.RetainedN.HasValue && pageIds.Contains(c.RetainedN.Value))
            .Select(c => new
            {
                c.InvoiceN, c.ReplacementN, c.RetainedN,
                Original = new WarehouseOption(c.InvoiceN, c.Invoice.Number),
                Replacement = c.Replacement == null ? null : new WarehouseOption(c.Replacement.N, c.Replacement.Number),
                Retained = c.Retained == null ? null : new WarehouseOption(c.Retained.N, c.Retained.Number)
            }).ToListAsync(ct);
        var ids = records.Where(i => i.Advance != null && i.Status == "Issued").Select(i => i.Advance!.PaymentN).ToArray();
        var links = await AdvanceLinksAsync(ids, company.N, false, ct);
        var saleIds = records.Where(i => i.Standalone != null || i.Receipts.Count != 0).Select(i => i.N).ToArray();
        var debits = (await Debits(company.N).Where(d => saleIds.Contains(d.SourceInvoiceN!.Value))
            .OrderByDescending(d => d.InvoiceN)
            .Select(d => new { SourceInvoiceN = d.SourceInvoiceN!.Value, Link = new DebitLink(d.InvoiceN, d.Invoice.Number,
                d.Invoice.InvoiceDate, d.Invoice.TotalAmount, d.OrderN, d.DocumentN, d.DocumentNumber) })
            .ToListAsync(ct)).ToLookup(d => d.SourceInvoiceN, d => d.Link);
        var rows = records.Select(i =>
        {
            InvoiceRegisterAdvance? advance = null;
            if (i.Advance is { } a)
            {
                var link = links.GetValueOrDefault(a.PaymentN);
                advance = new(a.OrderN, a.PaymentN, link?.Deducted ?? false, link?.NeedsReview ?? true, link?.FullyCredited ?? false)
                {
                    IsExternal = link?.IsExternal == true
                };
            }
            var cancel = changes.FirstOrDefault(c => c.InvoiceN == i.N);
            var prior = changes.FirstOrDefault(c => c.ReplacementN == i.N);
            var parts = i.Receipts.Where(r => !string.IsNullOrEmpty(search) &&
                (r.Number.Contains(search) || r.OrderN == orderN)).Select(r => (int?)r.DocumentN).ToHashSet();
            return new InvoiceRegisterRow(i.N, i.Number, i.InvoiceDate,
                JsonSerializer.Deserialize<InvoiceParty>(i.PartnerSnapshot)?.Name, i.ActorName, i.TotalAmount,
                i.Receipts, i.PaymentMethod, advance, i.HasDeductions, i.Credit, i.IsExternalSale, i.Standalone)
            {
                Cancelled = i.Status == "Cancelled",
                Original = prior?.Original,
                Replacement = cancel?.Replacement,
                Retained = cancel?.Retained,
                HasHistory = cancel != null || prior != null || changes.Any(c => c.RetainedN == i.N),
                Debit = i.Debit,
                Debits = debits[i.N].Where(d => parts.Count == 0 || parts.Contains(d.ReceiptN)).ToList()
            };
        }).ToList();
        return new(company.SiteName, await WarehouseCutover.ActiveCompanyAsync(db, ct) == company.N,
            search, page, pageSize, count, rows, methods) {
            Kind = kind, SelectDebit = selectDebit, SelectCancellation = selectCancellation, Status = status
        };
    }
}
