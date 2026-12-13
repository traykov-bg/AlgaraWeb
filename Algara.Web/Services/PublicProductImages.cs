using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services;

public static class PublicProductImages
{
    // Load only the cover and the requested variants, including what is needed
    // to check that each variant is still selectable in the public catalogue.
    public static async Task<Dictionary<int, Product>> LoadAsync(ShopDbContext db, int[] productIds,
        int[] variantIds, CancellationToken ct)
    {
        if (productIds.Length == 0) return [];
        var query = db.Products.AsNoTracking().Where(p => productIds.Contains(p.N) && p.IsActive && !p.IsService && !p.IsStaffOnly)
            .Include(p => p.Images.OrderBy(i => i.DisplayOrder).ThenBy(i => i.N).Take(1))
            .AsSplitQuery();
        if (variantIds.Length > 0)
            query = query.Include(p => p.Variants.Where(v => variantIds.Contains(v.N) && v.IsActive)).ThenInclude(v => v.Image)
                .Include(p => p.Variants).ThenInclude(v => v.Color).ThenInclude(c => c.Fabric)
                .Include(p => p.FabricSurcharges);
        return await query.ToDictionaryAsync(p => p.N, ct);
    }

    public static string? Resolve(Product product, ProductVariant? variant, PathString pathBase)
    {
        if (!product.IsActive || product.IsService || product.IsStaffOnly) return null;
        string? Local(string? source)
        {
            var url = StorefrontLink.Resolve(source, pathBase);
            return url?.StartsWith('/') == true ? url : null;
        }
        return Local(product.GetVariantImageUrl(variant)) ?? Local(product.GetMainImageUrl());
    }
}
