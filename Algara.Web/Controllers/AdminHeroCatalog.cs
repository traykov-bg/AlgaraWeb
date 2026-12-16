using Algara.Data.Models;
using Algara.Web.Authorization;
using Algara.Web.Services;
using Algara.Web.ViewModels;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Controllers;

public partial class AdminController
{
    [HttpPost("hero-slides/{n:int}/move"), ValidateAntiForgeryToken]
    [RequirePermission("Content.View", "Content.Edit")]
    public async Task<IActionResult> HeroSlideMove([FromRoute] int n, [FromForm] int direction, [FromForm] int neighborN)
    {
        if (!ModelState.IsValid || direction is not (-1 or 1) || n < 1 || neighborN < 1 || n == neighborN)
            return BadRequest();
        if (await _heroSlideRepo.MoveAsync(n, direction, neighborN, HttpContext.RequestAborted))
            TempData["Success"] = "Позицията на слайда е записана.";
        else
            TempData["Error"] = "Подредбата вече е променена. Проверете позицията и опитайте отново.";
        return RedirectToAction(nameof(HeroSlides), "Admin", null, $"slide-{n}");
    }

    [HttpGet("hero-slides/catalog-images")]
    [RequirePermission("Content.View")]
    public async Task<IActionResult> HeroCatalogImages(string? search = null)
    {
        if (!await CanAsync("Content.Create") && !await CanAsync("Content.Edit")) return Forbid();
        search = search?.Trim();
        if (search?.Length > 200) return BadRequest();
        var products = _shopDb.Products.AsNoTracking().Where(p => p.IsActive && !p.IsService && !p.IsStaffOnly);
        if (!string.IsNullOrEmpty(search))
            products = products.Where(p => p.Name.Contains(search) || p.Sku.Contains(search));
        var results = await products.OrderBy(p => p.Name).ThenBy(p => p.N)
            .Select(p => new
            {
                p.Name, p.Sku,
                Url = p.Images.OrderBy(i => i.DisplayOrder).ThenBy(i => i.N).Select(i => i.ImageUrl).FirstOrDefault() ?? p.ImageUrl
            })
            .Where(p => !string.IsNullOrWhiteSpace(p.Url)).Take(20).ToListAsync(HttpContext.RequestAborted);
        return Json(results.Where(p => StorefrontLink.Resolve(p.Url, Request.PathBase) != null));
    }

    private async Task<IActionResult> SaveHeroAsync(AdminHeroSlideFormViewModel vm, HeroSlide? slide)
    {
        if (vm.IsActive != (slide?.IsActive ?? true) && !await CanAsync("Content.Deactivate")) return Forbid();
        var storage = new ProductImageStorage(_env);
        IReadOnlyList<string> uploads = [];
        var saved = false;
        if (ModelState.IsValid)
        {
            try
            {
                if (vm.ImageFile != null)
                {
                    var prepared = await storage.PrepareAsync([vm.ImageFile], HttpContext.RequestAborted);
                    uploads = await storage.SaveAsync(prepared, HttpContext.RequestAborted);
                }
                var create = slide == null;
                slide ??= new HeroSlide();
                slide.ImageUrl = uploads.FirstOrDefault() ?? vm.ImageUrl!.Trim();
                slide.EyebrowText = OptionText(vm.EyebrowText);
                slide.Title = vm.Title.Trim();
                slide.Subtitle = OptionText(vm.Subtitle);
                slide.ButtonText = vm.ButtonText.Trim();
                slide.ButtonUrl = vm.ButtonUrl.Trim();
                slide.IsActive = vm.IsActive;
                if (create) await _heroSlideRepo.AddAsync(slide);
                else await _heroSlideRepo.UpdateAsync(slide);
                saved = true;
                TempData["Success"] = $"Слайдът „{slide.Title}“ е записан.";
                return RedirectToAction(nameof(HeroSlides));
            }
            catch (ProductImageValidationException ex)
            {
                ModelState.AddModelError(nameof(vm.ImageFile), ex.Message);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DbUpdateException)
            {
                _logger.LogWarning(ex, "Hero slide save failed.");
                ModelState.AddModelError(string.Empty, "Слайдът не беше записан. Опитайте отново.");
            }
            finally
            {
                if (!saved) await RollbackOptionUploadAsync(storage, uploads);
            }
        }
        ViewBag.HeroSlideCategories = await _categoryRepo.GetAllAsync();
        return View(vm);
    }
}
