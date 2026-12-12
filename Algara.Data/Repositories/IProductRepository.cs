using Algara.Data.Models;

namespace Algara.Data.Repositories
{
    public interface IProductRepository
    {
        Task<IEnumerable<Product>> GetAllAsync();
        Task<Product?> GetPublicDetailAsync(int n);
        Task<IReadOnlyList<Product>> GetFeaturedAsync();
        Task<string?> GetPublicFabricImageAsync();
        Task<IEnumerable<Product>> GetByCategoryAsync(int categoryN);
        Task<IEnumerable<Product>> GetBySubCategoryAsync(int subCategoryN);
        Task<Product?> GetByNAsync(int n);
        Task AddAsync(Product product);
        Task UpdateAsync(Product product);
        Task DeleteAsync(int n);
    }
}
