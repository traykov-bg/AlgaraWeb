using Algara.Data.Models;
using Algara.Web.Helpers;
using Algara.Web.Services;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Controllers;

public partial class AdminController
{
    private async Task<IActionResult> SaveCategoryAsync(AdminCategoryFormViewModel vm, bool create)
    {
        if (create) vm.N = 0;
        await using var tx = await _shopDb.BeginCatalogWriteAsync(HttpContext.RequestAborted);
        var category = create ? new Category() : await _shopDb.Categories
            .Include(c => c.SubCategories.Where(sc => sc.IsActive)).SingleOrDefaultAsync(c => c.N == vm.N);
        if (category is null) return NotFound();
        if (vm.IsActive != category.IsActive && !await CanAsync("Categories.Deactivate")) return Forbid();
        vm.ImageUrl = category.ImageUrl;

        var slug = string.IsNullOrWhiteSpace(vm.Slug) ? SlugHelper.Generate(vm.Name) : vm.Slug;
        if (slug.Length is 0 or > 200)
            ModelState.AddModelError(nameof(vm.Slug), "Въведете кратък адрес на латиница до 200 знака.");
        else if (await _shopDb.Categories.AnyAsync(c => c.N != vm.N && c.Slug == slug))
            ModelState.AddModelError(nameof(vm.Slug), "Този адрес вече се използва от друга категория.");

        // Only explicit removals deactivate a row. Omitted rows, including concurrent additions, stay intact.
        var existing = category.SubCategories.ToDictionary(sc => sc.N);
        var submitted = new HashSet<int>();
        if (vm.SubCategories.Any(row => row.N == 0 && !row.Remove) && !await CanAsync("Categories.Create")) return Forbid();
        if (vm.SubCategories.Any(row => row.N != 0 && row.Remove) && !await CanAsync("Categories.Delete")) return Forbid();
        var removed = vm.SubCategories.Where(row => row.N != 0 && row.Remove && existing.ContainsKey(row.N)).Select(row => row.N).ToArray();
        if (removed.Length > 0 && await _shopDb.ProductSubCategories.AnyAsync(pc => removed.Contains(pc.SubCategoryN)))
            ModelState.AddModelError(string.Empty, "Преди да премахнете използвана подкатегория, преместете продуктите ѝ.");
        foreach (var row in vm.SubCategories)
        {
            if (row.N != 0 && !submitted.Add(row.N)) return BadRequest();
            if (row.N != 0 && !existing.ContainsKey(row.N))
            {
                ModelState.AddModelError(string.Empty, "Подкатегорията е променена. Презаредете страницата.");
                continue;
            }
            if (row.Remove)
            {
                if (row.N != 0) existing[row.N].IsActive = false;
                continue;
            }
            var name = row.Name?.Trim() ?? "";
            if (row.N != 0 && existing[row.N].Name == name) continue;
            var childSlug = SlugHelper.Generate(name);
            if (name.Length is 0 or > 200 || childSlug.Length is 0 or > 200)
            {
                ModelState.AddModelError(string.Empty, "Въведете име на подкатегорията, което образува адрес до 200 знака.");
                continue;
            }
            var child = row.N == 0 ? new SubCategory() : existing[row.N];
            child.Name = name;
            child.Slug = childSlug;
            if (row.N == 0) category.SubCategories.Add(child);
        }
        if (category.SubCategories.Where(sc => sc.IsActive)
            .GroupBy(sc => sc.Slug, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
            ModelState.AddModelError(string.Empty, "Подкатегориите трябва да имат различни имена и адреси.");
        if (!ModelState.IsValid) return View(vm);

        var storage = new ProductImageStorage(_env);
        IReadOnlyList<string> newFiles = [];
        var saved = false;
        try
        {
            if (vm.ImageFile is not null)
            {
                var prepared = await storage.PrepareAsync([vm.ImageFile], HttpContext.RequestAborted);
                newFiles = await storage.SaveAsync(prepared, HttpContext.RequestAborted);
            }
            category.Name = vm.Name.Trim();
            category.Slug = slug;
            category.Description = OptionText(vm.Description);
            category.ImageUrl = newFiles.FirstOrDefault() ?? (vm.RemoveImage ? null : vm.ImageUrl);
            category.IsFeatured = vm.IsFeatured;
            category.IsActive = vm.IsActive;
            if (create) _shopDb.Categories.Add(category);
            await _shopDb.SaveChangesAsync(HttpContext.RequestAborted);
            if (tx != null) await tx.CommitAsync(HttpContext.RequestAborted);
            saved = true;
            TempData["Success"] = $"Категорията „{category.Name}“ е записана.";
            return RedirectToAction(nameof(Categories));
        }
        catch (ProductImageValidationException ex)
        {
            ModelState.AddModelError(nameof(vm.ImageFile), ex.Message);
        }
        catch (Exception ex) when (ex is DbUpdateException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Category save failed.");
            ModelState.AddModelError(string.Empty, "Категорията не беше записана. Опитайте отново.");
        }
        finally
        {
            if (!saved) await RollbackOptionUploadAsync(storage, newFiles);
        }
        return View(vm);
    }
}
