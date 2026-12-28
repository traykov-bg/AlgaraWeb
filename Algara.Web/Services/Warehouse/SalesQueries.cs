using System.Text.Json;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries(ShopDbContext db, TimeProvider clock)
{
    internal Task<Partner?> CompanyAsync(CancellationToken ct) =>
        db.OwnCompanyRegisters.Where(r => r.Company != null && r.Company.IsActive && r.Company.CompanyPartnerN == r.CompanyN)
            .Select(r => r.Company).SingleOrDefaultAsync(ct);

    // Remove both sides of a cancelled correction before restricting by date or
    // handover. Otherwise a later cancellation can leave one half in a draft.
    private IQueryable<OrderPayment> EffectiveOrderPayments() => PaymentRules.EffectivePayments(db.OrderPayments);

    private IQueryable<Store> Stores(int companyN) =>
        db.Stores.Where(s => s.Partner.CompanyPartnerN == companyN && s.Partner.IsActive);

    // Cancelled numbers stay in the database for invoice history, outside the stock register.
    private IQueryable<Document> RegisterDocuments(int companyN) =>
        db.ActiveDocuments.AsNoTracking().Where(d => d.Store.Partner.CompanyPartnerN == companyN);

    private IQueryable<Document> Documents(int companyN) =>
        RegisterDocuments(companyN).Where(d => d.Direction == DocumentDirection.Outgoing &&
            (d.DocumentTypeN == DocumentType.Receipt || d.DocumentTypeN == DocumentType.Credit));

    internal IQueryable<Partner> Customers(int companyN)
    {
        var retail = RetailPartnerRegistry.Assigned(db);
        return db.CustomerPartners().Where(p => p.IsActive && !retail.Any(r => r.N == p.N) &&
            (p.CompanyPartnerN == null || p.CompanyPartnerN != companyN && p.Company!.IsActive &&
                p.Company.CompanyPartnerN == p.CompanyPartnerN));
    }

    public async Task<List<WarehouseOption>> CustomersAsync(string? q, CancellationToken ct)
    {
        if (q?.Trim() is not { Length: >= 1 and <= 120 } term || await CompanyAsync(ct) is not { } company) return [];
        return await PartnerSelection.Matching(Customers(company.N), term).OrderBy(p => p.SiteName).ThenBy(p => p.N)
            .Take(25).Select(p => new WarehouseOption(p.N,
                EF.Functions.Collate(p.Code, "Cyrillic_General_CI_AS") + " · " + p.SiteName)).ToListAsync(ct);
    }

    internal IQueryable<Product> Catalog() => db.Products.AsNoTracking().Where(p => p.IsActive)
        .Include(p => p.ProductPromotions).ThenInclude(pp => pp.Promotion)
        .Include(p => p.Variants).ThenInclude(v => v.Color).ThenInclude(c => c.Fabric)
        .Include(p => p.FabricSurcharges).AsSplitQuery();

    internal static string VariantName(ProductVariant variant) =>
        string.Join(" · ", new[] { variant.Color.Fabric?.Name, variant.Color.Name }.Where(n => !string.IsNullOrWhiteSpace(n)));

    public async Task<List<SaleProduct>> ProductsAsync(int storeN, string? q, CancellationToken ct, int[]? ids = null)
    {
        if (await CompanyAsync(ct) is not { } company ||
            await Stores(company.N).SingleOrDefaultAsync(s => s.N == storeN, ct) is not { } store) return [];
        return await CatalogProductsAsync(q, ids, store, company.N, ct);
    }

    // A standalone invoice can be prepared before the goods reach any store.
    internal async Task<List<SaleProduct>> CatalogProductsAsync(string? q, int[]? ids, Store? store, int companyN, CancellationToken ct)
    {
        var storeN = store?.N;
        var query = Catalog();
        if (ids != null) query = query.Where(p => ids.Contains(p.N));
        else if (q?.Trim() is { Length: >= 1 and <= 120 } term)
            query = query.Where(p => EF.Functions.Collate(p.Name, "Cyrillic_General_CI_AS").Contains(term) ||
                EF.Functions.Collate(p.Sku, "Latin1_General_100_CI_AS").Contains(term) ||
                p.Variants.Any(v => EF.Functions.Collate(v.Sku, "Latin1_General_100_CI_AS").Contains(term)));
        else if (string.IsNullOrWhiteSpace(q))
            query = query.Where(p => storeN == null || p.IsService || db.StoreStocks.Any(s => s.StoreN == storeN &&
                s.ProductN == p.N && s.Quantity > s.ReservedQuantity));
        else return [];
        var products = await query.OrderBy(p => p.Name).ThenBy(p => p.N).Take(ids?.Length ?? 24).ToListAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var keys = products.Select(p => p.N).ToArray();
        var local = store == null ? null : await db.StoreStocks.Where(s => s.StoreN == storeN && keys.Contains(s.ProductN))
            .ToDictionaryAsync(s => (s.ProductN, s.VariantN), s => s.Quantity - s.ReservedQuantity, ct);
        var free = store?.IncludeInAvailability == true ? await WarehouseAvailability.FreeAsync(db, companyN, keys, now, ct) : null;
        var result = new List<SaleProduct>();
        foreach (var product in products)
        {
            void Add(ProductVariant? variant)
            {
                var key = (product.N, variant?.N);
                var available = Math.Min(local?.GetValueOrDefault(key) ?? 0, free?.GetValueOrDefault(key) ?? int.MaxValue);
                var name = variant == null ? product.Name : product.Name + " · " + VariantName(variant);
                var price = variant == null ? product.GetDiscountedPrice(now) : product.GetVariantPrice(variant, now);
                result.Add(new(product.N, variant?.N, name, variant?.Sku ?? product.Sku, price, available, product.IsService));
            }
            if (product.OptionKind == ProductOptionKind.None) Add(null);
            else foreach (var variant in product.GetSelectableVariants()) Add(variant);
        }
        return ids != null ? result : result.OrderByDescending(x => x.Sku.Equals(q?.Trim(), StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(x => x.IsService || x.Available > 0).Take(60).ToList();
    }

    private Task<Dictionary<int, decimal>> IncreasesAsync(int[] receipts, CancellationToken ct) =>
        db.InvoiceDebitLines.Where(l => l.LineType == InvoiceLineType.Debit && l.Invoice.Details!.DocumentN.HasValue &&
                receipts.Contains(l.Invoice.Details.DocumentN.Value) && l.Invoice.Status == "Issued" &&
                l.Invoice.InvoiceTypeN == InvoiceType.Debit && l.Invoice.Direction == DocumentDirection.Outgoing &&
                l.SourceInvoiceItemN != null &&
                l.SourceInvoiceItem!.InvoiceN == l.Invoice.Details.SourceInvoiceN &&
                l.SourceInvoiceItem.LineType == InvoiceLineType.Sale && l.SourceInvoiceItem.DocumentItemN != null)
            .GroupBy(l => l.SourceInvoiceItem!.DocumentItemN!.Value)
            .Select(g => new { N = g.Key, Total = g.Sum(l => l.TotalAmount) })
            .ToDictionaryAsync(g => g.N, g => g.Total, ct);

    internal async Task<List<CreditOption>> OptionsAsync(Document sale, CancellationToken ct)
    {
        if (sale.Items.Any(i => i.IsCatalogueIssue)) return [];
        var credits = await db.DocumentItems.AsNoTracking().Where(i => i.Document.SourceDocumentN == sale.N &&
            i.Document.DocumentTypeN == DocumentType.Credit && i.Document.Direction == DocumentDirection.Outgoing).ToListAsync(ct);
        return SaleRules.Remaining(sale.Items, credits, await IncreasesAsync([sale.N], ct));
    }

    public async Task<SalesPage?> FormAsync(SaleInput input, bool initial, CancellationToken ct)
    {
        var page = new SalesPage { Input = input, Today = PaymentRules.Today(clock) };
        if (await CompanyAsync(ct) is not { } company)
        {
            page.Error = "Първо изберете собствена фирма в „Служебни регистри“.";
            return page;
        }
        if (initial) { input.CompanyN = company.N; input.SubmissionId = Guid.NewGuid(); }
        if (input.CompanyN != company.N) return null;
        page.SalesActive = await WarehouseCutover.ActiveCompanyAsync(db, ct) == company.N;
        var mode = await OrderDocumentModes.GetAsync(db, ct);
        page.AccountingEnabled = mode == OrderDocumentMode.Accounting;
        if (page.SalesActive && mode == OrderDocumentMode.OrdersOnly) page.Error = OrderDocumentModes.StockDisabled;
        if (input.SourceInvoiceN is int invoiceN)
        {
            var source = await CreditInvoiceSourceAsync(false, invoiceN, ct, input.SourceDocumentN);
            if (!input.IssueCreditNote || source is not { ReceiptN: int receiptN, Available: > 0 } ||
                !initial && input.SourceDocumentN != receiptN) return null;
            page.CreditSource = source;
            input.SourceDocumentN = receiptN;
        }
        var stores = await Stores(company.N).OrderByDescending(s => s.StoreType == StoreType.Shop)
            .ThenBy(s => s.Partner.SiteName).Select(s => new { s.N, s.Partner.SiteName, s.StoreType }).ToListAsync(ct);
        page.Stores = stores.Select(s => new WarehouseOption(s.N, s.SiteName)).ToList();
        if (!input.SourceDocumentN.HasValue)
            page.Methods = await db.PaymentMethods.Where(m => m.IsActive)
                .OrderByDescending(m => m.Name == "В брой").ThenBy(m => m.N)
                .Select(m => new WarehouseOption(m.N, m.Name)).ToListAsync(ct);
        if (input.SourceDocumentN is int sourceN)
        {
            var sale = await Documents(company.N).Include(d => d.Items).SingleOrDefaultAsync(d =>
                d.N == sourceN && d.DocumentTypeN == DocumentType.Receipt && d.OrderN != null, ct);
            if (sale == null) return null;
            input.StoreN = sale.StoreN;
            page.SourceNumber = sale.Number;
            page.SourceInvoice = await InvoiceLinkAsync(sale.N, company.N, ct);
            page.PartnerName = Party(sale.PartnerSnapshot, true);
            page.CreditOptions = await OptionsAsync(sale, ct);
            if (page.CreditSource != null)
            {
                if (page.SourceInvoice?.N != page.CreditSource.InvoiceN) return null;
                page.CreditOptions.RemoveAll(row => row.Amount <= 0);
                if (page.CreditOptions.Count == 0) return null;
            }
            if (initial) input.SourceDocumentItemN = page.CreditOptions.FirstOrDefault()?.N;
        }
        else if (input.OrderN is int orderN)
        {
            page.Order = await db.Orders.AsNoTracking().Include(o => o.OrderItems).SingleOrDefaultAsync(o => o.N == orderN, ct);
            if (page.Order == null) return null;
            page.CanChoosePartner = await CanChooseBuyerAsync(page.Order, ct);
            if (!page.CanChoosePartner)
            {
                if (input.PartnerN.HasValue && input.PartnerN != page.Order.PartnerN)
                    page.Error = "Получателят трябва да съвпада с фирмата или обекта по поръчката.";
                input.PartnerN = page.Order.PartnerN;
            }
            if (initial)
            {
                input.IssueInvoice = page.AccountingEnabled && !page.IsLate && !string.IsNullOrWhiteSpace(page.Order.InvoiceDetails);
                input.Version = Convert.ToBase64String(page.Order.RowVersion);
                input.Waybill = page.Order.WaybillNumber;
                var held = await db.StoreReservations.Where(r => r.OrderItem.OrderN == orderN)
                    .Select(r => r.StoreStock.StoreN).Distinct().Take(2).ToListAsync(ct);
                if (held.Count == 1) input.StoreN = held[0];
            }
            if (page.IsLate)
            {
                var proof = await LateReceiptPlan.ReadAsync(db, page.Order, company.N, page.Today, ct);
                page.Error ??= proof.Error;
                page.HandoverOn = proof.Plan?.HandoverOn;
                page.StockEffect = proof.Plan?.Description;
                page.Payments = await db.OrderPayments.Where(p => p.OrderN == orderN).OrderBy(p => p.PaidOn).ThenBy(p => p.N)
                    .Select(p => new ReceiptPayment(p.N, p.PaidOn, p.MethodName, p.Amount)).ToListAsync(ct);
                if (initial)
                {
                    input.Status = page.Order.Status;
                    input.StoreN = proof.Plan?.StoreN ?? input.StoreN;
                    input.Waybill = null;
                    input.PayType = page.Methods.FirstOrDefault(m => m.Name == page.Payments.LastOrDefault()?.Method)?.N;
                }
                if (proof.Plan?.StoreN is int fixedStore) page.Stores.RemoveAll(s => s.N != fixedStore);
            }
            else if (page.Order.Status != OrderStatus.Confirmed) page.Error = "Изберете потвърдена или предадена поръчка.";
        }
        else
        {
            page.CanChoosePartner = true;
            if (initial) input.MethodN = page.Methods.FirstOrDefault()?.N;
            if (input.Lines.Count is > 0 and <= 100)
                page.Products = await ProductsAsync(input.StoreN, null, ct, input.Lines.Select(x => x.ProductN).Distinct().ToArray());
        }
        if (!input.SourceDocumentN.HasValue)
        {
            if (input.PartnerN.HasValue)
            {
                page.PartnerName = await Customers(company.N).Where(p => p.N == input.PartnerN)
                    .Select(p => EF.Functions.Collate(p.Code, "Cyrillic_General_CI_AS") + " · " + p.SiteName)
                    .SingleOrDefaultAsync(ct);
                if (page.PartnerName == null) page.Error ??= "Проверете дали избраният контрагент е активен.";
            }
            if (page.CanChoosePartner && !string.IsNullOrWhiteSpace(page.Order?.InvoiceDetails))
                page.RequestedPartner = await RequestedPartnerAsync(company.N, page.Order.InvoiceDetails, ct);
        }
        if (initial && input.StoreN == 0 && (stores.Count == 1 || stores.Count(s => s.StoreType == StoreType.Shop) == 1))
            input.StoreN = stores[0].N;
        return page;
    }

    // Both registers filter the expected label frozen on each document. Keep older names selectable.
    private async Task<DocumentMethodFilter> MethodFilterAsync(string? selected, IQueryable<string?> labels, CancellationToken ct)
    {
        var options = await labels.Where(name => name != null && name != "").Select(name => name!)
            .Union(db.PaymentMethods.Where(m => m.IsActive).Select(m => m.Name))
            .OrderBy(name => name).ToListAsync(ct);
        return new(selected, options);
    }

    // Apply the same scope before filtering, counting, paging and reading details.
    // Only outgoing receipts and credits belong to Sales.View by itself.
    public static IQueryable<Document> VisibleDocuments(IQueryable<Document> documents, WarehousePermissions access) =>
        documents.Where(d => d.DocumentTypeN == DocumentType.Receipt || d.DocumentTypeN == DocumentType.Credit
            ? d.Direction == DocumentDirection.Outgoing ? access.Sales
                : d.DocumentTypeN == DocumentType.Receipt ? access.Deliveries : access.Purchase
            : access.Stock);

    public async Task<SalesRegister> RegisterAsync(SalesFilter filter, WarehousePermissions access, CancellationToken ct)
    {
        filter.PageSize = ReportPager.Normalize(filter.PageSize);
        var page = new SalesRegister { Filter = filter };
        if (await CompanyAsync(ct) is not { } company) return page;
        page.CompanyName = company.SiteName;
        page.SalesActive = await WarehouseCutover.ActiveCompanyAsync(db, ct) == company.N;
        var stores = await db.Stores.Where(s => s.Partner.CompanyPartnerN == company.N).OrderBy(s => s.Partner.SiteName)
            .Select(s => new { s.N, s.Partner.SiteName, s.Partner.IsActive }).ToListAsync(ct);
        page.Stores = stores.Select(s => new WarehouseOption(s.N, s.SiteName)).ToList();
        page.OperationStoreN = stores.FirstOrDefault(s => s.N == filter.StoreN && s.IsActive)?.N;
        page.Types = await db.DocumentTypes.Where(t => access.Stock ||
                t.N == DocumentType.Receipt || t.N == DocumentType.Credit)
            .OrderBy(t => t.N).Select(t => new WarehouseOption(t.N, t.Name)).ToListAsync(ct);
        var query = VisibleDocuments(RegisterDocuments(company.N), access);
        page.Methods = await MethodFilterAsync(filter.Method, query.Select(d => d.PaymentMethod), ct);
        if (filter.Method == DocumentMethodFilter.Unspecified)
            query = query.Where(d => string.IsNullOrEmpty(d.PaymentMethod));
        else if (!string.IsNullOrEmpty(filter.Method))
            query = query.Where(d => d.PaymentMethod == filter.Method);
        if (filter.StoreN.HasValue) query = query.Where(d => d.StoreN == filter.StoreN);
        if (filter.TypeN.HasValue) query = query.Where(d => d.DocumentTypeN == filter.TypeN);
        if (filter.Direction is DocumentDirection.Incoming or DocumentDirection.Outgoing)
            query = query.Where(d => d.Direction == filter.Direction);
        if (filter.OrderN.HasValue) query = query.Where(d => d.OrderN == filter.OrderN);
        if (filter.From.HasValue) query = query.Where(d => d.DocumentDate >= filter.From);
        if (filter.To.HasValue) query = query.Where(d => d.DocumentDate <= filter.To);
        query = SearchDocuments(query, filter.Q);
        page.Count = await query.CountAsync(ct);
        filter.Page = Math.Clamp(filter.Page, 1, page.Pages);
        var records = await (from d in query
            join type in db.DocumentTypes on d.DocumentTypeN equals type.N
            orderby d.DocumentDate descending, d.N descending
            select new { d.N, d.Number, TypeN = type.N, type.Name, d.Direction, d.DocumentDate,
                Store = d.Store.Partner.SiteName, Partner = d.Partner!.SiteName, d.OrderN,
                TotalAmount = d.DocumentTypeN == DocumentType.Receipt || d.DocumentTypeN == DocumentType.Credit
                    ? d.Direction == DocumentDirection.Outgoing || access.Purchase ? d.TotalAmount : (decimal?)null
                    : !access.Cost ? null : d.DocumentTypeN == DocumentType.Inventory || d.DocumentTypeN == DocumentType.OrderIssue
                        ? d.Items.Sum(i => i.StockValue) ?? 0m : d.TotalAmount,
                d.IssuerSnapshot, d.PartnerSnapshot, d.PaymentMethod, IsReplacement = d.OriginalCreatedAtUtc.HasValue &&
                    (!d.HandoverOn.HasValue || db.ReceiptReplacements.Any(r => r.ReplacementN == d.N)) })
            .Skip((filter.Page - 1) * filter.PageSize).Take(filter.PageSize).ToListAsync(ct);
        page.Rows = records.Select(d =>
        {
            var sale = d.Direction == DocumentDirection.Outgoing && d.TypeN is DocumentType.Receipt or DocumentType.Credit;
            var typeName = DocumentType.DisplayName(d.TypeN, d.Direction, d.Name);
            return new SalesRow(d.N, d.Number, d.TypeN, typeName, d.Direction, d.DocumentDate,
                sale ? Party(d.IssuerSnapshot, true) : d.Store, sale ? Party(d.PartnerSnapshot, true) : d.Partner,
                d.OrderN, d.TotalAmount, d.PaymentMethod) { IsReplacement = d.IsReplacement };
        }).ToList();
        return page;
    }

    private IQueryable<Document> SearchDocuments(IQueryable<Document> query, string? q)
    {
        if (q?.Trim().TrimStart('#', '№', ' ') is { Length: > 0 } term)
        {
            if (term.Length > 120) term = term[..120];
            int.TryParse(term, out var orderN);
            query = query.Where(d => d.Number.Contains(term) || d.OrderN == orderN ||
                d.StandaloneInvoice != null && d.StandaloneInvoice.Invoice.Number.Contains(term) ||
                d.OrderN != null && db.Orders.Any(o => o.N == d.OrderN && o.ContactName != null && o.ContactName.Contains(term)) ||
                d.Partner != null && d.Partner.SiteName.Contains(term) ||
                d.PartnerSnapshot != null && d.PartnerSnapshot.Contains(term) ||
                d.Items.Any(i => i.Name.Contains(term) || i.Sku != null && i.Sku.Contains(term)));
        }
        return query;
    }

    public static IQueryable<Order> OrdersForReceipt(IQueryable<Order> orders, IQueryable<Document> documents) =>
        orders.Where(o => (o.Status == OrderStatus.Confirmed || o.Status == OrderStatus.Shipped ||
            o.Status == OrderStatus.Delivered && o.DeliveredOn.HasValue) &&
            !documents.Any(d => !d.IsCancelled && d.OrderN == o.N && d.DocumentTypeN == DocumentType.Receipt &&
                d.Direction == DocumentDirection.Outgoing));

    // A direct sale keeps its original channel. Only undoing the handover makes its
    // payments eligible as deposits, including after the goods are handed over again.
    internal static IQueryable<int> ReopenedHandoverOrders(IQueryable<Document> documents, int companyN) =>
        documents.Where(d => d.IsCancelled && d.OrderN.HasValue && d.DocumentTypeN == DocumentType.Receipt &&
            d.Direction == DocumentDirection.Outgoing && d.Store.Partner.CompanyPartnerN == companyN &&
            d.History.Any(h => h.Action == "HandoverCancelled")).Select(d => d.OrderN!.Value);

    public static IQueryable<Document> ReceiptsForCredit(IQueryable<Document> documents, IQueryable<Order> orders,
        IQueryable<DocumentItem> items, IQueryable<InvoiceItem>? debits = null)
    {
        // A price-only credit may consume all value while physical goods can still be returned.
        var returns = items.Where(i => !i.ValueOnly && i.Document.DocumentTypeN == DocumentType.Credit &&
            i.Document.Direction == DocumentDirection.Outgoing);
        var issued = orders.Where(o => o.Status == OrderStatus.Delivered || o.Status == OrderStatus.Shipped);
        // Added services have no receipt line and cannot be returned as goods.
        var balances = debits == null
            ? issued.Select(o => new { o.N, HasValue = o.TotalAmount + o.DebitedAmount > o.CreditedAmount })
            : issued.Select(o => new { o.N, HasValue = o.TotalAmount + o.DebitedAmount - o.CreditedAmount >
                debits.Where(l => l.Invoice.Details!.OrderN == o.N && l.Invoice.Status == "Issued" &&
                    l.Invoice.Direction == DocumentDirection.Outgoing &&
                    l.LineType == InvoiceLineType.AdditionalService).Sum(l => l.TotalAmount) });
        return documents.Where(d => !d.IsCancelled && d.DocumentTypeN == DocumentType.Receipt &&
            d.Direction == DocumentDirection.Outgoing && d.Store.Partner.IsActive && !d.Items.Any(i => i.IsCatalogueIssue) &&
            balances.Any(o => o.N == d.OrderN && (o.HasValue ||
                d.Items.Any(i => !i.IsService && Math.Abs(i.Quantity) >
                    returns.Where(c => c.SourceDocumentItemN == i.N).Sum(c => c.Quantity)))));
    }

    public async Task<SalesSources?> SourcesAsync(SaleSourcePurpose purpose, string? q, int page, int pageSize,
        CancellationToken ct, bool externalSale = false)
    {
        if (await CompanyAsync(ct) is not { } company ||
            await WarehouseCutover.ActiveCompanyAsync(db, ct) != company.N) return null;
        var search = q?.Trim().TrimStart('#', '№', ' ');
        if (search?.Length > 120) search = search[..120];
        pageSize = ReportPager.Normalize(pageSize);
        if (purpose == SaleSourcePurpose.Sale)
        {
            var orders = OrdersForReceipt(db.Orders.AsNoTracking(), db.Documents);
            if (!string.IsNullOrEmpty(search))
            {
                int.TryParse(search, out var number);
                orders = orders.Where(o => o.N == number || o.ContactName != null && o.ContactName.Contains(search) ||
                    o.ContactPhone != null && o.ContactPhone.Contains(search) ||
                    o.OrderItems.Any(i => i.ProductName != null && i.ProductName.Contains(search)));
            }
            var count = await orders.CountAsync(ct);
            page = Math.Clamp(page, 1, ReportPager.PageCount(count, pageSize));
            var rows = await orders.OrderByDescending(o => o.CreatedAt).ThenByDescending(o => o.N)
                .Skip((page - 1) * pageSize).Take(pageSize)
                .Select(o => new SalesSource(o.N, OrderTime.Day(o.CreatedAt), o.ContactName, o.TotalAmount,
                    o.ContactPhone, o.OrderItems.Any(i => !i.IsService && i.IndividualManufacture && i.ReadyQuantity < i.Quantity),
                    null, null, null) { Late = o.Status != OrderStatus.Confirmed }).ToListAsync(ct);
            return new(purpose, search, page, pageSize, count, rows);
        }

        var matches = SearchDocuments(Documents(company.N), search);
        var sales = purpose == SaleSourcePurpose.Invoice
            ? AvailableReceipts(company.N, matches, externalSale)
            : ReceiptsForCredit(matches, db.Orders, db.DocumentItems, db.InvoiceDebitLines);
        var total = await sales.CountAsync(ct);
        page = Math.Clamp(page, 1, ReportPager.PageCount(total, pageSize));
        var receipts = await sales.OrderByDescending(d => d.DocumentDate).ThenByDescending(d => d.N)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(d => new { d.N, d.Number, d.OrderN, d.DocumentDate, d.PartnerSnapshot, d.IssuerSnapshot,
                d.TotalAmount, d.DepositAtIssue })
            .ToListAsync(ct);
        return new(purpose, search, page, pageSize, total, receipts.Select(d => new SalesSource(d.OrderN!.Value,
            d.DocumentDate, Party(d.PartnerSnapshot, true), d.TotalAmount, ReceiptN: d.N, Number: d.Number,
            Store: Party(d.IssuerSnapshot, true), HasDeposit: d.DepositAtIssue > 0)).ToList());
    }

    internal static string Party(string? snapshot, bool site)
    {
        if (string.IsNullOrWhiteSpace(snapshot)) return "";
        using var json = JsonDocument.Parse(snapshot);
        var data = json.RootElement;
        if (site && data.TryGetProperty("Site", out var obj)) data = obj;
        return data.TryGetProperty("SiteName", out var name) ? name.GetString() ?? "" : "";
    }

    private static string Details(string? snapshot, bool site)
    {
        if (string.IsNullOrWhiteSpace(snapshot)) return "";
        using var json = JsonDocument.Parse(snapshot);
        var root = json.RootElement;
        var address = site && root.TryGetProperty("Site", out var obj) ? obj : root;
        static string? Read(JsonElement data, string key) =>
            data.TryGetProperty(key, out var value) ? value.GetString() : null;
        var company = site && Read(root, "SiteName") != Read(address, "SiteName") ? Read(root, "SiteName") : null;
        var fields = new[] { company, Read(root, "RegistrationNumber"), Read(root, "VatNumber"),
            Read(address, "City"), Read(address, "Address") };
        return string.Join(" · ", fields.Where(x => !string.IsNullOrWhiteSpace(x)));
    }

    internal static SalesDocumentPage Describe(Document d, decimal paid, decimal balance, decimal credited,
        string? source, decimal debited = 0) =>
        new()
        {
            Document = d, SourceNumber = source, CompanyName = Party(d.IssuerSnapshot, false),
            StoreName = Party(d.IssuerSnapshot, true), PartnerName = Party(d.PartnerSnapshot, true),
            CompanyDetails = Details(d.IssuerSnapshot, false), PartnerDetails = Details(d.PartnerSnapshot, true),
            PaidAtIssue = d.PaidAtIssue, DueAtIssue = d.DueAtIssue, Deposit = d.DepositAtIssue,
            Paid = paid, Due = balance, Credited = credited, Debited = debited
        };

    // Legacy document links may point to stock entries. Never load their prices or items for a redirect.
    internal async Task<bool> CanOpenStockDocumentAsync(int n, WarehousePermissions access, CancellationToken ct) =>
        (access.Stock || access.Deliveries || access.Purchase) && await CompanyAsync(ct) is { } company &&
        await VisibleDocuments(RegisterDocuments(company.N), access with { Sales = false }).AnyAsync(d => d.N == n, ct);

    public async Task<SalesDocumentPage?> DetailAsync(int n, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company) return null;
        var doc = await Documents(company.N).Include(d => d.Items.OrderBy(i => i.N)).Include(d => d.History)
            .Include(d => d.SourceDocument).AsSplitQuery().SingleOrDefaultAsync(d => d.N == n, ct);
        if (doc == null) return null;
        if (doc.StandaloneInvoiceN is int standaloneN)
        {
            var billed = await StandaloneSales(company.N).Where(i => i.N == standaloneN)
                .Select(i => new { i.Number, i.TotalAmount, i.Standalone!.DebitedAmount,
                    Paid = db.StandalonePayments.Where(p =>
                        (p.StandaloneInvoice.LedgerN ?? p.InvoiceN) == (i.Standalone!.LedgerN ?? i.N)).Sum(p => p.Amount) })
                .SingleOrDefaultAsync(ct);
            if (billed == null) return null;
            var handover = Describe(doc, billed.Paid, billed.TotalAmount + billed.DebitedAmount - billed.Paid,
                0, null, billed.DebitedAmount);
            handover.Invoice = new(standaloneN, billed.Number);
            return handover;
        }
        var current = await db.Orders.Where(o => o.N == doc.OrderN)
            .Select(o => new { o.Status, o.TotalAmount, o.CreditedAmount, o.DebitedAmount,
                Paid = o.Payments.Sum(p => (decimal?)p.Amount) ?? 0m })
            .SingleAsync(ct);
        var page = Describe(doc, current.Paid, current.TotalAmount + current.DebitedAmount - current.CreditedAmount - current.Paid,
            current.CreditedAmount, doc.SourceDocument?.Number, current.DebitedAmount);
        if (doc.OrderN is int orderN)
            page.Settlement = (await PaymentSettlementRules.ForOrderAsync(db, orderN, ct))
                .SingleOrDefault(s => s.DocumentN == n);
        page.Invoice = await InvoiceLinkAsync(doc.SourceDocumentN ?? n, company.N, ct);
        var report = await db.SalesReportSources.Where(s => s.DocumentN == n && s.Report.CompanyN == company.N)
            .Select(s => new { s.Report.Period, s.Report.Invoice.Number,
                Single = s.Report.IsSingle ? s.Report.Snapshot : null }).SingleOrDefaultAsync(ct);
        if (report?.Single != null)
            page.SingleReport = SalesReportRules.Read(report.Single);
        else if (report != null)
        {
            page.ReportMonth = SalesReportRules.Month(report.Period);
            page.ReportNumber = report.Number;
        }
        if (doc.DocumentTypeN == DocumentType.Receipt && page.Invoice != null &&
            await db.ActiveInvoices.AnyAsync(i => i.N == page.Invoice.N && i.InvoiceTypeN == InvoiceType.Sale &&
                i.Direction == DocumentDirection.Outgoing &&
                !db.ExternalSaleFiles.Any(f => f.InvoiceN == i.N) && (i.SubmissionId == doc.SubmissionId ||
                    i.Receipts.Count == 1 && db.ReceiptReplacements.Any(r =>
                        r.ReplacementN == doc.N && r.Cancellation.ReplacementN == i.N)), ct))
            page.PairedInvoice = await IssuedInvoiceAsync(page.Invoice.N, ct) as InvoicePreview;
        if (doc.DocumentTypeN == DocumentType.Receipt && await WarehouseCutover.ActiveCompanyAsync(db, ct) == company.N)
        {
            page.CanCredit = (await OptionsAsync(doc, ct)).Count != 0;
            page.CanRegisterExternalSale = page.Invoice == null && !doc.Items.Any(i => i.IsCatalogueIssue) &&
                current.Status is OrderStatus.Shipped or OrderStatus.Delivered && current.TotalAmount > 0 &&
                !await Reported(company.N).AnyAsync(d => d.N == n, ct);
            page.CanPreviewInvoice = page.CanRegisterExternalSale && current.TotalAmount > current.CreditedAmount;
            page.CanCombine = page.CanPreviewInvoice && await CompanySales(company.N).AnyAsync(d => d.N == n, ct);
        }
        page.Related = await Documents(company.N).Where(d => d.N == doc.SourceDocumentN || d.SourceDocumentN == n)
            .OrderBy(d => d.N).Select(d => new WarehouseOption(d.N, (d.DocumentTypeN == DocumentType.Receipt
                ? "Стокова разписка №" : "Кредитна разписка №") + d.Number)).ToListAsync(ct);
        return page;
    }
}
