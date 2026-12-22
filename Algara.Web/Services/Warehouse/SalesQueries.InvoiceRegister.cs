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
            (i.InvoiceTypeN == InvoiceType.Sale || i.InvoiceTypeN == InvoiceType.Advance && i.Advance != null) &&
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
                reference != 0 && db.InvoiceAdvances.Any(a => a.InvoiceN == i.N &&
                    (a.OrderN == orderN || a.PaymentN == reference)) ||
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
                HasDeductions = i.Deductions.Any(d => d.Advance.Invoice.CompanyN == company.N),
                Advance = i.Advance == null ? null : new InvoiceRegisterAdvance(i.Advance.OrderN, i.Advance.PaymentN,
                    db.InvoiceAdvanceDeductions.Any(d => d.AdvanceInvoiceN == i.N &&
                        d.Invoice.CompanyN == company.N && d.Invoice.Status == "Issued"),
                    i.Advance.Order.Payments.Any(t => t.ReversesN == i.Advance!.PaymentN ||
                        t.Kind == PaymentEntryKind.Allocation)),
                Receipts = i.Receipts.Where(r => r.Document.Store.Partner.CompanyPartnerN == company.N)
                    .OrderBy(r => r.DocumentN)
                    .Select(r => new InvoiceRegisterReceipt(r.DocumentN, r.OrderN, r.Number, r.Store)).ToList()
            }).ToListAsync(ct);
        var rows = records.Select(i => new InvoiceRegisterRow(i.N, i.Number, i.InvoiceDate,
            JsonSerializer.Deserialize<InvoiceParty>(i.PartnerSnapshot)?.Name, i.ActorName, i.TotalAmount, i.Receipts,
            i.PaymentMethod, i.Advance, i.HasDeductions)).ToList();
        return new(company.SiteName, await WarehouseCutover.ActiveCompanyAsync(db, ct) == company.N,
            search, page, pageSize, count, rows, methods);
    }
}
