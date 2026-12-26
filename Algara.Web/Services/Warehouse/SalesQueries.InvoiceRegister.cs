using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    public async Task<InvoiceRegister?> InvoiceRegisterAsync(string? q, string? method, int page, int pageSize, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company) return null;
        var invoices = db.Invoices.AsNoTracking().Where(i => i.CompanyN == company.N &&
            (i.InvoiceTypeN == InvoiceType.Sale || i.InvoiceTypeN == InvoiceType.Advance && i.Advance != null ||
             i.InvoiceTypeN == InvoiceType.Credit && i.CreditNote != null &&
                i.CreditNote.SourceInvoice.CompanyN == company.N &&
                (i.CreditNote.Document == null || i.CreditNote.Document.Store.Partner.CompanyPartnerN == company.N)) &&
            i.Direction == DocumentDirection.Outgoing && i.Status == "Issued");
        var methods = await MethodFilterAsync(method, invoices.Select(i => i.PaymentMethod), ct);
        if (method == DocumentMethodFilter.Unspecified)
            invoices = invoices.Where(i => string.IsNullOrEmpty(i.PaymentMethod));
        else if (!string.IsNullOrEmpty(method))
            invoices = invoices.Where(i => i.PaymentMethod == method);
        var search = q?.Trim().TrimStart('#', '№', ' ');
        if (search?.Length > 120) search = search[..120];
        if (!string.IsNullOrEmpty(search))
        {
            // JSON_VALUE decodes the Cyrillic escape sequences in the issued snapshot.
            var matches = db.Database.SqlQuery<int>($"""
                SELECT i.N AS [Value] FROM [Invoices] AS i
                WHERE i.CompanyN = {company.N} AND i.Status = N'Issued'
                    AND CHARINDEX({search}, JSON_VALUE(CASE WHEN ISJSON(i.PartnerSnapshot) = 1
                        THEN i.PartnerSnapshot ELSE NULL END, '$.Name') COLLATE Cyrillic_General_CI_AS) > 0
                """);
            // A padded invoice number must not also match an unrelated, shorter order number.
            var reference = !search.StartsWith('0') && long.TryParse(search, out var parsed) && parsed > 0 ? parsed : 0L;
            var orderN = reference <= int.MaxValue ? (int)reference : 0;
            invoices = invoices.Where(i => i.Number.Contains(search) || matches.Contains(i.N) ||
                i.Standalone != null && (i.Standalone.Receipt != null && i.Standalone.Receipt.Number.Contains(search) ||
                    reference != 0 && i.Standalone.Payments.Any(p => p.N == reference)) ||
                reference != 0 && db.InvoiceAdvances.Any(a => a.InvoiceN == i.N &&
                    (a.OrderN == orderN || a.PaymentN == reference)) ||
                db.InvoiceCreditNotes.Any(c => c.InvoiceN == i.N && (c.SourceNumber.Contains(search) ||
                    c.DocumentNumber != null && c.DocumentNumber.Contains(search) ||
                    reference != 0 && (c.OrderN == orderN || c.RefundN == reference))) ||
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
                i.N, i.Number, i.InvoiceDate, i.PartnerSnapshot, i.ActorName, i.TotalAmount, i.PaymentMethod,
                Standalone = i.Standalone == null ? null : new StandaloneRegistration(
                    i.Standalone.Receipt == null ? null : i.Standalone.Receipt.N,
                    i.Standalone.Receipt == null ? null : i.Standalone.Receipt.Number,
                    i.Items.Any(l => !l.IsService), i.Standalone.Payments.Sum(p => p.Amount)),
                HasDeductions = i.Deductions.Any(d => d.Advance.Invoice.CompanyN == company.N),
                IsExternalSale = db.ExternalSaleFiles.Any(f => f.InvoiceN == i.N),
                Credit = i.CreditNote == null ? null : new InvoiceRegisterCredit(i.CreditNote.OrderN,
                    i.CreditNote.SourceInvoiceN, i.CreditNote.SourceNumber, i.CreditNote.DocumentN,
                    i.CreditNote.DocumentNumber, i.CreditNote.RefundN, i.CreditNote.ExternalFile != null),
                Advance = i.Advance == null ? null : new { i.Advance.OrderN, i.Advance.PaymentN },
                Receipts = i.Receipts.Where(r => r.Document.Store.Partner.CompanyPartnerN == company.N)
                    .OrderBy(r => r.DocumentN)
                    .Select(r => new InvoiceRegisterReceipt(r.DocumentN, r.OrderN, r.Number, r.Store)).ToList()
            }).ToListAsync(ct);
        var ids = records.Where(i => i.Advance != null).Select(i => i.Advance!.PaymentN).ToArray();
        var links = await AdvanceLinksAsync(ids, company.N, false, ct);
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
            return new InvoiceRegisterRow(i.N, i.Number, i.InvoiceDate,
                JsonSerializer.Deserialize<InvoiceParty>(i.PartnerSnapshot)?.Name, i.ActorName, i.TotalAmount,
                i.Receipts, i.PaymentMethod, advance, i.HasDeductions, i.Credit, i.IsExternalSale, i.Standalone);
        }).ToList();
        return new(company.SiteName, await WarehouseCutover.ActiveCompanyAsync(db, ct) == company.N,
            search, page, pageSize, count, rows, methods);
    }
}
