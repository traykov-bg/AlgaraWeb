using Algara.Data.Data;
using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Data.Repositories;

public class HeroSlideRepository : IHeroSlideRepository
{
    private readonly ShopDbContext _context;

    public HeroSlideRepository(ShopDbContext context)
    {
        _context = context;
    }

    public async Task<IEnumerable<HeroSlide>> GetActiveOrderedAsync()
        => await _context.HeroSlides
            .Where(s => s.IsActive)
            .OrderBy(s => s.DisplayOrder)
            .ThenBy(s => s.N)
            .ToListAsync();

    public async Task<IEnumerable<HeroSlide>> GetAllAsync()
        => await _context.HeroSlides
            .OrderBy(s => s.DisplayOrder)
            .ThenBy(s => s.N)
            .ToListAsync();

    public async Task<HeroSlide?> GetByNAsync(int n)
        => await _context.HeroSlides.FindAsync(n);

    // Both appending and moving read the previous order before writing. Serialize
    // those reads on SQL Server so two staff members cannot overwrite one another.
    private IQueryable<HeroSlide> SlidesForOrdering() => _context.HeroSlides
        .FromSqlRaw("SELECT * FROM [HeroSlides] WITH (UPDLOCK, HOLDLOCK)");

    public async Task AddAsync(HeroSlide slide)
    {
        // The new identity breaks ties at the last position.
        await using var transaction = await _context.Database.BeginTransactionAsync();
        var lastOrder = await SlidesForOrdering().MaxAsync(s => (int?)s.DisplayOrder);
        if (lastOrder.HasValue && slide.DisplayOrder < lastOrder.Value)
            slide.DisplayOrder = lastOrder.Value;

        _context.HeroSlides.Add(slide);
        await _context.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    public async Task UpdateAsync(HeroSlide slide)
    {
        // The form edits content only. A concurrently changed position must survive a save.
        if (_context.Entry(slide).State == EntityState.Detached) _context.HeroSlides.Update(slide);
        _context.Entry(slide).Property(s => s.DisplayOrder).IsModified = false;
        await _context.SaveChangesAsync();
    }

    public async Task<bool> MoveAsync(int n, int direction, int neighborN, CancellationToken cancellationToken)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        var stored = await SlidesForOrdering().OrderBy(s => s.DisplayOrder).ThenBy(s => s.N)
            .ToListAsync(cancellationToken);
        if (!HeroSlide.TryMove(stored, n, direction, neighborN)) return false;
        await _context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task ToggleActiveAsync(int n)
    {
        var slide = await _context.HeroSlides.FindAsync(n);
        if (slide is null) return;
        slide.IsActive = !slide.IsActive;
        await _context.SaveChangesAsync();
    }
}
