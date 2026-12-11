using Algara.Data.Models;

namespace Algara.Data.Repositories
{
    public sealed record HomeCategory(int N, string Name, string Slug, bool IsFeatured, string? ImageUrl);

    public interface ICategoryRepository
    {
        Task<IEnumerable<Category>> GetAllAsync();
        Task<IReadOnlyList<HomeCategory>> GetForHomeAsync();
        Task<IEnumerable<Category>> GetAllWithSubCategoriesAsync();
        Task<IEnumerable<Category>> GetFeaturedAsync();
        Task<Category?> GetByNAsync(int n);
        Task<Category?> GetBySlugAsync(string slug);
        Task<Category?> GetBySlugWithSubCategoriesAsync(string slug);
        Task AddAsync(Category category);
        Task UpdateAsync(Category category);
        Task DeleteAsync(int n);
    }
}
