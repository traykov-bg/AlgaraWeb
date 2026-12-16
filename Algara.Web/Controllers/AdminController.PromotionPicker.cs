using Algara.Data.Models;
using Algara.Web.Authorization;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Controllers;

public partial class AdminController
{
    [HttpPost("promotions/conflicts"), ValidateAntiForgeryToken]
    [RequirePermission("Promotions.View")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> PromotionConflicts(int promotionN, DateTime startDate, DateTime endDate, int[] productNs)
    {
        if (!await CanAsync(promotionN > 0 ? "Promotions.Edit" : "Promotions.Create")) return Forbid();
        if (!ModelState.IsValid || promotionN < 0 || startDate > endDate || productNs.Length > 1000)
            return BadRequest();
        var overlaps = await GetOverlappingPromotionsAsync(productNs.Distinct(), startDate, endDate, promotionN);
        return Json(overlaps.ToDictionary(x => x.ProductN, x => x.PromotionName));
    }

    [HttpGet("promotions/products")]
    [RequirePermission("Promotions.View")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> PromotionProducts(int promotionN = 0, string? search = null,
        int? categoryN = null, int? subCategoryN = null, int page = 1,
        DateTime? startDate = null, DateTime? endDate = null)
    {
        if (!await CanAsync(promotionN > 0 ? "Promotions.Edit" : "Promotions.Create")) return Forbid();
        if (!ModelState.IsValid || promotionN < 0 || search?.Length > 200 || page < 1 || page > 10000)
            return BadRequest();
        var existing = new Dictionary<int, ProductPromotion>();
        if (promotionN > 0)
        {
            var promotion = await _shopDb.Promotions.Include(p => p.ProductPromotions)
                .FirstOrDefaultAsync(p => p.N == promotionN);
            if (promotion == null) return NotFound();
            existing = promotion.ProductPromotions.ToDictionary(p => p.ProductN);
        }
        var query = _shopDb.Products.AsNoTracking().Where(p => p.IsActive && !p.IsService);
        search = search?.Trim();
        if (!string.IsNullOrEmpty(search)) query = query.Where(p => p.Name.Contains(search) || p.Sku.Contains(search));
        if (categoryN.HasValue) query = query.Where(p => p.CategoryN == categoryN);
        if (subCategoryN.HasValue) query = query.Where(p => p.ProductSubCategories.Any(s => s.SubCategoryN == subCategoryN));
        const int pageSize = 20;
        var products = await query.Include(p => p.Images).OrderBy(p => p.Name).ThenBy(p => p.N)
            .Skip((page - 1) * pageSize).Take(pageSize + 1).ToListAsync();
        var start = startDate ?? DateTime.Today;
        var end = endDate ?? start.AddDays(7);
        var overlaps = (await GetOverlappingPromotionsAsync(products.Select(p => p.N), start, end, promotionN))
            .ToDictionary(x => x.ProductN, x => x.PromotionName);
        var rows = products.Take(pageSize).Select(p =>
        {
            var row = PromotionRow(p, existing.GetValueOrDefault(p.N));
            row.OverlappingPromotionName = overlaps.GetValueOrDefault(p.N);
            return row;
        }).ToList();
        return PartialView("_PromotionPickerResults", new AdminPromotionPickerViewModel
        {
            ProductRows = rows, Page = page, HasNext = products.Count > pageSize
        });
    }
}
