using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;

namespace Algara.Web.Services;

public static class AdminProductStock
{
    // A pending order has no store yet. Subtract it once per SKU, after combining
    // the stores included on the site, just as WarehouseAvailability.FreeAsync does.
    public static IQueryable<Position> Positions(ShopDbContext db, int companyN, DateTime now)
    {
        var stored = WarehouseAvailability.Included(db, companyN).Select(s => new
        {
            s.ProductN, s.VariantN, Physical = (long)s.Quantity, Reserved = (long)s.ReservedQuantity
        });
        var pending = WarehouseAvailability.Pending(db, now).Select(i => new
        {
            i.ProductN, i.VariantN, Physical = 0L, Reserved = (long)i.ReservedQuantity
        });
        return stored.Concat(pending)
            .GroupBy(s => new { s.ProductN, s.VariantN })
            .Select(g => new { g.Key.ProductN, g.Key.VariantN,
                Physical = g.Sum(s => s.Physical), Reserved = g.Sum(s => s.Reserved) })
            .Select(s => new Position
            {
                ProductN = s.ProductN, VariantN = s.VariantN, Physical = s.Physical, Reserved = s.Reserved,
                Free = s.Physical <= s.Reserved ? 0L : s.Physical - s.Reserved > int.MaxValue
                    ? int.MaxValue : s.Physical - s.Reserved
            });
    }

    public readonly struct Position
    {
        public int ProductN { get; init; }
        public int? VariantN { get; init; }
        public long Physical { get; init; }
        public long Reserved { get; init; }
        public long Free { get; init; }
    }

    public static IQueryable<AdminProductRow> List(ShopDbContext db, IQueryable<Product> products,
        int? companyN, bool showDetails, DateTime now)
    {
        var rows = products.Select(p => new
        {
            Product = p, Physical = (long?)null, Reserved = (long?)null,
            Units = p.IsService ? (long?)null : p.OptionKind == ProductOptionKind.None ? p.StockQuantity :
                p.Variants.Any(v => v.IsActive && !v.StockQuantity.HasValue) ? (long?)null :
                p.Variants.Where(v => v.IsActive).Sum(v => (long?)v.StockQuantity) ?? 0L
        });
        if (companyN is int active)
        {
            var totals = Positions(db, active, now)
                .Where(s => s.VariantN == null
                    ? db.Products.Any(p => p.N == s.ProductN && p.OptionKind == ProductOptionKind.None)
                    : db.ProductVariants.Any(v => v.ProductN == s.ProductN && v.N == s.VariantN && v.IsActive &&
                        v.Color.IsActive && (v.Product.OptionKind == ProductOptionKind.Color && v.Color.FabricN == null ||
                            v.Product.OptionKind == ProductOptionKind.Fabric && v.Color.FabricN.HasValue &&
                            v.Color.Fabric!.IsActive && v.Product.FabricSurcharges.Any(f => f.FabricN == v.Color.FabricN))))
                .GroupBy(s => s.ProductN)
                .Select(g => new Position
                {
                    ProductN = g.Key, Physical = g.Sum(s => s.Physical),
                    Reserved = g.Sum(s => s.Reserved), Free = g.Sum(s => s.Free)
                });
            rows = from p in products
                   join total in totals on p.N equals total.ProductN into matches
                   from t in matches.DefaultIfEmpty()
                   select new
                   {
                       Product = p,
                       Physical = showDetails && !p.IsService ? (long?)t.Physical ?? 0L : (long?)null,
                       Reserved = showDetails && !p.IsService ? (long?)t.Reserved ?? 0L : (long?)null,
                       Units = p.IsService ? (long?)null : (long?)t.Free ?? 0L
                   };
        }
        return from row in rows
               let p = row.Product
               select new AdminProductRow
               {
                   N = p.N, Sku = p.Sku, Name = p.Name, Price = p.Price,
                   CategoryName = p.Category == null ? null : p.Category.Name,
                   IsActive = p.IsActive, IsStaffOnly = p.IsStaffOnly, IsService = p.IsService, IsFeatured = p.IsFeatured,
                   ImageUrl = p.Images.OrderBy(i => i.DisplayOrder).ThenBy(i => i.N).Select(i => i.ImageUrl).FirstOrDefault() ?? p.ImageUrl,
                   VariantCount = p.Variants.Count(v => v.IsActive),
                   Units = row.Units, Physical = row.Physical, Reserved = row.Reserved
               };
    }
}
