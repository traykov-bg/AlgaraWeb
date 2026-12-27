using System.Globalization;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed class SupplierReturnQueries(ShopDbContext db, TimeProvider clock)
{
    private Task<Partner?> CompanyAsync(CancellationToken ct) =>
        db.OwnCompanyRegisters.AsNoTracking().Where(r => r.N == OwnCompanyRegister.SingletonN &&
            r.Company != null && r.Company.IsActive && r.Company.CompanyPartnerN == r.CompanyN)
            .Select(r => r.Company).SingleOrDefaultAsync(ct);

    private IQueryable<Document> Deliveries(int companyN) => db.ActiveDocuments.AsNoTracking().Where(d =>
        d.DocumentTypeN == DocumentType.Receipt && d.Direction == DocumentDirection.Incoming &&
        d.PartnerN != null && d.Store.Partner.CompanyPartnerN == companyN);

    internal static Task<bool> DuplicateAsync(ShopDbContext db, int companyN, int supplierN, string number, CancellationToken ct) =>
        db.Documents.AnyAsync(d => d.Direction == DocumentDirection.Incoming && d.DocumentTypeN == DocumentType.Credit &&
            d.IsSupplierNumber && d.Number == number && d.Partner!.CompanyPartnerN == supplierN &&
            d.Store.Partner.CompanyPartnerN == companyN, ct);

    private async Task<bool> LoadDeliveryAsync(SupplierReturnPage page, CancellationToken ct)
    {
        var input = page.Input;
        var delivery = await Deliveries(input.CompanyN).Include(d => d.Store).ThenInclude(s => s.Partner)
            .Include(d => d.Partner).ThenInclude(p => p!.Company)
            .Include(d => d.Items.OrderBy(i => i.N)).SingleOrDefaultAsync(d => d.N == input.DeliveryN, ct);
        if (delivery == null) return false;
        page.Delivery = delivery;
        var adjustment = await SupplierBalances.DeliveryAdjustments(db).Where(r => r.DocumentN == delivery.N)
            .Select(r => r.Amount).SingleOrDefaultAsync(ct);
        page.Paid = await db.SupplierPayments.Where(p => p.DocumentN == delivery.N).SumAsync(p => p.Amount, ct);
        page.Due = delivery.TotalAmount + adjustment - page.Paid;
        return true;
    }

    public async Task<SupplierReturnPage?> FormAsync(SupplierReturnInput input, bool initial, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company || !initial && input.CompanyN != company.N) return null;
        var page = new SupplierReturnPage { Company = company.SiteName, Today = PaymentRules.Today(clock), Input = input };
        if (initial)
        {
            input.CompanyN = company.N;
            input.SubmissionId = Guid.NewGuid();
        }
        if (input.DeliveryN == 0 && initial)
        {
            var choices = await Deliveries(company.N).Where(d => d.Store.Partner.IsActive)
                .OrderByDescending(d => d.PostedOn).ThenByDescending(d => d.N)
                .Select(d => new { d.N, d.Number, d.DocumentDate, d.Partner!.SiteName, Store = d.Store.Partner.SiteName })
                .ToListAsync(ct);
            page.Choices = choices.Select(d => new SupplierChoice(d.N,
                $"№{d.Number} · {d.SiteName} · {d.Store} · {d.DocumentDate:dd.MM.yyyy}")).ToList();
            return page;
        }
        if (!await LoadDeliveryAsync(page, ct)) return null;
        var doc = page.Delivery;
        if (!doc.Store.Partner.IsActive || doc.Partner?.Company is not { IsActive: true } supplier ||
            supplier.N == company.N || supplier.N != supplier.CompanyPartnerN) return null;

        var ids = doc.Items.Select(i => i.N).ToArray();
        var purchases = await SupplierLineBalances.UsedAsync(db, company.N, ids, ct);
        var billed = await SupplierLineBalances.Billed(db, company.N).Where(i => ids.Contains(i.DocumentItemN!.Value))
            .OrderBy(i => i.N).ToListAsync(ct);
        var invoiceIds = billed.Select(i => i.InvoiceN).Distinct().ToArray();
        var numbers = await db.Invoices.Where(i => invoiceIds.Contains(i.N) && i.PartnerN == supplier.N)
            .ToDictionaryAsync(i => i.N, i => i.Number, ct);
        if (invoiceIds.Length != numbers.Count) return null;
        var billedAmounts = await SupplierLineBalances.BilledAsync(db, company.N, billed, null, ct);
        var products = doc.Items.Select(i => i.ProductN).Distinct().ToArray();
        var positions = await db.StoreStocks.AsNoTracking().Where(s => s.StoreN == doc.StoreN &&
            products.Contains(s.ProductN)).ToDictionaryAsync(s => (s.ProductN, s.VariantN), ct);
        var site = doc.Store.IncludeInAvailability && await WarehouseAvailability.ActiveCompanyAsync(db, ct) == company.N
            ? await WarehouseAvailability.FreeAsync(db, company.N, products, clock.GetUtcNow().UtcDateTime, ct) : null;
        var gross = SupplierInvoiceRules.GrossByItem(doc);
        if (gross == null) { page.Error = SupplierInvoiceRules.Stale; return page; }
        var byLine = billed.ToLookup(i => i.DocumentItemN!.Value);
        foreach (var item in doc.Items)
        {
            var key = (item.ProductN, item.VariantN);
            var stock = positions.GetValueOrDefault(key);
            var free = (stock?.Quantity ?? 0) - (stock?.ReservedQuantity ?? 0);
            var limit = Math.Min(free, site?.GetValueOrDefault(key) ?? free);
            void Add(SupplierInvoiceSource source, InvoiceItem? invoice)
            {
                if (!SupplierLineBalances.Valid(source)) page.Error = SupplierInvoiceRules.Stale;
                if (source.Remaining <= 0) return;
                page.Options.Add(new(item.N, invoice?.N, invoice == null ? null : numbers[invoice.InvoiceN],
                    source, stock?.N ?? 0, stock?.Quantity ?? 0, stock?.ReservedQuantity ?? 0, limit,
                    stock?.StockValue ?? 0, stock?.RowVersion ?? []));
            }
            var unbilled = SupplierLineBalances.Unbilled(doc, item, gross[item.N], purchases.GetValueOrDefault(item.N));
            page.Unbilled += unbilled.Remaining;
            Add(unbilled, null);
            foreach (var row in byLine[item.N]) Add(billedAmounts[row.N], row);
        }
        if (page.Options.Count == 0) page.Error = "Всички бройки по доставката вече са върнати.";
        if (page.Options.Count > 1024) page.Error = "Тази доставка надхвърля допустимия брой редове за преглед.";
        if (initial)
        {
            input.Rows = page.Options.Select(o => new SupplierReturnRowInput
                { DeliveryItemN = o.DeliveryItemN, InvoiceItemN = o.InvoiceItemN }).ToList();
            return page;
        }
        if (page.Error != null) return page;
        var number = input.Number?.Trim();
        var supplied = !string.IsNullOrEmpty(number);
        if (supplied)
        {
            if (await DuplicateAsync(db, company.N, supplier.N, number!, ct)) page.Error = SupplierReturnRules.Duplicate;
        }
        else
        {
            var last = await db.DocumentNumbers.Where(d => d.StoreN == doc.StoreN)
                .Select(d => (long?)d.InNumber).SingleOrDefaultAsync(ct);
            if (last == null || last == long.MaxValue) page.Error = "Проверете входящия брояч на склада.";
            else number = (last.Value + 1).ToString(CultureInfo.InvariantCulture);
        }
        page.Receipt = new Document
        {
            SourceDocumentN = doc.N, SubmissionId = input.SubmissionId, DocumentTypeN = DocumentType.Credit,
            StoreN = doc.StoreN, PartnerN = doc.PartnerN, Direction = DocumentDirection.Incoming,
            PostedOn = page.Today, DocumentDate = page.Today, PricesIncludeVat = true,
            IsSupplierNumber = supplied, Number = number ?? "",
            IssuerSnapshot = WarehousePostingService.Snapshot(company, doc.Store.Partner),
            PartnerSnapshot = WarehousePostingService.Snapshot(supplier, doc.Partner)
        };
        page.Error ??= SupplierReturnRules.Fill(page);
        return page;
    }

    internal static async Task<List<SupplierReturnLink>> LinksAsync(ShopDbContext db, int companyN,
        int? returnN, int? invoiceN, CancellationToken ct)
    {
        var rows = await db.SupplierReturnLines.Where(r => r.InvoiceItemN != null &&
                r.InvoiceItem!.Invoice.CompanyN == companyN &&
                r.DocumentItem.Document.Store.Partner.CompanyPartnerN == companyN && !r.DocumentItem.Document.IsCancelled &&
                (returnN == null || r.DocumentItem.DocumentN == returnN) &&
                (invoiceN == null || r.InvoiceItem.InvoiceN == invoiceN))
            .Select(r => new { ReturnN = r.DocumentItem.DocumentN, r.DocumentItem.Document.Number,
                r.InvoiceItem!.InvoiceN, InvoiceNumber = r.InvoiceItem.Invoice.Number,
                Qty = -r.DocumentItem.Quantity, Amount = r.NetAmount + r.VatAmount }).ToListAsync(ct);
        if (rows.Count == 0) return [];
        var docs = rows.Select(r => r.ReturnN).Distinct().ToArray();
        var notes = await db.SupplierInvoiceDetails.Where(s => s.ReturnDocumentN != null &&
                docs.Contains(s.ReturnDocumentN.Value) && s.Invoice.CompanyN == companyN)
            .Select(s => new { s.ReturnDocumentN, s.SourceInvoiceN, s.InvoiceN, s.Invoice.Number })
            .ToDictionaryAsync(s => (s.ReturnDocumentN!.Value, s.SourceInvoiceN!.Value), ct);
        return rows.GroupBy(r => new { r.ReturnN, r.Number, r.InvoiceN, r.InvoiceNumber }).Select(g =>
        {
            var note = notes.GetValueOrDefault((g.Key.ReturnN, g.Key.InvoiceN));
            return new SupplierReturnLink(g.Key.ReturnN, g.Key.Number, g.Key.InvoiceN, g.Key.InvoiceNumber,
                g.Sum(r => r.Qty), g.Sum(r => r.Amount), note?.InvoiceN, note?.Number);
        }).ToList();
    }

    public async Task<SupplierReturnPage?> DetailsAsync(int n, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company) return null;
        var receipt = await db.ActiveDocuments.AsNoTracking().Where(d => d.N == n && d.SourceDocumentN != null &&
                d.DocumentTypeN == DocumentType.Credit && d.Direction == DocumentDirection.Incoming &&
                d.Store.Partner.CompanyPartnerN == company.N)
            .Include(d => d.Items.OrderBy(i => i.N)).ThenInclude(i => i.SupplierReturn)
                .ThenInclude(r => r!.InvoiceItem).ThenInclude(i => i!.Invoice)
            .Include(d => d.History.OrderByDescending(h => h.N)).AsSplitQuery().SingleOrDefaultAsync(ct);
        if (receipt == null || receipt.Items.Any(i => i.SupplierReturn == null)) return null;
        var page = new SupplierReturnPage { Company = company.SiteName, Receipt = receipt,
            Input = new() { CompanyN = company.N, DeliveryN = receipt.SourceDocumentN!.Value } };
        if (!await LoadDeliveryAsync(page, ct)) return null;
        page.Links = await LinksAsync(db, company.N, n, null, ct);
        return page;
    }
}
