using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Data.Repositories;

public partial class ProductRepository
{
    private async Task CheckSubCategoryAssignmentsAsync(Product product)
    {
        if (product.ProductSubCategories.Count == 0) return;
        // An administrator can remove a subcategory after form validation but before the product lock.
        // Retaining a legacy inactive association is allowed. Only new assignments must still be active.
        var ids = product.ProductSubCategories.Select(sc => sc.SubCategoryN).Distinct().ToList();
        var available = await _context.SubCategories.CountAsync(sc => ids.Contains(sc.N) && sc.CategoryN == product.CategoryN &&
            (sc.IsActive || sc.ProductSubCategories.Any(pc => pc.ProductN == product.N)));
        if (available != ids.Count)
            throw new DbUpdateConcurrencyException("A selected subcategory changed during the product edit.");
    }

    private async Task PrepareVariantCodesAsync(Product product)
    {
        var reserved = product.Variants.Where(v => !string.IsNullOrWhiteSpace(v.Sku))
            .Select(v => ProductSku.Normalize(v.Sku)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(product.Sku)) codes.Add(product.Sku);
        foreach (var variant in product.Variants)
        {
            variant.Sku = ProductSku.Normalize(variant.Sku);
            if (variant.Sku.Length == 0)
            {
                do
                {
                    var numbers = await _context.Database.SqlQueryRaw<long>(
                        "SELECT NEXT VALUE FOR [ProductVariantSkuNumbers] AS [Value]").ToListAsync();
                    variant.Sku = "V-" + ProductSku.FormatNumber(numbers.Single());
                } while (codes.Contains(variant.Sku) || reserved.Contains(variant.Sku) || await _context.Products.AnyAsync(p => p.Sku == variant.Sku) ||
                    await _context.ProductVariants.AnyAsync(v => v.Sku == variant.Sku));
            }
            if (!ProductSku.IsValid(variant.Sku) || !codes.Add(variant.Sku) ||
                await _context.Products.AnyAsync(p => p.Sku == variant.Sku) ||
                await _context.ProductVariants.AnyAsync(v => v.Sku == variant.Sku && v.N != variant.N))
                throw new ProductSkuConflictException(variant.Sku);
        }
    }
}
