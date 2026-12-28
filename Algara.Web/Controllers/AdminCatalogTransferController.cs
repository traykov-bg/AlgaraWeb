using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Data.Repositories;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.Authorization;
using Algara.Web.Services.Cart;
using Algara.Web.Services.CatalogTransfer;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Caching.Memory;

namespace Algara.Web.Controllers;

public partial class AdminController
{
    private static readonly MemoryCache CatalogPreviews = new(new MemoryCacheOptions { SizeLimit = 64 * 1024 * 1024 });
    private sealed class CatalogPreview
    {
        public required string Actor { get; init; }
        public required bool Stock { get; init; }
        public required IReadOnlyList<CatalogSheet> Sheets { get; init; }
        public required CatalogTransferViewModel View { get; init; }
        public int Claimed;
    }

    [HttpGet("catalog-transfer")]
    [RequirePermission("Products.View")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> CatalogTransfer(bool stock = false)
    {
        if (stock && await WarehouseActiveAsync()) return WarehouseInventory();
        var model = await CatalogViewAsync(new() { Stock = stock });
        return !model.CanImport && !model.CanExport ? Forbid() : View(model);
    }

    [HttpGet("catalog-transfer/export")]
    [RequirePermission("Products.View", "Products.Export")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> CatalogExport(bool stock = false, int? category = null, string? search = null, bool template = false)
    {
        if (stock && await WarehouseActiveAsync()) return WarehouseInventory();
        var query = _shopDb.Products.AsNoTracking().AsQueryable();
        if (category.HasValue) query = query.Where(p => p.CategoryN == category);
        if (!string.IsNullOrWhiteSpace(search)) query = query.Where(p => p.Name.Contains(search) || p.Sku.Contains(search));
        if (stock) query = query.Where(p => !p.IsService);
        var ids = template ? [] : await query.OrderBy(p => p.N).Select(p => p.N).Take(501).ToListAsync();
        if (ids.Count > 500)
            return View("CatalogTransfer", await CatalogViewAsync(new() { Stock = stock, Errors = ["Изберете категория или търсене: един файл поддържа до 500 продукта."] }));
        var products = await CatalogProductsAsync(ids);
        try
        {
            var sheets = CatalogWorkbook.Export(products.Values.OrderBy(p => p.N).ToList(), stock, await CatalogLookupsAsync(stock));
            return File(CatalogXlsx.Write(sheets),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", stock ? "Algara-stock.xlsx" : "Algara-catalog.xlsx");
        }
        catch (InvalidDataException ex)
        {
            return View("CatalogTransfer", await CatalogViewAsync(new() { Stock = stock, Errors = [ex.Message] }));
        }
    }

    [HttpPost("catalog-transfer/preview"), ValidateAntiForgeryToken]
    [RequestSizeLimit(9 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 9 * 1024 * 1024)]
    [RequirePermission("Products.View", "Products.Import")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> CatalogPreviewFile(IFormFile? file, bool stock = false)
    {
        if (stock && await WarehouseActiveAsync()) return WarehouseInventory(true);
        var view = new CatalogTransferViewModel { Stock = stock };
        if (stock && !await CanAsync("Products.ChangeStock")) return Forbid();
        if (file == null || file.Length == 0 || file.Length > 8 * 1024 * 1024 || !string.Equals(Path.GetExtension(file.FileName), ".xlsx", StringComparison.OrdinalIgnoreCase))
            view.Errors.Add("Изберете Excel файл .xlsx до 8 MB.");
        else
        {
            try
            {
                using var buffer = new MemoryStream();
                await file.CopyToAsync(buffer, HttpContext.RequestAborted);
                buffer.Position = 0;
                var sheets = CatalogXlsx.Read(buffer);
                var products = await CatalogLoadForSheetsAsync(sheets);
                var lookups = await CatalogLookupsAsync(stock);
                var rows = CatalogWorkbook.Parse(sheets, stock, products, lookups);
                await CatalogValidateAsync(rows, products, stock, view, CanAsync, lookups);
                if (view.Errors.Count == 0 && view.Changes.Count > 0)
                {
                    // Account for decoded UTF-16 strings and object overhead, not ZIP compression ratio.
                    var size = sheets.Sum(s => 256L + s.Headers.Sum(h => 96L + h.Length * 2L) +
                        s.Rows.Sum(r => 64L + r.Sum(c => 96L + c.Length * 2L))) +
                        view.Changes.Sum(c => 256L + 2L * (c.Location.Length + c.Product.Length + c.Field.Length + c.Before.Length + c.After.Length));
                    if (size > 32 * 1024 * 1024 || view.Changes.Count > 10000)
                        throw new InvalidDataException("Прегледът е твърде голям. Разделете промените в по-малки файлове.");
                    view.PreviewId = Guid.NewGuid().ToString("N");
                    CatalogPreviews.Set(view.PreviewId, new CatalogPreview
                    {
                        Actor = User.FindFirstValue(ClaimTypes.NameIdentifier)!, Stock = stock, Sheets = sheets, View = view
                    }, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(20), Size = Math.Max(size, 4096) });
                    if (!CatalogPreviews.TryGetValue(view.PreviewId, out _))
                    {
                        view.PreviewId = null;
                        view.Errors.Add("В момента има твърде много активни прегледи. Опитайте отново след малко.");
                    }
                }
            }
            catch (InvalidDataException ex) { view.Errors.Add(ex.Message); }
        }
        return View("CatalogTransfer", await CatalogViewAsync(view));
    }

    [HttpPost("catalog-transfer/commit"), ValidateAntiForgeryToken]
    [RequirePermission("Products.View", "Products.Import")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> CatalogCommit(string? previewId, string? reason, bool agreement = false)
    {
        if (previewId == null || !CatalogPreviews.TryGetValue<CatalogPreview>(previewId, out var preview) || preview == null ||
            preview.Actor != User.FindFirstValue(ClaimTypes.NameIdentifier))
            return View("CatalogTransfer", await CatalogViewAsync(new() { Errors = ["Прегледът е изтекъл или вече е използван. Качете файла отново."] }));
        var view = new CatalogTransferViewModel
        {
            Stock = preview.Stock, PreviewId = previewId, Reason = reason, Agreement = agreement,
            Changes = preview.View.Changes, Unchanged = preview.View.Unchanged
        };
        if (preview.Stock && await WarehouseActiveAsync()) return WarehouseInventory(true);
        if (!agreement) ModelState.AddModelError(nameof(view.Agreement), "Потвърдете, че проверихте показаните промени.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 1000)
            ModelState.AddModelError(nameof(view.Reason), "Въведете основание за импорта (до 1000 знака).");
        if (!ModelState.IsValid) return View("CatalogTransfer", await CatalogViewAsync(view));
        if (Interlocked.Exchange(ref preview.Claimed, 1) != 0)
            return View("CatalogTransfer", await CatalogViewAsync(new() { Stock = preview.Stock, Errors = ["Този преглед вече се обработва. Проверете резултата преди нов импорт."] }));
        CatalogPreviews.Remove(previewId);
        view.PreviewId = null;
        try
        {
            await using var tx = await _shopDb.Database.BeginTransactionAsync(IsolationLevel.Serializable, HttpContext.RequestAborted);
            await CatalogLockAsync("Algara.AccessManagement");
            await using var identity = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
                .UseSqlServer(_shopDb.Database.GetDbConnection()).Options);
            await identity.Database.UseTransactionAsync(tx.GetDbTransaction(), HttpContext.RequestAborted);
            var access = new StaffAccessService(identity);
            Task<bool> Allowed(string key) => access.HasPermissionAsync(User, key, HttpContext.RequestAborted);
            if (!await Allowed("Products.View") || !await Allowed("Products.Import") || preview.Stock && !await Allowed("Products.ChangeStock")) return Forbid();
            var ids = CatalogProductIds(preview.Sheets);
            foreach (var id in ids.Order()) await CatalogLockAsync($"Algara.ProductGallery.{id}");
            await CatalogLockAsync("Algara:ProductCodes");
            _shopDb.ChangeTracker.Clear();
            // A catalogue preview may have been opened before the warehouse cutover.
            if (preview.Stock && await WarehouseActiveAsync()) return WarehouseInventory(true);
            var products = await CatalogProductsAsync(ids);
            var lookups = await CatalogLookupsAsync(preview.Stock);
            var rows = CatalogWorkbook.Parse(preview.Sheets, preview.Stock, products, lookups);
            var checkedView = new CatalogTransferViewModel { Stock = preview.Stock };
            await CatalogValidateAsync(rows, products, preview.Stock, checkedView, Allowed, lookups);
            if (checkedView.Errors.Count > 0)
            {
                view.Errors = checkedView.Errors;
                return View("CatalogTransfer", await CatalogViewAsync(view));
            }
            // The immutable server-side preview and current database must still describe the same changes.
            if (JsonSerializer.Serialize(checkedView.Changes) != JsonSerializer.Serialize(preview.View.Changes))
                throw new InvalidDataException("Данните са променени след прегледа. Качете файла отново.");
            var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
            var actor = await identity.Users.AsNoTracking().SingleAsync(u => u.Id == actorId);
            foreach (var row in rows)
            {
                products.TryGetValue(row.Form.N, out var product);
                var before = product == null ? null : CatalogSnapshot(CatalogWorkbook.FromProduct(product));
                var after = CatalogSnapshot(row.Form);
                if (before == after) continue;
                product ??= new Product();
                if (preview.Stock)
                {
                    product.StockQuantity = row.Form.StockQuantity;
                    foreach (var variant in product.Variants)
                        variant.StockQuantity = row.Form.Variants.Single(v => v.N == variant.N).StockQuantity;
                }
                else
                {
                    var mainImage = product.ImageUrl;
                    var imageOrder = product.Images.ToDictionary(i => i.N, i => i.DisplayOrder);
                    ApplyProductForm(product, row.Form, []);
                    // The workbook has no gallery editing columns. Preserve even legacy fallback URLs and order gaps.
                    product.ImageUrl = mainImage;
                    foreach (var image in product.Images) image.DisplayOrder = imageOrder[image.N];
                    ApplyVariantForm(product, row.Form);
                    ApplyShippingForm(product, row.Form);
                }
                if (product.N == 0) await _productRepo.AddAsync(product);
                else await _productRepo.UpdateAsync(product);
                _shopDb.PartnerCatalogChanges.Add(new PartnerCatalogChange
                {
                    EntityType = preview.Stock ? "StockImport" : "CatalogImport", EntityN = product.N,
                    ActorId = actorId, ActorName = actor.DisplayName, CreatedAtUtc = DateTime.UtcNow,
                    BeforeJson = before,
                    AfterJson = JsonSerializer.Serialize(new { Reason = reason!.Trim(), Data = JsonSerializer.Deserialize<JsonElement>(CatalogSnapshot(CatalogWorkbook.FromProduct(product))) })
                });
            }
            await _shopDb.SaveChangesAsync(HttpContext.RequestAborted);
            await tx.CommitAsync(HttpContext.RequestAborted);
            TempData["Success"] = "Импортът е записан успешно.";
            return RedirectToAction(nameof(CatalogTransfer), new { stock = preview.Stock });
        }
        catch (InvalidDataException ex) { view.Errors.Add(ex.Message); }
        catch (Exception ex) when (ex is DbUpdateException or SqlException or ProductSkuConflictException)
        {
            _logger.LogWarning(ex, "Catalog import rolled back");
            view.Errors.Add("Импортът не е записан. Данните са променени или временно заети. Направете нов експорт и преглед.");
        }
        finally { _shopDb.ChangeTracker.Clear(); }
        return View("CatalogTransfer", await CatalogViewAsync(view));
    }

    private async Task CatalogLockAsync(string resource)
        => await _shopDb.Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @r int;
            EXEC @r=sys.sp_getapplock @Resource={resource}, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
            IF @r<0 THROW 51004, 'Catalog busy.', 1;
            """, HttpContext.RequestAborted);

    private async Task<bool> WarehouseActiveAsync() =>
        await WarehouseAvailability.ActiveCompanyAsync(_shopDb, HttpContext.RequestAborted) != null;

    private IActionResult WarehouseInventory(bool oldFile = false)
    {
        if (oldFile) TempData["Error"] = "Складът е активен. Старият файл за каталожни количества не е приложен. Изтеглете шаблон за избрания склад.";
        return RedirectToAction("Index", "AdminInventoryExcel", new { excel = true, returnUrl = Url.Action(nameof(Products), "Admin") });
    }

    private async Task<CatalogTransferViewModel> CatalogViewAsync(CatalogTransferViewModel view)
    {
        view.WarehouseActive = await WarehouseActiveAsync();
        view.InventoryExcel = view.WarehouseActive && await CanAsync(PermissionCatalog.Warehouse.View) &&
            await CanAsync(PermissionCatalog.Warehouse.Inventory);
        view.CanImport = await CanAsync("Products.Import") && (!view.Stock || await CanAsync("Products.ChangeStock"));
        view.CanExport = await CanAsync("Products.Export");
        view.Categories = await _shopDb.Categories.AsNoTracking().OrderBy(c => c.Name).ToListAsync();
        return view;
    }

    private Task<Dictionary<int, Product>> CatalogLoadForSheetsAsync(IReadOnlyList<CatalogSheet> sheets)
        => CatalogProductsAsync(CatalogProductIds(sheets));

    private static List<int> CatalogProductIds(IReadOnlyList<CatalogSheet> sheets)
        => CatalogWorkbook.GetProductIds(sheets).ToList();

    private Task<Dictionary<int, Product>> CatalogProductsAsync(List<int> ids)
        => _shopDb.Products.Where(p => ids.Contains(p.N)).Include(p => p.Translations).Include(p => p.Images)
            .Include(p => p.ProductSubCategories).Include(p => p.ShippingParcels)
            .Include(p => p.Variants).ThenInclude(v => v.Color).ThenInclude(c => c.Fabric)
            .Include(p => p.FabricSurcharges).AsSplitQuery().ToDictionaryAsync(p => p.N);

    private async Task<CatalogLookups> CatalogLookupsAsync(bool stock)
    {
        if (stock) return new([], [], [], []);
        // Bounded reference lists are informational; importing never edits these catalogs.
        var categories = await _shopDb.Categories.AsNoTracking().OrderBy(c => c.N).Take(5001).ToListAsync();
        var subcategories = await _shopDb.SubCategories.AsNoTracking().OrderBy(c => c.N).Take(5001).ToListAsync();
        var colors = await _shopDb.CatalogColors.AsNoTracking().OrderBy(c => c.N).Take(5001).ToListAsync();
        var fabrics = await _shopDb.Fabrics.AsNoTracking().OrderBy(c => c.N).Take(5001).ToListAsync();
        if (new[] { categories.Count, subcategories.Count, colors.Count, fabrics.Count }.Any(n => n > 5000))
            throw new InvalidDataException("Справочните данни надвишават лимита от 5000 реда. Свържете се с администратора.");
        return new(categories, subcategories, colors, fabrics);
    }

    private async Task CatalogValidateAsync(List<CatalogImportRow> rows, Dictionary<int, Product> products, bool stock,
        CatalogTransferViewModel view, Func<string, Task<bool>> allowed, CatalogLookups lookups)
    {
        if (rows.Count > 500) throw new InvalidDataException("Един импорт поддържа до 500 продукта.");
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            ModelState.Clear();
            var form = row.Form;
            products.TryGetValue(form.N, out var existing);
            if (existing != null && !MatchesProductVersion(existing, form.RowVersion))
                ModelState.AddModelError("RowVersion", "Продуктът е променен след експорта. Изтеглете нов файл.");
            if (!stock)
            {
                if (!await allowed(existing == null ? "Products.Create" : "Products.Edit"))
                    ModelState.AddModelError("", "Нямате право за създаване/редакция на този продукт.");
                var validation = new List<ValidationResult>();
                Validator.TryValidateObject(form, new ValidationContext(form), validation, true);
                foreach (var error in validation) ModelState.AddModelError(error.MemberNames.FirstOrDefault() ?? "", error.ErrorMessage!);
                PrepareServiceProductInput(form, existing);
                await ValidateProductFormAsync(form, existing);
                await ValidateProductVariantsAsync(form, existing);
                ValidateShippingForm(form);
                foreach (var code in new[] { form.Sku }.Concat(form.Variants.Select(v => v.Sku)).Where(s => !string.IsNullOrWhiteSpace(s)))
                    if (!codes.Add(code!)) ModelState.AddModelError("Sku", "Повторен артикулен код във файла.");
                var old = existing == null ? new AdminProductFormViewModel() : CatalogWorkbook.FromProduct(existing);
                if ((existing == null || form.Price != old.Price || JsonSerializer.Serialize(form.FabricSurcharges) != JsonSerializer.Serialize(old.FabricSurcharges) ||
                    form.Variants.Any(v => v.Surcharge != (old.Variants.SingleOrDefault(x => x.N == v.N)?.Surcharge ?? 0))) && !await allowed("Products.ChangePrice"))
                    ModelState.AddModelError("Price", "Нямате право за промяна на цени и доплащания.");
                if ((form.IsActive != old.IsActive || form.IsStaffOnly != old.IsStaffOnly ||
                    form.Variants.Any(v => v.IsActive != (old.Variants.SingleOrDefault(x => x.N == v.N)?.IsActive ?? false))) && !await allowed("Products.Deactivate"))
                    ModelState.AddModelError("IsActive", "Нямате право за промяна на активността/видимостта.");
            }
            else
            {
                if (!await allowed("Products.ChangeStock")) ModelState.AddModelError("StockQuantity", "Нямате право за промяна на наличности.");
                var reader = new StockReservationReader(_shopDb, TimeProvider.System);
                if (existing != null)
                {
                    var quantities = form.Variants.Select(v => ((int?)v.N, v.StockQuantity, existing.Variants.Single(x => x.N == v.N).StockQuantity));
                    if (existing.OptionKind == ProductOptionKind.None)
                        quantities = quantities.Prepend(((int?)null, form.StockQuantity, existing.StockQuantity));
                    foreach (var (variant, quantity, oldQuantity) in quantities.Where(x => x.Item2 != x.Item3))
                    {
                        var reserved = await reader.ReservedAsync(existing.N, variant);
                        if (reserved > 0 && (!quantity.HasValue || quantity < reserved))
                        {
                            var variantIndex = variant.HasValue ? form.Variants.FindIndex(v => v.N == variant) : -1;
                            ModelState.AddModelError(variantIndex < 0 ? "StockQuantity" : $"Variants[{variantIndex}].StockQuantity",
                                $"Код {(variantIndex < 0 ? form.Sku : form.Variants[variantIndex].Sku)}: резервирани са {reserved} бр.; новото физическо количество не може да е по-малко или неизвестно.");
                        }
                        else view.Changes.Add(new(row.Location, form.Sku + " — " + form.Name,
                            variant.HasValue ? $"Наличност {form.Variants.Single(v => v.N == variant).Sku} (резервирани {reserved})" : $"Наличност (резервирани {reserved})",
                            oldQuantity?.ToString() ?? "неизвестна", quantity?.ToString() ?? "неизвестна"));
                    }
                }
            }
            foreach (var error in ModelState.Where(x => x.Value!.Errors.Count > 0))
                foreach (var message in error.Value!.Errors) view.Errors.Add($"{row.ErrorLocation(error.Key)}: {message.ErrorMessage}");
            var before = existing == null ? "{}" : CatalogSnapshot(CatalogWorkbook.FromProduct(existing));
            var after = CatalogSnapshot(form);
            if (before == after) view.Unchanged++;
            else if (!stock)
            {
                var differences = new List<CatalogTransferChange>();
                CatalogDiff(row.Location, form.Sku + " — " + form.Name, before, after, differences);
                view.Changes.AddRange(differences.Where(c => !c.Field.EndsWith(" / №", StringComparison.Ordinal) && !c.Field.EndsWith("Снимка №", StringComparison.Ordinal))
                    .Select(c => CatalogReadableChange(c, lookups)));
            }
        }
        ModelState.Clear();
    }

    internal static string CatalogSnapshot(AdminProductFormViewModel f) => JsonSerializer.Serialize(new
    {
        f.Sku, f.Name, f.Description, f.Materials, f.EnglishName, f.EnglishDescription, f.EnglishMaterials,
        f.WidthCm, f.HeightCm, f.DepthCm, f.Price, f.IsService, f.IsActive, f.IsStaffOnly, f.IsCustomizable, f.IsFeatured,
        f.CategoryN, SubCategories = f.SelectedSubCategoryNs.Order(), f.OptionKind, f.StockQuantity,
        Variants = f.Variants.OrderBy(v => v.N).ThenBy(v => v.CatalogColorN).Select(v => new { v.N, v.CatalogColorN, v.Sku, v.StockQuantity, v.Surcharge, v.IsActive, v.IsDefault, v.ProductImageN }),
        Fabrics = f.FabricSurcharges.OrderBy(s => s.FabricN).Select(s => new { s.FabricN, s.Surcharge })
    });

    private static void CatalogDiff(string location, string product, string before, string after, List<CatalogTransferChange> changes)
    {
        using var a = JsonDocument.Parse(before);
        using var b = JsonDocument.Parse(after);
        void Visit(JsonElement old, JsonElement next, string path)
        {
            if (old.ValueKind != JsonValueKind.Undefined && old.GetRawText() == next.GetRawText()) return;
            if (next.ValueKind == JsonValueKind.Object)
            {
                foreach (var field in next.EnumerateObject())
                {
                    JsonElement previous = default;
                    if (old.ValueKind == JsonValueKind.Object) old.TryGetProperty(field.Name, out previous);
                    var label = CatalogFieldLabel(field.Name);
                    Visit(previous, field.Value, path.Length == 0 ? label : path + " / " + label);
                }
            }
            else if (next.ValueKind == JsonValueKind.Array)
            {
                var previous = old.ValueKind == JsonValueKind.Array ? old.EnumerateArray().ToArray() : [];
                var items = next.EnumerateArray().ToArray();
                string? Key(JsonElement item)
                {
                    if (item.ValueKind != JsonValueKind.Object) return null;
                    if (item.TryGetProperty("CatalogColorN", out var color)) return "цвят №" + color;
                    if (item.TryGetProperty("FabricN", out var fabric)) return "дамаска №" + fabric;
                    return null;
                }
                if (items.Concat(previous).All(item => Key(item) != null))
                {
                    var prior = previous.ToDictionary(item => Key(item)!);
                    foreach (var item in items)
                    {
                        var key = Key(item)!;
                        prior.Remove(key, out var previousItem);
                        Visit(previousItem, item, path + " / " + key);
                    }
                    foreach (var entry in prior)
                        changes.Add(new(location, product, path + " / " + entry.Key, entry.Value.ToString(), "—"));
                    return;
                }
                for (var i = 0; i < items.Length; i++)
                    Visit(i < previous.Length ? previous[i] : default, items[i], path + $" [{i + 1}]");
                for (var i = items.Length; i < previous.Length; i++)
                    changes.Add(new(location, product, path + $" [{i + 1}]", previous[i].ToString(), "—"));
            }
            else changes.Add(new(location, product, path, CatalogDisplay(old), CatalogDisplay(next)));
        }
        Visit(a.RootElement, b.RootElement, "");
    }

    private static string CatalogDisplay(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Undefined or JsonValueKind.Null => "—",
        JsonValueKind.True => "Да", JsonValueKind.False => "", _ => value.ToString()
    };

    private static CatalogTransferChange CatalogReadableChange(CatalogTransferChange change, CatalogLookups lookups)
    {
        string ColorName(int id)
        {
            var color = lookups.Colors.SingleOrDefault(c => c.N == id);
            var fabric = color?.FabricN is int n ? lookups.Fabrics.SingleOrDefault(f => f.N == n)?.Name : null;
            return color == null ? "Липсващ цвят" : fabric == null ? color.Name : fabric + " / " + color.Name;
        }
        string Value(string value)
        {
            if (!int.TryParse(value, out var id)) return value;
            if (change.Field == "Категория №") return lookups.Categories.SingleOrDefault(c => c.N == id)?.Name ?? "Липсваща категория";
            if (change.Field.StartsWith("Подкатегории №", StringComparison.Ordinal)) return lookups.Subcategories.SingleOrDefault(c => c.N == id)?.Name ?? "Липсваща подкатегория";
            if (change.Field.EndsWith("Цвят №", StringComparison.Ordinal)) return ColorName(id);
            if (change.Field.EndsWith("Дамаска №", StringComparison.Ordinal)) return lookups.Fabrics.SingleOrDefault(f => f.N == id)?.Name ?? "Липсваща дамаска";
            if (change.Field == "Вид варианти") return id switch { 0 => "Без варианти", 1 => "Цвят", 2 => "Дамаска", _ => value };
            return value;
        }
        var field = change.Field.Replace("Категория №", "Категория").Replace("Подкатегории №", "Подкатегории")
            .Replace("Цвят №", "Цвят").Replace("Дамаска №", "Дамаска");
        field = System.Text.RegularExpressions.Regex.Replace(field, @"(цвят|дамаска) №(\d+)", m =>
            m.Groups[1].Value == "цвят" ? ColorName(int.Parse(m.Groups[2].Value)) :
                lookups.Fabrics.SingleOrDefault(f => f.N == int.Parse(m.Groups[2].Value))?.Name ?? "Липсваща дамаска");
        return change with { Field = field, Before = Value(change.Before), After = Value(change.After) };
    }

    private static string CatalogFieldLabel(string field) => field switch
    {
        "Sku" => "Код", "Name" => "Наименование", "Description" => "Описание", "Materials" => "Материали",
        "EnglishName" => "Наименование EN", "EnglishDescription" => "Описание EN", "EnglishMaterials" => "Материали EN",
        "WidthCm" => "Ширина (см)", "HeightCm" => "Височина (см)", "DepthCm" => "Дълбочина (см)",
        "Price" => "Цена (€)", "IsService" => "Услуга", "IsActive" => "Активен", "IsStaffOnly" => "Само за служители",
        "IsCustomizable" => "По поръчка", "IsFeatured" => "Препоръчан", "CategoryN" => "Категория №",
        "SubCategories" => "Подкатегории №", "OptionKind" => "Вид варианти", "StockQuantity" => "Физическо количество",
        "Variants" => "Варианти", "Fabrics" => "Дамаски", "CatalogColorN" => "Цвят №", "FabricN" => "Дамаска №",
        "Surcharge" => "Доплащане (€)", "IsDefault" => "Основен вариант", "ProductImageN" => "Снимка №", "N" => "№",
        _ => field
    };
}
