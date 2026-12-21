using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed class WarehouseReconciliationQuery(ShopDbContext db, DateTime now)
{
    // Historical order snapshots use the database collation, catalogue codes use Latin1.
    private const string SkuCollation = "Latin1_General_100_CI_AS";
    private const string NameCollation = "Cyrillic_General_CI_AS";

    // Match StockReservationReader: a paid pending order remains active after the normal deadline.
    public static IQueryable<OrderItem> OpenLines(IQueryable<OrderItem> lines, DateTime at) =>
        lines.Where(i => !i.IsService && (i.Order.Status == OrderStatus.Confirmed ||
            i.Order.Status == OrderStatus.Pending && (i.Order.ExpiresAtUtc == null || i.Order.ExpiresAtUtc > at ||
                (i.Order.Payments.Sum(p => (decimal?)p.Amount) ?? 0m) > 0m)));

    private IQueryable<StoreStock> Stocks(int? companyN) =>
        db.StoreStocks.AsNoTracking().Where(s => s.Store.Partner.CompanyPartnerN == companyN);

    public async Task LoadPositionsAsync(WarehouseReconciliation model, CancellationToken ct)
    {
        var open = OpenLines(db.OrderItems, now);
        var stocks = Stocks(model.CompanyN);
        // Keep unresolved rows even when the catalogue option kind has since changed.
        var keys = db.Products.Where(p => !p.IsService && p.OptionKind == ProductOptionKind.None)
            .Select(p => new { ProductN = p.N, VariantN = (int?)null })
            .Union(db.ProductVariants.Where(v => !v.Product.IsService).Select(v => new { v.ProductN, VariantN = (int?)v.N }))
            .Union(open.Select(i => new { i.ProductN, i.VariantN }))
            .Union(stocks.Select(s => new { s.ProductN, s.VariantN }));
        var byLine = open.GroupBy(i => new { i.ProductN, i.VariantN }).Select(g => new
        {
            g.Key.ProductN, g.Key.VariantN,
            Open = g.Sum(i => (long)i.Quantity),
            Pending = g.Sum(i => i.Order.Status == OrderStatus.Pending ? (long)i.ReservedQuantity : 0L),
            Held = g.Sum(i => i.ReservedQuantity > i.DeductedQuantity ? (long)i.ReservedQuantity - i.DeductedQuantity : 0L),
            Deducted = g.Sum(i => (long)i.DeductedQuantity),
            Ready = g.Sum(i => (long)i.ReadyQuantity)
        });
        var byStock = stocks.GroupBy(s => new { s.ProductN, s.VariantN }).Select(g => new
        {
            g.Key.ProductN, g.Key.VariantN,
            Physical = g.Sum(s => (long)s.Quantity),
            Site = g.Sum(s => s.Store.IncludeInAvailability && s.Store.Partner.IsActive ? (long)s.Quantity - s.ReservedQuantity : 0L),
            Reserved = g.Sum(s => (long)s.ReservedQuantity)
        });
        var rows =
            from key in keys
            join p in db.Products on key.ProductN equals p.N
            join variant in db.ProductVariants on key.VariantN equals variant.N into variants
            from v in variants.DefaultIfEmpty()
            join legacy in byLine on new { key.ProductN, Variant = key.VariantN ?? 0 }
                equals new { legacy.ProductN, Variant = legacy.VariantN ?? 0 } into holds
            from h in holds.DefaultIfEmpty()
            join inventory in byStock on new { key.ProductN, Variant = key.VariantN ?? 0 }
                equals new { inventory.ProductN, Variant = inventory.VariantN ?? 0 } into counts
            from s in counts.DefaultIfEmpty()
            select new
            {
                key.ProductN, key.VariantN, p.Name, ProductCode = p.Sku,
                Sku = EF.Functions.Collate(v.Sku, SkuCollation) ?? p.Sku,
                Variant = v.Color.Name,
                Catalog = key.VariantN.HasValue ? v.StockQuantity : p.StockQuantity,
                Site = (long?)s.Site ?? 0L, Pending = (long?)h.Pending ?? 0L,
                Open = (long?)h.Open ?? 0L, Held = (long?)h.Held ?? 0L,
                Deducted = (long?)h.Deducted ?? 0L, Ready = (long?)h.Ready ?? 0L,
                Physical = (long?)s.Physical, Reserved = (long?)s.Reserved ?? 0L
            };
        if (!string.IsNullOrEmpty(model.Q))
        {
            var term = model.Q;
            rows = rows.Where(r => r.Name.Contains(term) || r.ProductCode.Contains(term) ||
                r.Sku.Contains(term) || r.Variant.Contains(term));
        }
        rows = model.State switch
        {
            "missing" => rows.Where(r => !r.Physical.HasValue || !model.Active && !r.Catalog.HasValue),
            "open" => rows.Where(r => r.Open > 0),
            "difference" when model.Active => rows.Where(r => !r.Physical.HasValue || r.Pending > r.Site ||
                r.Held - r.Pending + r.Ready != r.Reserved),
            "difference" => rows.Where(r => !r.Physical.HasValue || !r.Catalog.HasValue ||
                (r.Catalog > r.Held ? (long)r.Catalog.GetValueOrDefault() - r.Held : 0L) != r.Physical - r.Reserved ||
                r.Held + r.Deducted + r.Ready != r.Reserved),
            _ => rows
        };
        var summary = await rows.GroupBy(r => 1).Select(g => new
        {
            Count = g.Count(), Physical = g.Sum(r => r.Physical ?? 0L), Reserved = g.Sum(r => r.Reserved),
            Open = g.Sum(r => r.Open), Deducted = g.Sum(r => r.Deducted)
        }).SingleOrDefaultAsync(ct);
        if (summary == null) return;
        model.Count = summary.Count;
        model.Physical = summary.Physical;
        model.Reserved = summary.Reserved;
        model.Open = summary.Open;
        model.Deducted = summary.Deducted;
        model.Page = Math.Min(model.PageCount, model.Page);
        model.Positions = await rows.OrderBy(r => r.Name).ThenBy(r => r.ProductN).ThenBy(r => r.VariantN)
            .Skip((model.Page - 1) * model.Size).Take(model.Size)
            .Select(r => new ReconciliationPosition(r.ProductN, r.VariantN, r.Sku, r.Name, r.Variant,
                r.Catalog, r.Held, r.Deducted, r.Ready, r.Open, r.Physical, r.Reserved, model.Active, r.Pending, r.Site)).ToListAsync(ct);
    }

    public async Task LoadLinesAsync(WarehouseReconciliation model, CancellationToken ct)
    {
        var query = OpenLines(db.OrderItems.AsNoTracking(), now);
        if (model.OrderN.HasValue) query = query.Where(i => i.OrderN == model.OrderN);
        if (model.ProductN.HasValue) query = query.Where(i => i.ProductN == model.ProductN && i.VariantN == model.VariantN);
        model.Count = await query.CountAsync(ct);
        model.Page = Math.Min(model.PageCount, model.Page);
        model.Lines = await query.OrderBy(i => i.Order.CreatedAt).ThenBy(i => i.OrderN).ThenBy(i => i.N)
            .Skip((model.Page - 1) * model.Size).Take(model.Size)
            .Select(i => new ReconciliationOrderLine(i.N, i.OrderN, i.Order.RowVersion, i.Order.Status, i.ProductN, i.VariantN,
                EF.Functions.Collate(i.ProductName!, NameCollation) ?? i.Product.Name, i.VariantName,
                EF.Functions.Collate(i.Sku!, SkuCollation) ?? i.Product.Sku, i.Quantity, i.ReservedQuantity,
                i.DeductedQuantity, i.ReadyQuantity, i.IndividualManufacture)).ToListAsync(ct);
        if (model.Lines.Count == 0) return;
        var ids = model.Lines.Select(i => i.N).ToArray();
        var products = model.Lines.Select(i => i.ProductN).Distinct().ToArray();
        var variants = model.Lines.Select(i => i.VariantN ?? 0).Distinct().ToArray();
        model.Stocks = await Stocks(model.CompanyN)
            .Where(s => s.Store.Partner.IsActive && products.Contains(s.ProductN) && variants.Contains(s.VariantN ?? 0))
            .OrderBy(s => s.Store.Partner.SiteName).ThenBy(s => s.N)
            .Select(s => new ReconciliationStock(s.N, s.ProductN, s.VariantN, s.Store.Partner.SiteName,
                s.Quantity, s.ReservedQuantity, s.RowVersion)).ToListAsync(ct);
        var positions = model.Stocks.Select(s => s.N).ToHashSet();
        var lines = model.Lines.ToDictionary(l => l.N);
        var holds = await db.StoreReservations.AsNoTracking().Where(r => ids.Contains(r.OrderItemN))
            .Select(r => new { r.OrderItemN, r.StoreStockN, r.Quantity }).ToListAsync(ct);
        foreach (var hold in holds)
        {
            var line = lines[hold.OrderItemN];
            if (positions.Contains(hold.StoreStockN)) line.Allocations.Add(hold.StoreStockN, hold.Quantity);
            else line.OtherCompanyAllocated += hold.Quantity;
        }
    }
}
