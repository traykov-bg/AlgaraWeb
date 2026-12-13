using Algara.Data.Data;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace Algara.Web.ViewModels;

public sealed record AccessPicture(int ProductN, string Name, string ImageUrl)
{
    public static async Task<AccessPicture?> LoadAsync(ShopDbContext db, PathString pathBase, CancellationToken ct)
    {
        var english = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en";
        var covers = await db.Products.AsNoTracking()
            .Where(p => p.IsActive && !p.IsService && !p.IsStaffOnly && (p.ImageUrl != null || p.Images.Any()))
            .OrderByDescending(p => p.IsFeatured)
            .ThenByDescending(p => p.StockQuantity > 0 || p.Variants.Any(v => v.IsActive && v.StockQuantity > 0))
            .ThenBy(p => p.N)
            .Select(p => new
            {
                p.N, p.Name, p.ImageUrl,
                EnglishName = english ? p.Translations.Where(t => t.Language == "en").Select(t => t.Name).FirstOrDefault() : null,
                Cover = p.Images.OrderBy(i => i.DisplayOrder).ThenBy(i => i.N).Select(i => i.ImageUrl).FirstOrDefault()
            })
            .Take(12).ToListAsync(ct);

        // Access pages never send a request to an external catalogue image host.
        foreach (var product in covers)
        {
            var url = Local(product.Cover) ?? Local(product.ImageUrl);
            if (url != null)
                return new(product.N, string.IsNullOrWhiteSpace(product.EnglishName) ? product.Name : product.EnglishName, url);
        }
        return null;

        string? Local(string? value) => StorefrontLink.Resolve(value, pathBase) is { } url && url.StartsWith('/') ? url : null;
    }
}
