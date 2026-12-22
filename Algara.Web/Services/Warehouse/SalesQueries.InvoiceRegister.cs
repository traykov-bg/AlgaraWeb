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
            i.InvoiceTypeN == InvoiceType.Sale && i.Direction == DocumentDirection.Outgoing && i.Status == "Issued");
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
            int? orderN = !search.StartsWith('0') && int.TryParse(search, out var parsed) ? parsed : null;
            invoices = invoices.Where(i => i.Number.Contains(search) || matches.Contains(i.N) ||
                i.Receipts.Any(r => r.Document.Store.Partner.CompanyPartnerN == company.N &&
                    (r.Number.Contains(search) || r.OrderN == orderN)));
        }

        pageSize = ReportPager.Normalize(pageSize);
        var count = await invoices.CountAsync(ct);
        page = Math.Clamp(page, 1, ReportPager.PageCount(count, pageSize));
        var records = await invoices.OrderByDescending(i => i.InvoiceDate).ThenByDescending(i => i.N)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(i => new
            {
                i.N, i.Number, i.InvoiceDate, i.PartnerSnapshot, i.ActorName, i.TotalAmount, i.PaymentMethod,
                Receipts = i.Receipts.Where(r => r.Document.Store.Partner.CompanyPartnerN == company.N)
                    .OrderBy(r => r.DocumentN)
                    .Select(r => new InvoiceRegisterReceipt(r.DocumentN, r.OrderN, r.Number, r.Store)).ToList()
            }).ToListAsync(ct);
        var rows = records.Select(i => new InvoiceRegisterRow(i.N, i.Number, i.InvoiceDate,
            JsonSerializer.Deserialize<InvoiceParty>(i.PartnerSnapshot)?.Name, i.ActorName, i.TotalAmount, i.Receipts,
            i.PaymentMethod)).ToList();
        return new(company.SiteName, await WarehouseCutover.ActiveCompanyAsync(db, ct) == company.N,
            search, page, pageSize, count, rows, methods);
    }
}
