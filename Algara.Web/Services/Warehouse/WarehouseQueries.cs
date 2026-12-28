using System.Text.Json;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed class WarehouseQueries(ShopDbContext db, TimeProvider clock)
{
    private const string SkuCollation = "Latin1_General_100_CI_AS";
    private const string NameCollation = "Cyrillic_General_CI_AS";

    private Task<WarehouseOption?> CompanyAsync(CancellationToken ct) =>
        db.OwnCompanyRegisters.Where(r => r.Company != null && r.Company.IsActive && r.Company.CompanyPartnerN == r.CompanyN)
            .Select(r => new WarehouseOption(r.Company!.N, r.Company.SiteName)).SingleOrDefaultAsync(ct);

    private IQueryable<Document> Documents(int companyN) =>
        db.ActiveDocuments.AsNoTracking().Where(d => d.Store.Partner.CompanyPartnerN == companyN);

    private IQueryable<StoreStock> Stock(int companyN) =>
        db.StoreStocks.AsNoTracking().Where(s => s.Store.Partner.CompanyPartnerN == companyN);

    private IQueryable<Partner> Suppliers(int companyN) =>
        db.CustomerPartners().Where(p => p.IsActive && p.Company != null && p.Company.IsActive &&
            p.CompanyPartnerN != companyN && p.Company.CompanyPartnerN == p.CompanyPartnerN);

    private IQueryable<WarehouseSupplier> SupplierRows(IQueryable<Partner> partners, int companyN) =>
        partners.Select(p => new WarehouseSupplier(p.N, p.SiteName, p.Code, p.Company!.RegistrationNumber,
            db.ActiveDocuments.Where(d => d.PartnerN == p.N && d.DocumentTypeN == DocumentType.Receipt &&
                    d.Direction == DocumentDirection.Incoming &&
                    d.Store.Partner.CompanyPartnerN == companyN)
                .OrderByDescending(d => d.CreatedAtUtc).ThenByDescending(d => d.N)
                .Select(d => d.PricesIncludeVat).FirstOrDefault()));

    public async Task<List<WarehouseSupplier>> SuppliersAsync(string? q, CancellationToken ct)
    {
        if (PartnerCatalogRules.Key(q) is not { Length: >= 2 and <= 120 } term || await CompanyAsync(ct) is not { } company)
            return [];
        var query = PartnerSelection.Matching(Suppliers(company.N), term)
            .OrderByDescending(p => p.Code == term).ThenBy(p => p.SiteName).ThenBy(p => p.N).Take(20);
        return await SupplierRows(query, company.N).ToListAsync(ct);
    }

    public async Task<List<WarehouseOrderLine>> OrderLinesAsync(string? q, CancellationToken ct)
    {
        if (!int.TryParse(q?.Trim().TrimStart('№', '#'), out var n) || n <= 0 || await CompanyAsync(ct) == null)
            return [];
        return await db.OrderItems.Where(i => i.OrderN == n && !i.IsService && i.Order.Status == OrderStatus.Confirmed)
            .OrderBy(i => i.N).Take(100).Select(i => new WarehouseOrderLine(i.N, i.OrderN, i.ProductN, i.VariantN,
                i.ProductName + (i.VariantName == null ? "" : " · " + i.VariantName), i.Quantity)).ToListAsync(ct);
    }

    private async Task<List<WarehouseBalance>> BalancesAsync(int companyN, int[] products, bool cost, CancellationToken ct) =>
        await Stock(companyN).Where(s => products.Contains(s.ProductN))
            .Select(s => new WarehouseBalance(s.StoreN, s.ProductN, s.VariantN, s.Quantity, s.ReservedQuantity,
                cost ? s.StockValue : null, Convert.ToBase64String(s.RowVersion))).ToListAsync(ct);

    public async Task<List<WarehouseProduct>> ProductsAsync(string? q, bool cost, CancellationToken ct)
    {
        if (q?.Trim() is not { Length: >= 1 and <= 120 } term || await CompanyAsync(ct) is not { } company)
            return [];
        return await ProductRowsAsync(company.N, term, null, cost, ct);
    }

    public async Task<List<WarehouseProduct>?> InventoryProductsAsync(int storeN, bool cost, CancellationToken ct)
    {
        var company = await CompanyAsync(ct);
        if (company == null || !await db.Stores.AnyAsync(s => s.N == storeN && s.Partner.IsActive &&
                s.Partner.CompanyPartnerN == company.N, ct)) return null;
        return await InventoryPositionsAsync(company.N, storeN, null, cost, ct);
    }

    // A previous movement is the eligibility test. A sold-out or archived variant must
    // still appear during a physical count. Project only this store's balance and version.
    private async Task<List<WarehouseProduct>> InventoryPositionsAsync(int companyN, int storeN, int[]? ids, bool cost, CancellationToken ct)
    {
        var stock = Stock(companyN).Where(s => s.StoreN == storeN && s.Store.Partner.IsActive && !s.Product.IsService &&
            db.DocumentItems.Any(i => i.StockValue != null && i.Document.StoreN == s.StoreN &&
                i.ProductN == s.ProductN && i.VariantN == s.VariantN));
        if (ids != null) stock = stock.Where(s => ids.Contains(s.ProductN));
        var rows = await stock.OrderBy(s => s.Product.Name).ThenBy(s => s.ProductN)
            .ThenBy(s => s.Variant!.Color.Name).ThenBy(s => s.VariantN)
            .Select(s => new
            {
                s.ProductN, s.VariantN, s.Product.Name, s.Product.Sku, VariantSku = s.Variant!.Sku,
                Color = s.Variant!.Color.Name, Fabric = s.Variant!.Color.Fabric!.Name,
                s.Quantity, s.ReservedQuantity, StockValue = cost ? s.StockValue : (decimal?)null, s.RowVersion
            }).ToListAsync(ct);
        return rows.Select(s => new WarehouseProduct(s.ProductN, s.VariantN, s.Name, s.VariantSku ?? s.Sku,
            s.Fabric == null ? s.Color : s.Fabric + " · " + s.Color)
        {
            Stores = [new(storeN, s.ProductN, s.VariantN, s.Quantity, s.ReservedQuantity, s.StockValue,
                Convert.ToBase64String(s.RowVersion))]
        }).ToList();
    }

    private async Task<List<WarehouseProduct>> InventoryDraftAsync(int companyN, WarehouseInput input, bool cost, CancellationToken ct)
    {
        var wanted = input.Lines.Select(l => (l.ProductN, l.VariantN)).ToHashSet();
        var products = new List<WarehouseProduct>();
        foreach (var ids in wanted.Select(x => x.ProductN).Distinct().Chunk(500))
        {
            foreach (var item in await InventoryPositionsAsync(companyN, input.StoreN, ids, cost, ct))
                if (wanted.Remove((item.ProductN, item.VariantN))) products.Add(item);
        }
        // Manually added products may be counted for the first time.
        foreach (var chunk in input.Lines.Where(l => wanted.Contains((l.ProductN, l.VariantN))).Chunk(100))
        {
            foreach (var item in await ProductRowsAsync(companyN, null, chunk.ToList(), cost, ct))
                if (wanted.Remove((item.ProductN, item.VariantN))) products.Add(item);
        }
        return products;
    }

    private async Task<List<WarehouseProduct>> ProductRowsAsync(int companyN, string? term, List<WarehouseLineInput>? draft, bool cost, CancellationToken ct)
    {
        var products = db.Products.Where(p => !p.IsService && p.IsActive);
        if (draft != null)
        {
            var ids = draft.Select(l => l.ProductN).Distinct().ToArray();
            products = products.Where(p => ids.Contains(p.N));
        }
        var rows = from p in products
                   from v in p.Variants.Where(v => p.OptionKind != ProductOptionKind.None && v.IsActive).DefaultIfEmpty()
                   where v == null && p.OptionKind == ProductOptionKind.None ||
                       v != null && v.IsActive && v.Color.IsActive &&
                        (p.OptionKind == ProductOptionKind.Color && v.Color.FabricN == null ||
                         p.OptionKind == ProductOptionKind.Fabric && v.Color.Fabric != null && v.Color.Fabric.IsActive &&
                         p.FabricSurcharges.Any(s => s.FabricN == v.Color.FabricN))
                   select new { P = p, V = v };
        if (term != null)
            rows = rows.Where(x => x.P.Name.Contains(term) || x.P.Sku.Contains(term) ||
                x.V != null && (x.V.Sku.Contains(term) || x.V.Color.Name.Contains(term) || x.V.Color.Code.Contains(term) ||
                    x.V.Color.Fabric != null && x.V.Color.Fabric.Name.Contains(term)));
        if (draft != null)
        {
            var variants = draft.Select(l => l.VariantN ?? 0).ToArray();
            rows = rows.Where(x => variants.Contains(x.V == null ? 0 : x.V.N));
        }
        var items = await rows.OrderByDescending(x => x.P.Sku == term || x.V != null && x.V.Sku == term)
            .ThenBy(x => x.P.Name).ThenBy(x => x.P.N).ThenBy(x => x.V!.N).Take(term == null ? 100 : 20)
            .Select(x => new WarehouseProduct(x.P.N, x.V == null ? null : x.V.N, x.P.Name,
                x.V == null ? x.P.Sku : EF.Functions.Collate(x.V.Sku, SkuCollation), x.V == null ? null :
                (x.V.Color.Fabric == null ? "" : EF.Functions.Collate(x.V.Color.Fabric.Name, NameCollation) + " · ") + x.V.Color.Name)).ToListAsync(ct);
        var balances = (await BalancesAsync(companyN, items.Select(p => p.ProductN).Distinct().ToArray(), cost, ct))
            .ToLookup(b => (b.ProductN, b.VariantN));
        foreach (var item in items) item.Stores = balances[(item.ProductN, item.VariantN)].ToList();
        return items;
    }

    public async Task<WarehousePage> LoadAsync(WarehouseFilter filter, WarehousePermissions access, CancellationToken ct, WarehouseInput? draft = null)
    {
        var today = PaymentRules.Today(clock);
        filter.Normalize(today);
        var company = await CompanyAsync(ct);
        var page = new WarehousePage
        {
            Access = access, Filter = filter, Today = today, CompanyN = company?.N ?? 0, CompanyName = company?.Name
        };
        if (company == null || !access.CanList(filter.Tab)) return page;
        page.Stores = await db.Stores.Where(s => s.Partner.CompanyPartnerN == company.N && s.Partner.IsActive)
            .OrderBy(s => s.Partner.SiteName)
            .Select(s => new WarehouseStoreOption(s.N, s.Partner.SiteName, s.StoreType, s.IncludeInAvailability)).ToListAsync(ct);
        if (draft != null && draft.CompanyN != company.N)
        {
            page.Error = "Собствената фирма е сменена. Проверете избраната фирма и започнете отново.";
            filter.Operation = null;
            return page;
        }
        var supplier = draft?.PartnerN ?? filter.PartnerN;
        if (supplier.HasValue && access.Deliveries)
            page.Supplier = await SupplierRows(Suppliers(company.N).Where(p => p.N == supplier), company.N).SingleOrDefaultAsync(ct);
        if (filter.Operation != null)
        {
            page.Draft = draft ?? new WarehouseInput
            {
                CompanyN = company.N, SubmissionId = Guid.NewGuid(), Operation = filter.Operation,
                StoreN = page.SuggestedStoreN(),
                DocumentDate = today, PartnerN = page.Supplier?.N, PricesIncludeVat = page.Supplier?.Gross == true
            };
            if (draft == null && filter.ProductN.HasValue && filter.Tab == "stock")
                page.Draft.Lines.Add(new() { ProductN = filter.ProductN.Value, VariantN = filter.VariantN, Quantity = 1 });
            if (page.Draft.Lines.Count > 0)
                page.Products = filter.Operation == "inventory"
                    ? await InventoryDraftAsync(company.N, page.Draft, access.Cost, ct)
                    : await ProductRowsAsync(company.N, null, page.Draft.Lines, access.Cost, ct);
            if (draft == null)
                foreach (var line in page.Draft.Lines)
                {
                    var balance = page.Products.FirstOrDefault(p => p.ProductN == line.ProductN && p.VariantN == line.VariantN)?
                        .Stores.FirstOrDefault(s => s.StoreN == page.Draft.StoreN);
                    line.Version = balance?.Version;
                    if (filter.Operation == "inventory") line.Quantity = balance?.Quantity ?? 0;
                }
            return page;
        }
        if (filter.From > filter.To) page.Error = "Крайната дата трябва да е след или на началната дата.";
        switch (filter.Tab)
        {
            case "moves": await MovementsAsync(page, ct); break;
            case "deliveries" or "debts": await BillsAsync(page, ct); break;
            case "outgoing": await PaymentsAsync(page, ct); break;
            default: await StocksAsync(page, ct); break;
        }
        return page;
    }

    private async Task StocksAsync(WarehousePage page, CancellationToken ct)
    {
        var f = page.Filter;
        var source = Stock(page.CompanyN);
        if (f.StoreN.HasValue) source = source.Where(s => s.StoreN == f.StoreN);
        if (f.Q is { } q)
        {
            if (q.StartsWith("Код ", StringComparison.OrdinalIgnoreCase))
            {
                var sku = q[4..].Trim();
                source = source.Where(s => s.Product.Sku == sku || s.Variant != null && s.Variant.Sku == sku);
            }
            else source = source.Where(s => s.Product.Sku.Contains(q) || s.Product.Name.Contains(q) ||
                s.Variant != null && (s.Variant.Sku.Contains(q) || s.Variant.Color.Name.Contains(q) ||
                    s.Variant.Color.Fabric != null && s.Variant.Color.Fabric.Name.Contains(q)));
        }
        var rows = source.GroupBy(s => new
            {
                s.ProductN, s.VariantN, s.Product.Name,
                Sku = s.Variant == null ? s.Product.Sku : EF.Functions.Collate(s.Variant.Sku, SkuCollation),
                Variant = s.Variant == null ? null :
                    (s.Variant.Color.Fabric == null ? "" : EF.Functions.Collate(s.Variant.Color.Fabric.Name, NameCollation) + " · ") + s.Variant.Color.Name
            })
            .Select(g => new WarehouseStockRow
            {
                ProductN = g.Key.ProductN, VariantN = g.Key.VariantN, Sku = g.Key.Sku, Name = g.Key.Name, Variant = g.Key.Variant,
                Quantity = g.Sum(s => (long)s.Quantity), Reserved = g.Sum(s => (long)s.ReservedQuantity)
            });
        rows = f.State switch
        {
            "free" => rows.Where(r => r.Quantity > r.Reserved),
            "held" => rows.Where(r => r.Reserved > 0),
            "zero" => rows.Where(r => r.Quantity == r.Reserved),
            _ => rows
        };
        var totals = await rows.GroupBy(r => 1).Select(g => new
        {
            Count = g.Count(), Qty = g.Sum(r => r.Quantity), Reserved = g.Sum(r => r.Reserved)
        }).SingleOrDefaultAsync(ct);
        page.SetCount(totals?.Count ?? 0);
        if (totals == null) return;
        page.Summary.Add(("Налични", $"{totals.Qty:N0} бр."));
        page.Summary.Add(("Запазени", $"{totals.Reserved:N0} бр."));
        page.Summary.Add(("Свободни", $"{totals.Qty - totals.Reserved:N0} бр."));
        page.Stocks = await rows.OrderBy(r => r.Name).ThenBy(r => r.ProductN).ThenBy(r => r.VariantN)
            .Skip(page.Skip).Take(f.PageSize).ToListAsync(ct);
        var productIds = page.Stocks.Select(r => r.ProductN).Distinct().ToArray();
        if (await WarehouseCutover.ActiveCompanyAsync(db, ct) == page.CompanyN)
        {
            var free = await WarehouseAvailability.FreeAsync(db, page.CompanyN, productIds, clock.GetUtcNow().UtcDateTime, ct);
            foreach (var row in page.Stocks) row.ActiveSiteFree = free.GetValueOrDefault((row.ProductN, row.VariantN));
        }
        var balances = (await BalancesAsync(page.CompanyN, productIds, page.Access.Cost, ct))
            .ToLookup(b => (b.ProductN, b.VariantN));
        foreach (var row in page.Stocks) row.Stores = balances[(row.ProductN, row.VariantN)].ToList();
    }

    private async Task MovementsAsync(WarehousePage page, CancellationToken ct)
    {
        var f = page.Filter;
        page.Types = await db.DocumentTypes.OrderBy(t => t.N).Select(t => new WarehouseOption(t.N, t.Name)).ToListAsync(ct);
        var rows = db.StockMovements.AsNoTracking().Where(m => m.StoreStock.Store.Partner.CompanyPartnerN == page.CompanyN);
        if (f.StoreN.HasValue) rows = rows.Where(m => m.StoreStock.StoreN == f.StoreN);
        if (f.TypeN.HasValue) rows = rows.Where(m => m.DocumentItem.Document.DocumentTypeN == f.TypeN);
        if (f.Direction.HasValue) rows = rows.Where(m => m.DocumentItem.Document.Direction == f.Direction);
        if (f.ProductN.HasValue) rows = rows.Where(m => m.StoreStock.ProductN == f.ProductN && m.StoreStock.VariantN == f.VariantN);
        if (f.From.HasValue) rows = rows.Where(m => m.DocumentItem.Document.PostedOn >= f.From);
        if (f.To.HasValue) rows = rows.Where(m => m.DocumentItem.Document.PostedOn <= f.To);
        if (f.Q is { } q)
        {
            if (q.StartsWith('№'))
            {
                var number = q[1..].Trim();
                rows = rows.Where(m => m.DocumentItem.Document.Number == number);
            }
            else if (q.StartsWith("Код ", StringComparison.OrdinalIgnoreCase))
            {
                var sku = q[4..].Trim();
                rows = rows.Where(m => m.DocumentItem.Product.Sku == sku || m.DocumentItem.Variant != null && m.DocumentItem.Variant.Sku == sku);
            }
            else rows = rows.Where(m => m.DocumentItem.Document.Number.Contains(q) || m.DocumentItem.Name.Contains(q) ||
                m.DocumentItem.Product.Sku.Contains(q) || m.DocumentItem.Variant != null && m.DocumentItem.Variant.Sku.Contains(q));
        }
        var totals = await rows.GroupBy(m => 1).Select(g => new
        {
            Count = g.Count(), In = g.Sum(m => m.Quantity > 0 ? (long)m.Quantity : 0L), Out = g.Sum(m => m.Quantity < 0 ? -(long)m.Quantity : 0L)
        }).SingleOrDefaultAsync(ct);
        page.SetCount(totals?.Count ?? 0);
        if (totals == null) return;
        page.Summary.Add(("Вход", $"{totals.In:N0} бр."));
        page.Summary.Add(("Изход", $"{totals.Out:N0} бр."));
        page.Summary.Add(("Промяна", $"{totals.In - totals.Out:N0} бр."));
        var cost = page.Access.Cost;
        var purchase = page.Access.Purchase;
        page.Movements = await rows.OrderByDescending(m => m.DocumentItem.Document.PostedOn).ThenByDescending(m => m.N)
            .Skip(page.Skip).Take(f.PageSize)
            .Select(m => new WarehouseMovementRow(m.DocumentItem.Document.IsCancelled ? null : m.DocumentItem.DocumentN,
                m.DocumentItem.Document.DocumentTypeN, m.DocumentItem.Document.Direction,
                DocumentType.DisplayName(m.DocumentItem.Document.DocumentTypeN, m.DocumentItem.Document.Direction,
                    db.DocumentTypes.Where(t => t.N == m.DocumentItem.Document.DocumentTypeN).Select(t => t.Name).First()),
                m.DocumentItem.Document.Number, m.DocumentItem.Document.PostedOn, m.StoreStock.Store.Partner.SiteName,
                m.DocumentItem.Name, m.DocumentItem.Variant == null ? m.DocumentItem.Product.Sku :
                    EF.Functions.Collate(m.DocumentItem.Variant.Sku, SkuCollation),
                m.Quantity,
                cost && (purchase || m.DocumentItem.Document.Direction != DocumentDirection.Incoming ||
                    m.DocumentItem.Document.DocumentTypeN != DocumentType.Receipt) ? m.Value : null,
                cost ? m.Revaluation : null, m.QuantityAfter, cost ? m.StockValueAfter : null)).ToListAsync(ct);
    }

    private IQueryable<Document> Deliveries(WarehousePage page)
    {
        var f = page.Filter;
        var rows = Documents(page.CompanyN).Where(d => d.DocumentTypeN == DocumentType.Receipt &&
            d.Direction == DocumentDirection.Incoming);
        if (f.StoreN.HasValue) rows = rows.Where(d => d.StoreN == f.StoreN);
        if (f.PartnerN.HasValue) rows = rows.Where(d => d.PartnerN == f.PartnerN);
        if (f.Q is { } q)
        {
            if (q.StartsWith('№'))
            {
                var number = q[1..].Trim();
                rows = rows.Where(d => d.Number == number);
            }
            else rows = rows.Where(d => d.Number.Contains(q) || d.Partner!.SiteName.Contains(q) || d.Partner.Code.Contains(q)
                || d.Items.Any(i => i.Name.Contains(q) || i.Product.Sku.Contains(q) || i.Variant != null && i.Variant.Sku.Contains(q)));
        }
        return rows;
    }

    private IQueryable<Invoice> Expenses(WarehousePage page)
    {
        var f = page.Filter;
        var rows = db.Invoices.AsNoTracking().Where(i => i.CompanyN == page.CompanyN &&
            i.Direction == DocumentDirection.Incoming && i.Status == "Received" &&
            i.InvoiceTypeN == InvoiceType.Sale && i.Supplier != null && i.Supplier.IsExpense);
        if (f.PartnerN.HasValue) rows = rows.Where(i => i.PartnerN == f.PartnerN);
        if (f.Q is { } q)
        {
            if (q.StartsWith('№'))
            {
                var number = q[1..].Trim();
                rows = rows.Where(i => i.Number == number);
            }
            else rows = rows.Where(i => i.Number.Contains(q) || i.Items.Any(l => l.Name.Contains(q)) ||
                db.Partners.Any(p => p.N == i.PartnerN && (p.SiteName.Contains(q) || p.Code.Contains(q))));
        }
        return rows;
    }

    // Goods are owed once, on the delivery, regardless of partial or combined invoices.
    // Only standalone expenses add an invoice balance, and they belong to no warehouse.
    public IQueryable<WarehouseBill> SupplierBills(WarehousePage page)
    {
        var f = page.Filter;
        var byDue = f.Tab == "debts";
        var docs = Deliveries(page);
        // SQL Server widens each SUM to decimal(38,2). Convert the two subtotals
        // back to money precision before arithmetic in filters and report totals,
        // otherwise even a one-cent receivable can disappear in the addition.
        var payments = db.SupplierPayments.Where(p => p.DocumentN != null).GroupBy(p => p.DocumentN!.Value)
            .Select(g => new { N = g.Key, Amount = g.Sum(p => (decimal?)p.Amount) });
        var rows = from d in docs
                   join sums in payments on d.N equals sums.N into totals
                   from paid in totals.DefaultIfEmpty()
                   join notes in SupplierBalances.DeliveryAdjustments(db) on d.N equals notes.DocumentN into changes
                   from adjustment in changes.DefaultIfEmpty()
                   select new WarehouseBill
                   {
                       N = d.N, IsExpense = false, Number = d.Number, Internal = !d.IsSupplierNumber, Supplier = d.Partner!.SiteName,
                       SupplierCompanyN = d.Partner.CompanyPartnerN, DocumentDate = d.DocumentDate,
                       Store = d.Store.Partner.SiteName, PostedOn = d.PostedOn, DueOn = d.DueOn, Net = d.NetAmount,
                       Total = d.TotalAmount, Adjustment = Convert.ToDecimal((decimal?)adjustment.Amount ?? 0m),
                       Paid = Convert.ToDecimal(paid.Amount ?? 0m), Lines = d.Items.Count,
                       FirstItem = d.Items.OrderBy(i => i.N).Select(i => i.Name).FirstOrDefault()
                   };
        if (byDue && !f.StoreN.HasValue)
        {
            var expensePayments = db.SupplierPayments.Where(p => p.InvoiceN != null).GroupBy(p => p.InvoiceN!.Value)
                .Select(g => new { N = g.Key, Amount = g.Sum(p => (decimal?)p.Amount) });
            var expenses = from i in Expenses(page)
                           join supplier in db.Partners on i.PartnerN equals supplier.N
                           join sums in expensePayments on i.N equals sums.N into totals
                           from paid in totals.DefaultIfEmpty()
                           join notes in SupplierBalances.ExpenseAdjustments(db) on i.N equals notes.InvoiceN into changes
                           from adjustment in changes.DefaultIfEmpty()
                           select new WarehouseBill
                           {
                               N = i.N, IsExpense = true, Number = i.Number, Internal = !i.IsSupplierNumber, Supplier = supplier.SiteName,
                               SupplierCompanyN = i.PartnerN, DocumentDate = i.InvoiceDate,
                               Store = "", PostedOn = i.InvoiceDate, DueOn = i.DueOn, Net = i.NetAmount,
                               Total = i.TotalAmount, Adjustment = Convert.ToDecimal((decimal?)adjustment.Amount ?? 0m),
                               Paid = Convert.ToDecimal(paid.Amount ?? 0m), Lines = i.Items.Count,
                               FirstItem = i.Items.OrderBy(l => l.N).Select(l => l.Name).FirstOrDefault()
                           };
            rows = rows.Concat(expenses);
        }
        if (f.From.HasValue) rows = byDue ? rows.Where(r => r.DueOn >= f.From) : rows.Where(r => r.PostedOn >= f.From);
        if (f.To.HasValue) rows = byDue ? rows.Where(r => r.DueOn <= f.To) : rows.Where(r => r.PostedOn <= f.To);
        return f.State switch
        {
            "open" => rows.Where(r => r.Paid != r.Total + r.Adjustment),
            "due" => rows.Where(r => r.Paid < r.Total + r.Adjustment),
            "refund" => rows.Where(r => r.Paid > r.Total + r.Adjustment),
            "paid" => rows.Where(r => r.Paid == r.Total + r.Adjustment),
            "none" => rows.Where(r => r.Paid == 0 && r.Total + r.Adjustment > 0),
            "partial" => rows.Where(r => r.Paid > 0 && r.Paid < r.Total + r.Adjustment),
            "late" => rows.Where(r => r.Paid < r.Total + r.Adjustment && r.DueOn < page.Today),
            _ => rows
        };
    }

    private async Task BillsAsync(WarehousePage page, CancellationToken ct)
    {
        var f = page.Filter;
        var byDue = f.Tab == "debts";
        if (!page.Access.Financial)
        {
            // A quantity-only search must not let the payment-state filter or the
            // aggregate totals reveal a supplier balance.
            if (byDue || !page.Access.Deliveries) return;
            f.State = null;
            var receipts = Deliveries(page);
            if (f.From.HasValue) receipts = receipts.Where(d => d.PostedOn >= f.From);
            if (f.To.HasValue) receipts = receipts.Where(d => d.PostedOn <= f.To);
            var prices = page.Access.Purchase;
            var count = await receipts.CountAsync(ct);
            page.SetCount(count);
            if (count == 0) return;
            var units = await receipts.SelectMany(d => d.Items).SumAsync(i => (long)i.Quantity, ct);
            page.Summary.Add(("Доставки", $"{count:N0}"));
            page.Summary.Add(("Доставени", $"{units:N0} бр."));
            if (prices)
            {
                var total = await receipts.SumAsync(d => d.TotalAmount, ct);
                page.Summary.Add(("Общо с ДДС", $"{total:N2} €"));
            }
            page.Bills = await receipts.OrderByDescending(d => d.PostedOn).ThenByDescending(d => d.N)
                .Skip(page.Skip).Take(f.PageSize)
                .Select(d => new WarehouseBill
                {
                    N = d.N, Number = d.Number, Internal = !d.IsSupplierNumber, Supplier = d.Partner!.SiteName,
                    Store = d.Store.Partner.SiteName, PostedOn = d.PostedOn, Lines = d.Items.Count,
                    FirstItem = d.Items.OrderBy(i => i.N).Select(i => i.Name).FirstOrDefault(),
                    Net = prices ? d.NetAmount : 0m, Total = prices ? d.TotalAmount : 0m,
                    Quantity = d.Items.Sum(i => (long)i.Quantity)
                }).ToListAsync(ct);
            return;
        }
        var rows = SupplierBills(page);
        var summary = await rows.GroupBy(r => 1).Select(g => new
        {
            Count = g.Count(), Net = g.Sum(r => r.Net), Total = g.Sum(r => r.Total),
            Paid = g.Sum(r => r.Paid),
            Due = g.Sum(r => r.Paid < r.Total + r.Adjustment ? r.Total + r.Adjustment - r.Paid : 0m),
            Refund = g.Sum(r => r.Paid > r.Total + r.Adjustment ? r.Paid - r.Total - r.Adjustment : 0m),
            Late = g.Sum(r => r.DueOn < page.Today && r.Paid < r.Total + r.Adjustment ? r.Total + r.Adjustment - r.Paid : 0m)
        }).SingleOrDefaultAsync(ct);
        page.SetCount(summary?.Count ?? 0);
        if (summary == null) return;
        if (byDue)
        {
            page.Summary.Add(("Платено нетно", $"{summary.Paid:N2} €"));
            page.Summary.Add(("За плащане", $"{summary.Due:N2} €"));
            page.Summary.Add(("От тях просрочени", $"{summary.Late:N2} €"));
            if (summary.Refund > 0) page.Summary.Add(("За получаване от доставчици", $"{summary.Refund:N2} €"));
        }
        else
        {
            page.Summary.Add(("Без ДДС", $"{summary.Net:N2} €"));
            page.Summary.Add(("ДДС", $"{summary.Total - summary.Net:N2} €"));
            page.Summary.Add(("Общо с ДДС", $"{summary.Total:N2} €"));
        }
        var ordered = byDue ? rows.OrderBy(r => r.DueOn).ThenByDescending(r => r.N).ThenBy(r => r.IsExpense)
            : rows.OrderByDescending(r => r.PostedOn).ThenByDescending(r => r.N);
        page.Bills = await ordered.Skip(page.Skip).Take(f.PageSize).ToListAsync(ct);
    }

    private async Task PaymentsAsync(WarehousePage page, CancellationToken ct)
    {
        var f = page.Filter;
        page.Methods = await db.PaymentMethods.OrderBy(m => m.Name).Select(m => new WarehouseOption(m.N, m.Name)).ToListAsync(ct);
        var docs = Deliveries(page);
        var expenses = Expenses(page);
        var rows = db.SupplierPayments.Where(p => docs.Any(d => d.N == p.DocumentN) ||
            !f.StoreN.HasValue && expenses.Any(i => i.N == p.InvoiceN));
        if (f.MethodN.HasValue) rows = rows.Where(p => p.MethodN == f.MethodN);
        if (f.From.HasValue) rows = rows.Where(p => p.PaidOn >= f.From);
        if (f.To.HasValue) rows = rows.Where(p => p.PaidOn <= f.To);
        var summary = await rows.GroupBy(p => 1).Select(g => new
        {
            Count = g.Count(), Paid = g.Sum(p => p.Amount > 0 ? p.Amount : 0m),
            Received = g.Sum(p => p.Amount < 0 ? -p.Amount : 0m)
        }).SingleOrDefaultAsync(ct);
        page.SetCount(summary?.Count ?? 0);
        if (summary == null) return;
        page.Summary.Add(("Общо платено", $"{summary.Paid:N2} €"));
        page.Summary.Add(("Получени обратно", $"{summary.Received:N2} €"));
        page.Summary.Add(("Платено нетно", $"{summary.Paid - summary.Received:N2} €"));
        page.Payments = await rows.OrderByDescending(p => p.PaidOn).ThenByDescending(p => p.N).Skip(page.Skip).Take(f.PageSize)
            .Select(p => new WarehousePaidRow(p.DocumentN, p.InvoiceN,
                p.DocumentN.HasValue ? p.Document.Number : p.Invoice.Number,
                p.DocumentN.HasValue ? p.Document.Partner!.SiteName :
                    db.Partners.Where(s => s.N == p.Invoice.PartnerN).Select(s => s.SiteName).First(),
                p.PaidOn, p.MethodName, p.Amount))
            .ToListAsync(ct);
    }

    private static WarehouseParty? ReadParty(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<WarehouseParty>(json); }
        catch (JsonException) { return null; }
    }

    private async Task DeliveryInvoicesAsync(WarehouseDocumentPage page, CancellationToken ct)
    {
        var delivery = page.Document;
        var itemIds = delivery.Items.Select(i => i.N).ToArray();
        var lines = await db.InvoiceItems.Where(i => i.Invoice.CompanyN == page.CompanyN &&
                i.Invoice.Direction == DocumentDirection.Incoming && i.Invoice.Status == "Received" &&
                (i.Invoice.InvoiceTypeN == InvoiceType.Sale && i.DocumentItemN.HasValue &&
                    itemIds.Contains(i.DocumentItemN.Value) ||
                 (i.Invoice.InvoiceTypeN == InvoiceType.Credit || i.Invoice.InvoiceTypeN == InvoiceType.Debit) &&
                    i.SourceInvoiceItem!.DocumentItemN.HasValue && itemIds.Contains(i.SourceInvoiceItem.DocumentItemN.Value)))
            .Select(i => new
            {
                i.InvoiceN, i.Invoice.InvoiceTypeN, i.Invoice.Number, i.Invoice.IsSupplierNumber, i.Invoice.InvoiceDate,
                i.DocumentItemN, i.Quantity, i.TotalAmount, i.Invoice.Supplier!.ReturnDocumentN
            }).ToListAsync(ct);

        // A combined invoice or note may cover other deliveries. Show only this delivery's share.
        page.InvoicedUnits = lines.Where(i => i.InvoiceTypeN == InvoiceType.Sale)
            .GroupBy(i => i.DocumentItemN!.Value).ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity));
        var returned = await db.SupplierReturnLines.Where(r => r.InvoiceItemN == null &&
                r.DocumentItem.Document.SourceDocumentN == delivery.N && !r.DocumentItem.Document.IsCancelled)
            .Select(r => new { SourceN = r.DocumentItem.SourceDocumentItemN!.Value,
                Quantity = -r.DocumentItem.Quantity, Amount = r.NetAmount + r.VatAmount }).ToListAsync(ct);
        page.ReturnedUnbilled = returned.GroupBy(r => r.SourceN).ToDictionary(g => g.Key, g => g.Sum(r => r.Quantity));
        page.ReturnedUnbilledAmount = returned.Sum(r => r.Amount);
        page.SupplierDocuments = lines.GroupBy(i => new { i.InvoiceN, i.InvoiceTypeN, i.Number, i.IsSupplierNumber, i.InvoiceDate, i.ReturnDocumentN })
            .OrderBy(g => g.Key.InvoiceDate).ThenBy(g => g.Key.InvoiceN)
            .Select(g => new WarehouseSupplierDocument(g.Key.InvoiceN, g.Key.InvoiceTypeN, g.Key.Number, !g.Key.IsSupplierNumber,
                g.Key.InvoiceDate, g.Sum(i => i.TotalAmount), g.Key.ReturnDocumentN)).ToList();
        if (page.Access.Financial)
            page.Adjustment = await SupplierBalances.DeliveryAdjustments(db).Where(a => a.DocumentN == delivery.N)
                .Select(a => a.Amount).SingleOrDefaultAsync(ct);
    }

    public async Task<WarehouseDocumentPage?> DocumentAsync(int n, WarehousePermissions access, CancellationToken ct)
    {
        var company = await CompanyAsync(ct);
        if (company == null) return null;
        var docs = Documents(company.N);
        var header = await docs.Where(d => d.N == n).Select(d => new
        {
            d.DocumentTypeN, d.Direction, Store = d.Store.Partner.SiteName, Partner = d.Partner!.SiteName
        }).SingleOrDefaultAsync(ct);
        if (header == null || !access.CanOpen(header.DocumentTypeN, header.Direction)) return null;
        if (header.DocumentTypeN == DocumentType.Credit ||
            header.DocumentTypeN == DocumentType.Receipt && header.Direction == DocumentDirection.Outgoing)
        {
            // These documents have their own controllers and additional checks.
            return new WarehouseDocumentPage
            {
                Access = access,
                Document = new Document { N = n, DocumentTypeN = header.DocumentTypeN, Direction = header.Direction }
            };
        }
        var delivery = header.DocumentTypeN == DocumentType.Receipt;
        var prices = delivery ? access.Purchase : access.Cost;
        var financial = delivery && access.Financial;
        var query = docs.Where(x => x.N == n && x.DocumentTypeN == header.DocumentTypeN && x.Direction == header.Direction);
        // Keep prices, free-form notes and audit payloads out of restricted models.
        // Only a purchase receipt may show its net row amount without cost access.
        var d = await query.Select(x => new Document
        {
            N = x.N, StoreN = x.StoreN, DocumentTypeN = x.DocumentTypeN, Direction = x.Direction,
            Number = x.Number, IsSupplierNumber = x.IsSupplierNumber, CreatedByName = x.CreatedByName,
            DocumentDate = x.DocumentDate, PostedOn = x.PostedOn, DueOn = financial ? x.DueOn : null,
            IssuerSnapshot = x.IssuerSnapshot, PartnerSnapshot = x.PartnerSnapshot, PartnerN = x.PartnerN,
            SourceDocumentN = x.SourceDocumentN, OrderN = x.OrderN, RowVersion = x.RowVersion,
            Note = prices ? x.Note : null, NetAmount = prices ? x.NetAmount : 0m,
            VatAmount = prices ? x.VatAmount : 0m, TotalAmount = prices ? x.TotalAmount : 0m,
            Items = x.Items.OrderBy(i => i.N).Select(i => new DocumentItem
            {
                N = i.N, ProductN = i.ProductN, VariantN = i.VariantN, OrderItemN = i.OrderItemN,
                Name = i.Name, Quantity = i.Quantity, Unit = i.Unit,
                UnitPrice = prices ? i.UnitPrice : 0m, Discount = prices ? i.Discount : 0m,
                UnitPriceIncludesVat = prices && i.UnitPriceIncludesVat, VatRate = prices ? i.VatRate : 0m,
                StockValue = prices ? i.StockValue : null,
                CostPrice = access.Cost && x.DocumentTypeN == DocumentType.OrderIssue ? i.CostPrice : null
            }).ToList(),
            History = x.History.Where(h => !delivery || financial || h.Action == "Posted" || h.Action == "SupplierNumber")
                .OrderByDescending(h => h.N).Select(h => new DocumentHistory
                {
                    Action = h.Action, ActorName = h.ActorName, CreatedAtUtc = h.CreatedAtUtc
                }).ToList()
        }).AsSplitQuery().SingleOrDefaultAsync(ct);
        if (d == null) return null;
        if (financial)
            d.SupplierPayments = await db.SupplierPayments.AsNoTracking().Where(p => p.DocumentN == n)
                .OrderByDescending(p => p.N).ToListAsync(ct);
        var types = await db.DocumentTypes.ToDictionaryAsync(t => t.N, t => t.Name, ct);
        var related = await docs.Where(x => x.SourceDocumentN == n || x.N == d.SourceDocumentN)
            .Select(x => new { x.N, x.Number, x.DocumentTypeN, x.Direction, Store = x.Store.Partner.SiteName }).ToListAsync(ct);
        var today = PaymentRules.Today(clock);
        var issuer = ReadParty(d.IssuerSnapshot);
        var partner = ReadParty(d.PartnerSnapshot);
        var page = new WarehouseDocumentPage
        {
            Access = access, Document = d, Type = DocumentType.DisplayName(d.DocumentTypeN, d.Direction, types[d.DocumentTypeN]),
            CompanyN = company.N, CompanyName = issuer?.SiteName ?? company.Name, Today = today,
            StoreName = issuer?.Site?.SiteName ?? header.Store,
            PartnerName = partner?.Site?.SiteName ?? partner?.SiteName ?? header.Partner,
            Related = related.Where(r => access.CanOpen(r.DocumentTypeN, r.Direction)).Select(r => new WarehouseOption(r.N,
                $"{DocumentType.DisplayName(r.DocumentTypeN, r.Direction, types[r.DocumentTypeN])} №{r.Number} · {r.Store}")).ToList(),
            Reference = new() { DocumentN = n, CompanyN = company.N, Version = Convert.ToBase64String(d.RowVersion) },
            Payment = new() { DocumentN = n, CompanyN = company.N, SubmissionId = Guid.NewGuid(), PaidOn = today }
        };
        if (delivery && prices)
        {
            await DeliveryInvoicesAsync(page, ct);
        }
        if (financial)
        {
            page.Payment.Amount = Math.Max(0m, page.Balance);
            page.Methods = await db.PaymentMethods.Where(m => m.IsActive).OrderBy(m => m.Name)
                .Select(m => new WarehouseOption(m.N, m.Name)).ToListAsync(ct);
        }
        var transferOut = d.DocumentTypeN == DocumentType.Transfer && d.Direction == DocumentDirection.Outgoing;
        if (transferOut && access.Cost)
            page.Revaluation = await db.StockMovements.Where(m => m.DocumentItem.DocumentN == n).SumAsync(m => m.Revaluation, ct);
        if (transferOut && access.Transfer && d.SourceDocumentN == null && d.Items.Count == 1 &&
            related.Any(x => x.DocumentTypeN == DocumentType.Transfer && x.Direction == DocumentDirection.Incoming) &&
            !related.Any(x => x.DocumentTypeN == DocumentType.Transfer && x.Direction == DocumentDirection.Outgoing))
        {
            var line = d.Items[0];
            var dest = await Stock(company.N).Where(s => s.StoreN == d.PartnerN &&
                s.ProductN == line.ProductN && s.VariantN == line.VariantN)
                .Select(s => new { s.StoreN, s.RowVersion }).SingleOrDefaultAsync(ct);
            if (dest != null)
                page.ReturnTransfer = new()
                {
                    SubmissionId = Guid.NewGuid(), CompanyN = company.N, StoreN = dest.StoreN, DestinationStoreN = d.StoreN,
                    SourceDocumentN = n, Operation = "transfer",
                    Lines = [new() { ProductN = line.ProductN, VariantN = line.VariantN, OrderItemN = line.OrderItemN,
                        Quantity = line.Units, Version = Convert.ToBase64String(dest.RowVersion) }]
                };
        }
        return page;
    }
}
