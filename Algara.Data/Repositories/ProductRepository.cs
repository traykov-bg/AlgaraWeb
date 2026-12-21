using Algara.Data.Data;
using Algara.Data.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Algara.Data.Repositories
{
    public partial class ProductRepository : IProductRepository
    {
        private readonly ShopDbContext _context;

        public ProductRepository(ShopDbContext context)
        {
            _context = context;
        }

        private static IQueryable<Product> WithPromotions(IQueryable<Product> q)
            => q.Include(p => p.ProductPromotions)
                    .ThenInclude(pp => pp.Promotion)
                .Include(p => p.Translations)
                .Include(p => p.Images)
                .Include(p => p.ShippingParcels)
                .Include(p => p.Variants).ThenInclude(v => v.Color).ThenInclude(c => c.Fabric)
                .Include(p => p.Variants).ThenInclude(v => v.Image)
                .Include(p => p.FabricSurcharges).ThenInclude(s => s.Fabric)
                .AsSplitQuery();

        private IQueryable<Product> PublicCatalog()
            => _context.Products.AsNoTracking()
                .Where(p => p.IsActive && !p.IsStaffOnly && !p.IsService)
                .Include(p => p.Category)
                .Include(p => p.ProductSubCategories).ThenInclude(link => link.SubCategory)
                .Include(p => p.ProductPromotions).ThenInclude(pp => pp.Promotion)
                .Include(p => p.Translations)
                .Include(p => p.Variants.Where(v => v.IsActive)).ThenInclude(v => v.Color).ThenInclude(c => c.Fabric)
                .Include(p => p.FabricSurcharges)
                .AsSplitQuery();

        public async Task<IEnumerable<Product>> GetAllAsync()
        {
            var products = await PublicCatalog()
                .Include(p => p.Images.OrderBy(i => i.DisplayOrder).ThenBy(i => i.N).Take(1))
                .OrderBy(p => p.Name)
                .ThenBy(p => p.N)
                .ToListAsync();
            await WarehouseAvailability.ApplyToCatalogAsync(_context, products, DateTime.UtcNow);
            return products;
        }

        public async Task<Product?> GetPublicDetailAsync(int n)
        {
            var product = await PublicCatalog().Include(p => p.Images).FirstOrDefaultAsync(p => p.N == n);
            if (product != null) await WarehouseAvailability.ApplyToCatalogAsync(_context, [product], DateTime.UtcNow);
            return product;
        }

        public async Task<IReadOnlyList<Product>> GetFeaturedAsync()
        {
            var products = await WithPromotions(_context.Products.AsNoTracking().Include(p => p.Category))
                .Where(p => p.IsFeatured && p.IsActive && !p.IsStaffOnly && !p.IsService)
                .OrderByDescending(p => p.CreatedAt)
                .ThenByDescending(p => p.N)
                .ToListAsync();
            await WarehouseAvailability.ApplyToCatalogAsync(_context, products, DateTime.UtcNow);
            return products;
        }

        public Task<string?> GetPublicFabricImageAsync()
            // Mirror Product.IsSelectableVariant for fabric options and read only the chosen URL.
            => (from p in _context.Products
                where p.IsActive && !p.IsStaffOnly && !p.IsService && p.OptionKind == ProductOptionKind.Fabric
                from v in p.Variants
                where v.IsActive && v.Color.IsActive && v.Color.FabricN.HasValue &&
                    v.Color.Fabric != null && v.Color.Fabric.IsActive &&
                    p.FabricSurcharges.Any(s => s.FabricN == v.Color.FabricN)
                orderby p.IsFeatured descending, p.N, v.IsDefault descending, v.N
                select string.IsNullOrWhiteSpace(v.Color.ImageUrl) ? v.Color.Fabric!.ImageUrl : v.Color.ImageUrl)
                .FirstOrDefaultAsync(url => !string.IsNullOrWhiteSpace(url));

        public async Task<IEnumerable<Product>> GetByCategoryAsync(int categoryN)
            => await WithPromotions(_context.Products.Include(p => p.Category))
                .Where(p => p.CategoryN == categoryN && p.IsActive && !p.IsStaffOnly && !p.IsService)
                .OrderBy(p => p.Name)
                .ToListAsync();

        public async Task<IEnumerable<Product>> GetBySubCategoryAsync(int subCategoryN)
            => await WithPromotions(_context.Products.Include(p => p.Category))
                .Where(p => p.IsActive && !p.IsStaffOnly && !p.IsService && p.ProductSubCategories.Any(psc => psc.SubCategoryN == subCategoryN))
                .OrderBy(p => p.Name)
                .ToListAsync();

        public async Task<Product?> GetByNAsync(int n)
            => await WithPromotions(_context.Products.Include(p => p.Category))
                .FirstOrDefaultAsync(p => p.N == n);

        public async Task AddAsync(Product product)
        {
            ValidateShipping(product);
            await using var transaction = await _context.BeginCatalogWriteAsync();
            await CheckSubCategoryAssignmentsAsync(product);
            product.Sku = ProductSku.Normalize(product.Sku);
            var automaticSku = product.Sku.Length == 0;
            if (!automaticSku)
                await ValidateSkuAsync(product);

            await PrepareVariantCodesAsync(product);
            _context.Products.Add(product);
            while (true)
            {
                if (automaticSku)
                {
                    do { product.Sku = await GetNextAvailableSkuAsync(); }
                    while (product.Variants.Any(v => v.Sku == product.Sku));
                }

                try
                {
                    await _context.SaveChangesAsync();
                    if (transaction != null) await transaction.CommitAsync();
                    return;
                }
                catch (DbUpdateException ex) when (IsSkuConflict(ex))
                {
                    // A manual edit can claim a reserved sequence number between
                    // the availability check and INSERT. Only automatic codes retry.
                    if (!automaticSku)
                        throw new ProductSkuConflictException(product.Sku, ex);
                }
            }
        }

        public async Task UpdateAsync(Product product)
        {
            ValidateShipping(product);
            await using var transaction = await _context.BeginCatalogWriteAsync();
            await CheckSubCategoryAssignmentsAsync(product);
            product.Sku = ProductSku.Normalize(product.Sku);
            await ValidateSkuAsync(product);
            await PrepareVariantCodesAsync(product);
            if (_context.Entry(product).State == EntityState.Detached)
                _context.Products.Update(product);
            // Advance the product token even when only variant stock or gallery membership changes.
            _context.Entry(product).Property(p => p.Name).IsModified = true;
            try
            {
                await _context.SaveChangesAsync();
                if (transaction != null) await transaction.CommitAsync();
            }
            catch (DbUpdateException ex) when (IsSkuConflict(ex))
            {
                throw new ProductSkuConflictException(product.Sku, ex);
            }
        }

        private static void ValidateShipping(Product product)
        {
            if (ProductShippingRules.Validate(product).Count > 0)
                throw new ArgumentException("Product shipping data is incomplete or invalid.", nameof(product));
        }

        private async Task ValidateSkuAsync(Product product)
        {
            if (!ProductSku.IsValid(product.Sku))
                throw new ArgumentException("SKU must contain 1 to 64 ASCII letters, digits, hyphens or underscores.", nameof(product));
            if (await _context.Products.AnyAsync(p => p.Sku == product.Sku && p.N != product.N) || await _context.ProductVariants.AnyAsync(v => v.Sku == product.Sku))
                throw new ProductSkuConflictException(product.Sku);
        }

        private async Task<string> GetNextAvailableSkuAsync()
        {
            while (true)
            {
                // Materialize before Single: SQL Server forbids NEXT VALUE FOR
                // inside the subquery that EF would otherwise add for composition.
                var numbers = await _context.Database.SqlQueryRaw<long>(
                    "SELECT NEXT VALUE FOR [ProductSkuNumbers] AS [Value]").ToListAsync();
                var sku = ProductSku.FormatNumber(numbers.Single());
                if (!await _context.Products.AnyAsync(p => p.Sku == sku) && !await _context.ProductVariants.AnyAsync(v => v.Sku == sku))
                    return sku;
            }
        }

        private static bool IsSkuConflict(DbUpdateException exception)
            => exception.InnerException is SqlException sql &&
               sql.Errors.Cast<SqlError>().Any(error => error.Number is 2601 or 2627 &&
                   error.Message.Contains("IX_Products_Sku", StringComparison.Ordinal));

        public async Task DeleteAsync(int n)
        {
            await using var transaction = await _context.BeginCatalogWriteAsync();
            var product = await _context.Products.FindAsync(n);
            if (product != null)
            {
                if (await _context.Set<ServiceProductRegister>().AnyAsync(r => r.ProductN == n))
                    throw new InvalidOperationException("Услугата се използва в регистър. Първо сменете или премахнете връзката в регистрите.");
                product.IsActive = false; // мек delete — запазва исторически данни от поръчки
                await _context.SaveChangesAsync();
            }
            if (transaction != null) await transaction.CommitAsync();
        }
    }
}
