using System.Text.Json;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed class SupplierInvoiceQueries(ShopDbContext db, TimeProvider clock)
{
    private Task<Partner?> CompanyAsync(CancellationToken ct) =>
        db.OwnCompanyRegisters.AsNoTracking().Where(r => r.N == OwnCompanyRegister.SingletonN &&
            r.Company != null && r.Company.IsActive && r.Company.CompanyPartnerN == r.CompanyN)
            .Select(r => r.Company).SingleOrDefaultAsync(ct);

    private IQueryable<Invoice> Received(int companyN) =>
        db.Invoices.AsNoTracking().Where(i => i.Direction == DocumentDirection.Incoming && i.CompanyN == companyN &&
            i.Status == "Received" && i.InvoiceNumberN == InvoiceNumber.Received && i.Supplier != null);

    private IQueryable<Document> Deliveries(int companyN) =>
        db.ActiveDocuments.AsNoTracking().Where(d => d.DocumentTypeN == DocumentType.Receipt &&
            d.Direction == DocumentDirection.Incoming && d.Store.Partner.CompanyPartnerN == companyN && d.PartnerN != null);

    // Keep the attached binary out of lists, search results and draft comparisons.
    private static IQueryable<SupplierInvoiceLink> Links(IQueryable<Invoice> invoices) =>
        invoices.Select(i => new SupplierInvoiceLink(i.N, i.InvoiceTypeN, i.Number, i.IsSupplierNumber,
            i.InvoiceDate, i.IssuerSnapshot, i.TotalAmount, i.Supplier!.IsExpense, i.Supplier.SourceInvoiceN));

    private static string Name(string json)
    {
        using var snapshot = JsonDocument.Parse(json);
        return snapshot.RootElement.TryGetProperty("SiteName", out var name) ? name.GetString() ?? "" : "";
    }

    private static SupplierInvoiceLink Named(SupplierInvoiceLink link) => link with { Supplier = Name(link.Supplier) };

    public async Task<SupplierInvoiceRegister> RegisterAsync(string? q, int? typeN, int page, CancellationToken ct)
    {
        const int size = 20;
        var model = new SupplierInvoiceRegister { Q = q?.Trim(), TypeN = typeN, Page = 1, Pages = 1 };
        if (await CompanyAsync(ct) is not { } company) return model;
        var invoices = Received(company.N);
        if (typeN is InvoiceType.Sale or InvoiceType.Credit or InvoiceType.Debit)
            invoices = invoices.Where(i => i.InvoiceTypeN == typeN);
        if (model.Q is { Length: > 0 } query)
        {
            var term = query.TrimStart('№', '#').Trim();
            var partners = db.Partners.Where(p => p.SiteName.Contains(term) || p.RegistrationNumber!.Contains(term));
            invoices = invoices.Where(i => i.Number.Contains(term) || i.Supplier!.SourceInvoice!.Number.Contains(term) ||
                partners.Any(p => p.N == i.PartnerN) || i.History.Any(h => h.Action == "SupplierNumber" && h.Details!.Contains(term)));
        }
        model.Count = await invoices.CountAsync(ct);
        model.Pages = Math.Max(1, (model.Count + size - 1) / size);
        model.Page = Math.Clamp(page, 1, model.Pages);
        model.Items = (await Links(invoices.OrderByDescending(i => i.CreatedAtUtc).ThenByDescending(i => i.N)
            .Skip((model.Page - 1) * size).Take(size)).ToListAsync(ct)).Select(Named).ToList();
        return model;
    }

    public async Task<(string FileName, byte[] Contents)?> FileAsync(int n, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company) return null;
        var file = await Received(company.N).Where(i => i.N == n)
            .Select(i => new { i.Supplier!.FileName, i.Supplier.Contents }).SingleOrDefaultAsync(ct);
        return file is { FileName: not null, Contents: not null } ? (file.FileName, file.Contents) : null;
    }

    public async Task<SupplierInvoicePage?> FormAsync(SupplierInvoiceInput input, int? deliveryN,
        int[] selected, bool initial, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company || !initial && input.CompanyN != company.N ||
            input.TypeN is not (InvoiceType.Sale or InvoiceType.Credit or InvoiceType.Debit) ||
            input.SourceN.HasValue != (input.TypeN != InvoiceType.Sale) ||
            input.SourceN.HasValue && input.Expense || input.Rows.Any(r => r == null) ||
            input.ReturnN.HasValue && (input.TypeN != InvoiceType.Credit || input.ReturnN <= 0)) return null;
        var page = new SupplierInvoicePage { Company = company.SiteName, Input = input, Today = PaymentRules.Today(clock) };
        if (initial)
        {
            input.CompanyN = company.N;
            input.SubmissionId = Guid.NewGuid();
            input.Date = page.Today;
            if (input.Expense) input.DueOn = page.Today;
        }
        var deliveries = Deliveries(company.N);
        if (deliveryN.HasValue)
        {
            if (input.SourceN.HasValue || input.Expense) return null;
            var titular = await deliveries.Where(d => d.N == deliveryN).Select(d => d.Partner!.CompanyPartnerN)
                .SingleOrDefaultAsync(ct);
            if (titular == null) return null;
            input.SupplierN = titular.Value;
            selected = [deliveryN.Value];
        }
        if (input.SourceN.HasValue)
        {
            var source = await Links(Received(company.N).Where(i => i.N == input.SourceN &&
                i.InvoiceTypeN == InvoiceType.Sale)).SingleOrDefaultAsync(ct);
            if (source == null) return null;
            page.Original = Named(source);
            var supplierN = await Received(company.N).Where(i => i.N == input.SourceN).Select(i => i.PartnerN).SingleAsync(ct);
            if (!initial && input.SupplierN != supplierN) return null;
            input.SupplierN = supplierN;
        }

        var suppliers = db.CustomerPartners().AsNoTracking().Where(s => s.IsActive && s.N == s.CompanyPartnerN && s.N != company.N);
        if (!input.SourceN.HasValue)
        {
            // Codes and names use different SQL collations. Format the label after the lookup.
            var choices = await suppliers.OrderBy(s => s.SiteName).ThenBy(s => s.N)
                .Select(s => new { s.N, s.SiteName, s.RegistrationNumber, s.Code }).ToListAsync(ct);
            page.Suppliers = choices.Select(s => new SupplierChoice(s.N, s.SiteName + " · " + (s.RegistrationNumber ?? s.Code))).ToList();
        }
        if (input.SupplierN == 0 && initial && !input.SourceN.HasValue)
        {
            if (input.Expense) input.Rows.Add(new());
            return page;
        }
        var supplier = await suppliers.SingleOrDefaultAsync(p => p.N == input.SupplierN, ct);
        if (supplier == null) return null;
        page.Supplier = supplier.SiteName;
        page.Invoice.IssuerSnapshot = WarehousePostingService.Snapshot(supplier, supplier);
        page.Invoice.PartnerSnapshot = WarehousePostingService.Snapshot(company, company);
        var last = await db.InvoiceNumbers.Where(c => c.N == InvoiceNumber.Received && c.CompanyN == company.N)
            .Select(c => (long?)c.LastNumber).SingleOrDefaultAsync(ct);
        if (!last.HasValue) page.Error = "Проверете фирмената номерация за входящи документи в „Служебни регистри“.";
        page.LastNumber = last ?? 0;
        var goods = new Dictionary<int, DocumentItem>();
        var originals = new Dictionary<int, InvoiceItem>();
        if (input.SourceN is int originalN)
        {
            if (input.ReturnN is int returnN)
            {
                if (page.Original!.Expense || await Received(company.N).AnyAsync(i =>
                    i.Supplier!.SourceInvoiceN == originalN && i.Supplier.ReturnDocumentN == returnN, ct)) return null;
                var receipt = await db.ActiveDocuments.AsNoTracking().Where(d => d.N == returnN &&
                    d.DocumentTypeN == DocumentType.Credit && d.Direction == DocumentDirection.Incoming &&
                    d.Store.Partner.CompanyPartnerN == company.N && d.Partner!.CompanyPartnerN == input.SupplierN)
                    .Select(d => new { d.Number, d.DocumentDate }).SingleOrDefaultAsync(ct);
                if (receipt == null) return null;
                page.ReturnNumber = receipt.Number;
                originals = await NoteSourcesAsync(page, originalN, ct, returnN);
                if (page.Sources.Count == 0) return null;
                if (initial)
                {
                    input.Reason = $"Върната стока по кредитна разписка №{receipt.Number}";
                    input.Gross = page.Sources.Sum(s => s.Net + s.Vat);
                    input.Rows = page.Sources.Select(s => new SupplierInvoiceRowInput { N = s.N, Net = s.Net }).ToList();
                }
                else if (input.Date < receipt.DocumentDate)
                    page.Error = "Датата на известието е преди връщането на стоката.";
            }
            else
            {
                originals = await NoteSourcesAsync(page, originalN, ct);
                if (initial) input.Rows = page.Sources.Select(s => new SupplierInvoiceRowInput { N = s.N }).ToList();
            }
        }
        else if (input.Expense)
        {
            if (initial) input.Rows.Add(new());
        }
        else
        {
            goods = await GoodsAsync(page, deliveries.Where(d => d.Partner!.CompanyPartnerN == input.SupplierN),
                selected, initial, ct);
            if (initial)
                input.Rows = page.Sources.Select(s => new SupplierInvoiceRowInput { N = s.N, Quantity = s.Remaining }).ToList();
        }
        if (initial) return page;
        if (!string.IsNullOrWhiteSpace(input.Number))
        {
            var number = input.Number.Trim();
            page.DuplicateN = await db.Invoices.Where(i => i.CompanyN == input.CompanyN && i.PartnerN == input.SupplierN &&
                i.InvoiceTypeN == input.TypeN && i.IsSupplierNumber && i.Number == number)
                .Select(i => (int?)i.N).SingleOrDefaultAsync(ct);
        }
        page.Error ??= SupplierInvoiceRules.Fill(page, goods, originals);
        if (page.Error == null) await SetBalancesAsync(page, true, ct);
        return page;
    }

    private async Task<Dictionary<int, DocumentItem>> GoodsAsync(SupplierInvoicePage page, IQueryable<Document> deliveries,
        int[] selected, bool initial, CancellationToken ct)
    {
        var input = page.Input;
        var posted = SupplierLineBalances.Used(db, input.CompanyN)
            .GroupBy(i => i.ItemN).Select(g => new { N = g.Key, Quantity = g.Sum(i => i.Quantity) });
        var quantities = from row in db.DocumentItems
                         join used in posted on row.N equals used.N into matches
                         from usage in matches.DefaultIfEmpty()
                         where deliveries.Any(d => d.N == row.DocumentN)
                         group new { row, usage } by row.DocumentN into g
                         select new { N = g.Key, Remaining = g.Sum(x => x.row.Quantity - ((int?)x.usage.Quantity ?? 0)) };
        page.Deliveries = await (from doc in deliveries
            join q in quantities on doc.N equals q.N
            where q.Remaining > 0
            orderby doc.DocumentDate descending, doc.N descending
            select new SupplierDeliveryChoice(doc.N, doc.Number, doc.DocumentDate, doc.Store.Partner.SiteName,
                q.Remaining, doc.TotalAmount)).ToListAsync(ct);
        var ids = input.Rows.Select(r => r.N).ToArray();
        page.Selected = initial ? selected.Distinct().Order().ToList() :
            await db.DocumentItems.Where(l => ids.Contains(l.N) && deliveries.Any(d => d.N == l.DocumentN))
                .Select(l => l.DocumentN).Distinct().OrderBy(n => n).ToListAsync(ct);
        if (page.Selected.Count == 0)
        {
            if (!initial) page.Error = SupplierInvoiceRules.Stale;
            return [];
        }
        if (page.Selected.Except(page.Deliveries.Select(d => d.N)).Any()) page.Error = SupplierInvoiceRules.Stale;
        var documents = await deliveries.Where(d => page.Selected.Contains(d.N)).OrderBy(d => d.N)
            .Include(d => d.Store).ThenInclude(s => s.Partner).Include(d => d.Items.OrderBy(r => r.N)).ToListAsync(ct);
        var rows = documents.SelectMany(d => d.Items).ToDictionary(r => r.N);
        var keys = rows.Keys.ToArray();
        var existing = await SupplierLineBalances.UsedAsync(db, input.CompanyN, keys, ct);
        foreach (var doc in documents)
        {
            var gross = SupplierInvoiceRules.GrossByItem(doc);
            if (gross == null)
            {
                page.Error = $"Проверете сумите и редовете на доставка №{doc.Number}.";
                continue;
            }
            foreach (var line in doc.Items)
            {
                var source = SupplierLineBalances.Unbilled(doc, line, gross[line.N], existing.GetValueOrDefault(line.N));
                if (source.Remaining == 0 && initial) continue;
                if (!SupplierLineBalances.Valid(source)) page.Error = SupplierInvoiceRules.Stale;
                page.Sources.Add(source);
            }
        }
        if (!initial)
        {
            if (ids.Except(page.Sources.Select(s => s.N)).Any()) page.Error = SupplierInvoiceRules.Stale;
            page.Sources = page.Sources.Where(s => ids.Contains(s.N)).OrderBy(s => Array.IndexOf(ids, s.N)).ToList();
        }
        return rows;
    }

    private async Task<Dictionary<int, InvoiceItem>> NoteSourcesAsync(SupplierInvoicePage page, int n,
        CancellationToken ct, int? returnN = null)
    {
        var items = await db.InvoiceItems.AsNoTracking().Where(i => i.InvoiceN == n).OrderBy(i => i.N).ToListAsync(ct);
        var amounts = await SupplierLineBalances.BilledAsync(db, page.Input.CompanyN, items, returnN, ct);
        var ids = items.Where(i => i.DocumentItemN.HasValue).Select(i => i.DocumentItemN!.Value).ToArray();
        var links = await db.DocumentItems.Where(r => ids.Contains(r.N))
            .Select(r => new { r.N, r.DocumentN, r.Document.Number, Store = r.Document.Store.Partner.SiteName })
            .ToDictionaryAsync(r => r.N, ct);
        foreach (var item in items)
        {
            if (!amounts.TryGetValue(item.N, out var source)) continue;
            var delivery = links.GetValueOrDefault(item.DocumentItemN ?? 0);
            if (!SupplierLineBalances.Valid(source)) page.Error = SupplierInvoiceRules.Stale;
            page.Sources.Add(source with { DeliveryN = delivery?.DocumentN, Number = delivery?.Number, Store = delivery?.Store });
        }
        return items.ToDictionary(i => i.N);
    }

    private async Task SetBalancesAsync(SupplierInvoicePage page, bool preview, CancellationToken ct)
    {
        var invoice = page.Invoice;
        var isNote = invoice.InvoiceTypeN != InvoiceType.Sale;
        if (invoice.Supplier!.IsExpense || page.Original?.Expense == true)
        {
            int n = isNote ? page.Original!.N : invoice.N;
            var total = isNote ? page.Original!.Total : invoice.TotalAmount;
            var adjusted = await SupplierBalances.ExpenseAdjustments(db).Where(r => r.InvoiceN == n)
                .Select(r => r.Amount).SingleOrDefaultAsync(ct);
            var paid = await db.SupplierPayments.Where(p => p.InvoiceN == n).SumAsync(p => p.Amount, ct);
            page.Balances.Add(new(null, "Разходи и услуги", total, adjusted, paid, preview && isNote ? invoice.TotalAmount : 0, null));
            return;
        }
        var changes = invoice.Items.GroupBy(i => isNote ? i.SourceInvoiceItemN!.Value : i.DocumentItemN!.Value)
            .ToDictionary(g => g.Key, g => g.Single());
        var affected = page.Sources.Where(r => changes.ContainsKey(r.N) && r.DeliveryN.HasValue)
            .GroupBy(r => r.DeliveryN!.Value).ToDictionary(g => g.Key, g => g.Select(r => changes[r.N]).ToList());
        var keys = affected.Keys.ToArray();
        if (keys.Length == 0) { page.Error = SupplierInvoiceRules.Stale; return; }
        var deliveries = await Deliveries(invoice.CompanyN).Where(d => keys.Contains(d.N)).OrderBy(d => d.N)
            .Select(d => new { d.N, d.Number, Store = d.Store.Partner.SiteName, d.TotalAmount,
                Quantity = d.Items.Sum(r => r.Quantity), Paid = d.SupplierPayments.Sum(p => p.Amount) }).ToListAsync(ct);
        if (deliveries.Count != keys.Length) { page.Error = SupplierInvoiceRules.Stale; return; }
        var charged = await SupplierBalances.DeliveryAdjustments(db).Where(a => keys.Contains(a.DocumentN))
            .ToDictionaryAsync(a => a.DocumentN, a => a.Amount, ct);
        var units = await (from line in SupplierLineBalances.Used(db, invoice.CompanyN)
            join item in db.DocumentItems on line.ItemN equals item.N
            where keys.Contains(item.DocumentN)
            group line by item.DocumentN into g
            select new { N = g.Key, Units = g.Sum(i => i.Quantity) }).ToDictionaryAsync(g => g.N, g => g.Units, ct);
        foreach (var d in deliveries)
        {
            var qty = d.Quantity - units.GetValueOrDefault(d.N);
            if (preview && !isNote) qty -= affected[d.N].Sum(i => i.Quantity);
            page.Balances.Add(new(d.N, $"Доставка №{d.Number} · {d.Store}", d.TotalAmount,
                charged.GetValueOrDefault(d.N), d.Paid, preview && isNote && invoice.Supplier.ReturnDocumentN == null
                    ? affected[d.N].Sum(i => i.TotalAmount) : 0, qty));
        }
    }

    public async Task<SupplierInvoicePage?> DetailsAsync(int n, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company) return null;
        var received = Received(company.N);
        var invoice = await received.Where(i => i.N == n).Include(i => i.Items.OrderBy(r => r.N))
            .Include(i => i.History.OrderByDescending(h => h.N)).AsSplitQuery().SingleOrDefaultAsync(ct);
        if (invoice == null) return null;
        invoice.Supplier = await db.SupplierInvoiceDetails.AsNoTracking().Where(s => s.InvoiceN == n)
            .Select(s => new SupplierInvoiceDetail
            {
                InvoiceN = s.InvoiceN, IsExpense = s.IsExpense, SourceInvoiceN = s.SourceInvoiceN,
                Reason = s.Reason, FileName = s.FileName, ReturnDocumentN = s.ReturnDocumentN
            }).SingleAsync(ct);
        var model = new SupplierInvoicePage
        {
            Invoice = invoice, Company = Name(invoice.PartnerSnapshot), Supplier = Name(invoice.IssuerSnapshot),
            Input = new() { CompanyN = company.N, SupplierN = invoice.PartnerN, TypeN = invoice.InvoiceTypeN },
            Today = PaymentRules.Today(clock)
        };
        if (invoice.Supplier.SourceInvoiceN is int original)
        {
            var link = await Links(received.Where(i => i.N == original)).SingleOrDefaultAsync(ct);
            if (link == null) return null;
            model.Original = Named(link);
            if (invoice.Supplier.ReturnDocumentN is int returnN)
                model.ReturnNumber = await db.ActiveDocuments.Where(d => d.N == returnN &&
                    d.Store.Partner.CompanyPartnerN == company.N).Select(d => d.Number).SingleOrDefaultAsync(ct);
            await NoteSourcesAsync(model, original, ct, invoice.Supplier.ReturnDocumentN);
        }
        else
        {
            model.Notes = (await Links(received.Where(i => i.Supplier!.SourceInvoiceN == n)
                .OrderBy(i => i.N)).ToListAsync(ct)).Select(Named).ToList();
            if (invoice.Supplier.IsExpense)
            {
                model.Methods = await db.PaymentMethods.AsNoTracking().Where(m => m.IsActive).OrderBy(m => m.Name).ToListAsync(ct);
                model.Payments = await db.SupplierPayments.AsNoTracking().Where(p => p.InvoiceN == n)
                    .OrderByDescending(p => p.N).ToListAsync(ct);
            }
            else
            {
                var ids = invoice.Items.Select(i => i.DocumentItemN!.Value).ToArray();
                model.Returns = await SupplierReturnQueries.LinksAsync(db, company.N, null, n, ct);
                model.Sources = await db.DocumentItems.Where(r => ids.Contains(r.N)).OrderBy(r => r.N)
                    .Select(r => new SupplierInvoiceSource(r.N, r.Name, r.DocumentN, r.Document.Number,
                        r.Document.Store.Partner.SiteName, r.Quantity, 0, 0, 0, r.VatRate, 0, 0)).ToListAsync(ct);
            }
        }
        await SetBalancesAsync(model, false, ct);
        model.LastNumber = await db.InvoiceNumbers.Where(c => c.N == InvoiceNumber.Received && c.CompanyN == company.N)
            .Select(c => c.LastNumber).SingleOrDefaultAsync(ct);
        return model;
    }
}
