using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Data.Repositories;
using Algara.Identity.Data;
using Algara.Identity.Authorization;
using Algara.Web.Helpers;
using Algara.Web.Services.Payments;
using Algara.Web.Services.Checkout;
using Algara.Web.Services;
using Algara.Web.Services.Scheduling;
using Algara.Web.Services.Shipping;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Algara.Web.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Hosting;

namespace Algara.Web.Controllers
{
    [Authorize(Policy = "Staff")]
    [Route("admin")]
    public partial class AdminController : Controller
    {
        private readonly ShopDbContext      _shopDb;
        private readonly IdentityDbContext  _identityDb;
        private readonly IProductRepository  _productRepo;
        private readonly ICategoryRepository _categoryRepo;
        private readonly IOrderRepository    _orderRepo;
        private readonly IHeroSlideRepository _heroSlideRepo;
        private readonly IPromotionRepository _promotionRepo;
        private readonly IUserService        _userService;
        private readonly ILogger<AdminController> _logger;
        private readonly IWebHostEnvironment _env;
        private Algara.Identity.Authorization.StaffAccessService StaffAccess =>
            HttpContext.RequestServices.GetRequiredService<Algara.Identity.Authorization.StaffAccessService>();

        private Task<bool> CanAsync(string permission) => StaffAccess.HasPermissionAsync(User, permission);

        public AdminController(
            ShopDbContext shopDb,
            IdentityDbContext identityDb,
            IProductRepository productRepo,
            ICategoryRepository categoryRepo,
            IOrderRepository orderRepo,
            IHeroSlideRepository heroSlideRepo,
            IPromotionRepository promotionRepo,
            IUserService userService,
            ILogger<AdminController> logger,
            IWebHostEnvironment env)
        {
            _shopDb        = shopDb;
            _identityDb    = identityDb;
            _productRepo   = productRepo;
            _categoryRepo  = categoryRepo;
            _orderRepo     = orderRepo;
            _heroSlideRepo = heroSlideRepo;
            _promotionRepo = promotionRepo;
            _userService   = userService;
            _logger        = logger;
            _env           = env;
        }

        // ═══════════════════════════════════════════════════════════
        //  PRODUCTS
        // ═══════════════════════════════════════════════════════════

        [HttpGet("products")]
        [RequirePermission("Products.View")]
        public async Task<IActionResult> Products(int page = 1, string sort = "name_asc", string cats = "",
            string? search = null, string? status = null, string? priceFrom = null, string? priceTo = null)
        {
            const int pageSize = 20;

            var allCategories = await _shopDb.Categories.AsNoTracking().OrderBy(c => c.Name).ToListAsync();
            IQueryable<Product> query = _shopDb.Products.AsNoTracking();
            search = search?.Trim();
            if (!string.IsNullOrEmpty(search))
                query = query.Where(p => p.Name.Contains(search) || p.Sku.Contains(search) ||
                    p.Variants.Any(v => v.Sku.Contains(search)) || (p.Category != null && p.Category.Name.Contains(search)) ||
                    (p.Description != null && p.Description.Contains(search)) || (p.Materials != null && p.Materials.Contains(search)) ||
                    p.Translations.Any(t => t.Name != null && t.Name.Contains(search)) ||
                    p.ProductSubCategories.Any(sc => sc.SubCategory.IsActive && sc.SubCategory.Name.Contains(search)));
            query = status switch
            {
                "active" => query.Where(p => p.IsActive && !p.IsStaffOnly),
                "inactive" => query.Where(p => !p.IsActive),
                "featured" => query.Where(p => p.IsFeatured),
                "service" => query.Where(p => p.IsService),
                "staff" => query.Where(p => p.IsStaffOnly),
                _ => query
            };

            if (!AdminProductListViewModel.TryPriceRange(priceFrom, priceTo, out var from, out var to))
            {
                ModelState.AddModelError(string.Empty, "Въведете неотрицателни цени с до два десетични знака. Началната цена не може да надвишава крайната.");
                query = query.Where(p => false);
            }
            if (from.HasValue) query = query.Where(p => p.Price >= from.Value);
            if (to.HasValue) query = query.Where(p => p.Price <= to.Value);
            sort = string.IsNullOrWhiteSpace(sort) ? "name_asc" : sort;
            cats ??= "";

            // Apply category filter
            if (!string.IsNullOrWhiteSpace(cats))
            {
                var catIds = cats.Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => int.TryParse(s.Trim(), out var n) ? n : -1)
                    .Where(n => n >= 0)
                    .ToHashSet();

                if (catIds.Count > 0)
                {
                    bool hasNull  = catIds.Contains(0);
                    var  realIds  = catIds.Where(n => n > 0).ToHashSet();

                    if (hasNull && realIds.Count > 0)
                        query = query.Where(p => p.CategoryN == null || realIds.Contains(p.CategoryN!.Value));
                    else if (hasNull)
                        query = query.Where(p => p.CategoryN == null);
                    else
                        query = query.Where(p => p.CategoryN != null && realIds.Contains(p.CategoryN!.Value));
                }
            }

            var companyN = await WarehouseAvailability.ActiveCompanyAsync(_shopDb, HttpContext.RequestAborted);
            var showDetails = companyN.HasValue && await CanAsync(PermissionCatalog.Warehouse.View);
            var baseQuery = AdminProductStock.List(_shopDb, query, companyN, showDetails, ProductStockNow);
            if (status == "zero") baseQuery = baseQuery.Where(p => p.Units == 0);

            // Apply multi-column sort
            IOrderedQueryable<AdminProductRow>? ordered = null;
            foreach (var part in sort.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()))
            {
                var segments = part.Split('_');
                var col      = segments[0];
                var asc      = segments.Length < 2 || segments[1] != "desc";

                if (ordered == null)
                    ordered = (col, asc) switch
                    {
                        ("n",        true)  => baseQuery.OrderBy(p => p.N),
                        ("n",        false) => baseQuery.OrderByDescending(p => p.N),
                        ("name",     true)  => baseQuery.OrderBy(p => p.Name),
                        ("name",     false) => baseQuery.OrderByDescending(p => p.Name),
                        ("category", true)  => baseQuery.OrderBy(p => p.CategoryName),
                        ("category", false) => baseQuery.OrderByDescending(p => p.CategoryName),
                        ("sku",      true)  => baseQuery.OrderBy(p => p.Sku),
                        ("sku",      false) => baseQuery.OrderByDescending(p => p.Sku),
                        ("units",    true)  => baseQuery.OrderBy(p => p.Units ?? long.MaxValue),
                        ("units",    false) => baseQuery.OrderByDescending(p => p.Units),
                        ("price",    true)  => baseQuery.OrderBy(p => p.Price),
                        ("price",    false) => baseQuery.OrderByDescending(p => p.Price),
                        ("featured", true)  => baseQuery.OrderBy(p => p.IsFeatured),
                        ("featured", false) => baseQuery.OrderByDescending(p => p.IsFeatured),
                        ("status",   true)  => baseQuery.OrderBy(p => p.IsActive),
                        ("status",   false) => baseQuery.OrderByDescending(p => p.IsActive),
                        _                   => baseQuery.OrderBy(p => p.Name),
                    };
                else
                    ordered = (col, asc) switch
                    {
                        ("n",        true)  => ordered.ThenBy(p => p.N),
                        ("n",        false) => ordered.ThenByDescending(p => p.N),
                        ("name",     true)  => ordered.ThenBy(p => p.Name),
                        ("name",     false) => ordered.ThenByDescending(p => p.Name),
                        ("category", true)  => ordered.ThenBy(p => p.CategoryName),
                        ("category", false) => ordered.ThenByDescending(p => p.CategoryName),
                        ("sku",      true)  => ordered.ThenBy(p => p.Sku),
                        ("sku",      false) => ordered.ThenByDescending(p => p.Sku),
                        ("units",    true)  => ordered.ThenBy(p => p.Units ?? long.MaxValue),
                        ("units",    false) => ordered.ThenByDescending(p => p.Units),
                        ("price",    true)  => ordered.ThenBy(p => p.Price),
                        ("price",    false) => ordered.ThenByDescending(p => p.Price),
                        ("featured", true)  => ordered.ThenBy(p => p.IsFeatured),
                        ("featured", false) => ordered.ThenByDescending(p => p.IsFeatured),
                        ("status",   true)  => ordered.ThenBy(p => p.IsActive),
                        ("status",   false) => ordered.ThenByDescending(p => p.IsActive),
                        _                   => ordered.ThenBy(p => p.Name),
                    };
            }

            ordered ??= baseQuery.OrderBy(p => p.Name);

            var total = await baseQuery.CountAsync();
            ViewData["CatalogTotal"] = string.IsNullOrEmpty(search) && string.IsNullOrEmpty(status) &&
                string.IsNullOrWhiteSpace(cats) && string.IsNullOrWhiteSpace(priceFrom) && string.IsNullOrWhiteSpace(priceTo)
                ? total : await _shopDb.Products.CountAsync();
            var pages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
            page = Math.Clamp(page, 1, pages);
            var items = await ordered.ThenBy(p => p.N).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
            // A grouped warehouse projection has no entity key for a nested collection.
            // Fetch active subcategories for just the visible products in one query.
            if (items.Count > 0)
            {
                var ids = items.Select(p => p.N).ToArray();
                var links = await _shopDb.Products.AsNoTracking().Where(p => ids.Contains(p.N))
                    .SelectMany(p => p.ProductSubCategories.Where(s => s.SubCategory.IsActive)
                        .Select(s => new { ProductN = p.N, s.SubCategory.Name }))
                    .OrderBy(s => s.Name).ToListAsync(HttpContext.RequestAborted);
                var byProduct = links.ToLookup(s => s.ProductN, s => s.Name);
                foreach (var item in items) item.SubCategories = byProduct[item.N].ToList();
            }

            var vm = new AdminProductListViewModel
            {
                Products       = items,
                WarehouseActive = companyN.HasValue,
                CurrentPage    = page,
                TotalPages     = pages,
                TotalCount     = total,
                Search         = search,
                Status         = status,
                PriceFrom      = priceFrom,
                PriceTo        = priceTo,
                PageSize       = pageSize,
                Sort           = sort,
                CategoryFilter = cats,
                AllCategories  = allCategories,
            };
            return View(vm);
        }

        [HttpPost("products/toggle/{n}")]
        [ValidateAntiForgeryToken]
        [RequirePermission("Products.View", "Products.Deactivate")]
        public async Task<IActionResult> ProductToggle(int n, string? returnUrl = null)
        {
            await using var write = await GalleryWriteLock.AcquireAsync(n, HttpContext.RequestAborted);
            var product = await _shopDb.Products.FirstOrDefaultAsync(p => p.N == n);
            if (product == null) return NotFound();

            if (product.IsActive && await _shopDb.ServiceProductRegisters.AnyAsync(r => r.ProductN == n))
            {
                TempData["Error"] = "Услугата се използва в служебните регистри. Първо премахнете или сменете връзката в „Служебни артикули за услуги“.";
                return RedirectToAction(nameof(Products));
            }

            product.IsActive = !product.IsActive;
            await _shopDb.SaveChangesAsync();
            await write.CommitAsync(HttpContext.RequestAborted);

            TempData["Success"] = product.IsActive
                ? $"\"{product.Name}\" е активиран."
                : $"\"{product.Name}\" е деактивиран.";
            return Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl!) : RedirectToAction(nameof(Products));
        }

        // ═══════════════════════════════════════════════════════════
        //  CATEGORIES
        // ═══════════════════════════════════════════════════════════

        [HttpGet("categories")]
        [RequirePermission("Categories.View")]
        public async Task<IActionResult> Categories(string? search = null, string? status = null)
        {
            search = search?.Trim();
            var query = _shopDb.Categories.AsNoTracking();
            if (!string.IsNullOrEmpty(search))
                query = query.Where(c => c.Name.Contains(search) || c.Slug.Contains(search) ||
                    (c.Description != null && c.Description.Contains(search)) ||
                    c.SubCategories.Any(sc => sc.IsActive && sc.Name.Contains(search)));
            if (status == "featured") query = query.Where(c => c.IsFeatured);
            if (status is "active" or "inactive") query = query.Where(c => c.IsActive == (status == "active"));
            var categories = await query.OrderBy(c => c.Name).Select(c => new AdminCategoryRow
            {
                N = c.N, Name = c.Name, Description = c.Description, IsFeatured = c.IsFeatured, IsActive = c.IsActive,
                ProductCount = c.Products.Count,
                SubCategories = c.SubCategories.Where(sc => sc.IsActive).OrderBy(sc => sc.Name).Select(sc => sc.Name).ToList(),
                ImageUrl = c.ImageUrl ?? c.Products.Where(p => p.IsActive && !p.IsStaffOnly && !p.IsService)
                    .OrderByDescending(p => p.IsFeatured).ThenByDescending(p => p.CreatedAt).ThenByDescending(p => p.N)
                    .Select(p => p.Images.OrderBy(i => i.DisplayOrder).ThenBy(i => i.N).Select(i => i.ImageUrl).FirstOrDefault() ?? p.ImageUrl)
                    .FirstOrDefault(url => !string.IsNullOrWhiteSpace(url))
            }).ToListAsync();
            ViewData["Search"] = search;
            ViewData["Status"] = status;
            ViewData["CatalogTotal"] = string.IsNullOrEmpty(search) && string.IsNullOrEmpty(status)
                ? categories.Count : await _shopDb.Categories.CountAsync();
            return View(categories);
        }

        [HttpGet("categories/create")]
        [RequirePermission("Categories.View", "Categories.Create")]
        public IActionResult CategoryCreate()
            => View(new AdminCategoryFormViewModel());

        [HttpPost("categories/create")]
        [ValidateAntiForgeryToken]
        [RequirePermission("Categories.View", "Categories.Create")]
        [RequestSizeLimit(6 * 1024 * 1024)]
        public Task<IActionResult> CategoryCreate(AdminCategoryFormViewModel vm)
            => SaveCategoryAsync(vm, create: true);

        [HttpGet("categories/edit/{n}")]
        [RequirePermission("Categories.View", "Categories.Edit")]
        public async Task<IActionResult> CategoryEdit(int n)
        {
            var category = await _shopDb.Categories
                .Include(c => c.SubCategories.Where(sc => sc.IsActive))
                .FirstOrDefaultAsync(c => c.N == n);
            if (category == null) return NotFound();

            var vm = new AdminCategoryFormViewModel
            {
                N             = category.N,
                Name          = category.Name,
                Slug          = category.Slug,
                Description   = category.Description,
                ImageUrl      = category.ImageUrl,
                IsFeatured    = category.IsFeatured,
                IsActive      = category.IsActive,
                SubCategories = category.SubCategories
                    .Select(sc => new AdminSubCategoryViewModel { N = sc.N, Name = sc.Name, Slug = sc.Slug })
                    .ToList(),
            };
            return View(vm);
        }

        [HttpPost("categories/edit/{n}")]
        [ValidateAntiForgeryToken]
        [RequirePermission("Categories.View", "Categories.Edit")]
        [RequestSizeLimit(6 * 1024 * 1024)]
        public Task<IActionResult> CategoryEdit([FromRoute] int n, AdminCategoryFormViewModel vm)
            => n == vm.N ? SaveCategoryAsync(vm, create: false) : Task.FromResult<IActionResult>(BadRequest());

        [HttpPost("categories/{n}/subcategories/add")]
        [ValidateAntiForgeryToken]
        [RequirePermission("Categories.View", "Categories.Create")]
        public async Task<IActionResult> SubCategoryAdd(int n, string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                TempData["Error"] = "Наименованието на под-категорията е задължително.";
                return RedirectToAction(nameof(CategoryEdit), new { n });
            }

            await using var tx = await _shopDb.BeginCatalogWriteAsync(HttpContext.RequestAborted);
            var category = await _shopDb.Categories.FindAsync(n);
            if (category == null) return NotFound();

            var slug = SlugHelper.Generate(name);
            if (name.Trim().Length > 200 || slug.Length is 0 or > 200 ||
                await _shopDb.SubCategories.AnyAsync(sc => sc.CategoryN == n && sc.IsActive && sc.Slug == slug))
            {
                TempData["Error"] = "Въведете уникално име на подкатегория с адрес до 200 знака.";
                return RedirectToAction(nameof(CategoryEdit), new { n });
            }
            _shopDb.SubCategories.Add(new SubCategory
            {
                CategoryN = n,
                Name      = name.Trim(),
                Slug      = slug,
                IsActive  = true,
            });
            await _shopDb.SaveChangesAsync();
            if (tx != null) await tx.CommitAsync(HttpContext.RequestAborted);

            TempData["Success"] = $"Под-категорията \"{name.Trim()}\" е добавена.";
            return RedirectToAction(nameof(CategoryEdit), new { n });
        }

        [HttpPost("categories/subcategories/delete/{sn}")]
        [ValidateAntiForgeryToken]
        [RequirePermission("Categories.View", "Categories.Delete")]
        public async Task<IActionResult> SubCategoryDelete(int sn)
        {
            await using var tx = await _shopDb.BeginCatalogWriteAsync(HttpContext.RequestAborted);
            var sub = await _shopDb.SubCategories.FindAsync(sn);
            if (sub == null) return NotFound();

            int categoryN = sub.CategoryN;
            if (await _shopDb.ProductSubCategories.AnyAsync(pc => pc.SubCategoryN == sn))
            {
                TempData["Error"] = "Преди да премахнете използвана подкатегория, преместете продуктите ѝ.";
                return RedirectToAction(nameof(CategoryEdit), new { n = categoryN });
            }
            sub.IsActive = false;
            await _shopDb.SaveChangesAsync();
            if (tx != null) await tx.CommitAsync(HttpContext.RequestAborted);

            TempData["Success"] = $"Под-категорията \"{sub.Name}\" е премахната.";
            return RedirectToAction(nameof(CategoryEdit), new { n = categoryN });
        }

        // AJAX: връща под-категориите за дадена категория (използва се от формата за продукт)
        [HttpGet("categories/{n}/subcategories")]
        [RequirePermission("Products.View")]
        public async Task<IActionResult> GetSubCategories(int n)
        {
            if (!await CanAsync("Products.Create") && !await CanAsync("Products.Edit")) return Forbid();
            var subs = await _shopDb.SubCategories
                .Where(sc => sc.CategoryN == n && sc.IsActive)
                .OrderBy(sc => sc.Name)
                .Select(sc => new { sc.N, sc.Name })
                .ToListAsync();
            return Json(subs);
        }

        [HttpPost("categories/toggle/{n}")]
        [ValidateAntiForgeryToken]
        [RequirePermission("Categories.View", "Categories.Deactivate")]
        public async Task<IActionResult> CategoryToggle(int n)
        {
            await using var tx = await _shopDb.BeginCatalogWriteAsync(HttpContext.RequestAborted);
            var category = await _shopDb.Categories.FindAsync(n);
            if (category == null) return NotFound();

            category.IsActive = !category.IsActive;
            await _shopDb.SaveChangesAsync();
            if (tx != null) await tx.CommitAsync(HttpContext.RequestAborted);

            TempData["Success"] = category.IsActive
                ? $"\"{category.Name}\" е активирана."
                : $"\"{category.Name}\" е деактивирана.";
            return RedirectToAction(nameof(Categories));
        }

        // ═══════════════════════════════════════════════════════════
        //  HERO SLIDES
        // ═══════════════════════════════════════════════════════════

        [HttpGet("hero-slides")]
        [RequirePermission("Content.View")]
        public async Task<IActionResult> HeroSlides()
            => View(await _heroSlideRepo.GetAllAsync());

        [HttpGet("hero-slides/create")]
        [RequirePermission("Content.View", "Content.Create")]
        public async Task<IActionResult> HeroSlideCreate()
        {
            ViewBag.HeroSlideCategories = await _categoryRepo.GetAllAsync();
            return View(new AdminHeroSlideFormViewModel());
        }

        [HttpPost("hero-slides/create")]
        [ValidateAntiForgeryToken]
        [RequirePermission("Content.View", "Content.Create")]
        [RequestSizeLimit(6 * 1024 * 1024)]
        public Task<IActionResult> HeroSlideCreate(AdminHeroSlideFormViewModel vm)
            => SaveHeroAsync(vm, null);

        [HttpGet("hero-slides/edit/{n}")]
        [RequirePermission("Content.View", "Content.Edit")]
        public async Task<IActionResult> HeroSlideEdit(int n)
        {
            var slide = await _heroSlideRepo.GetByNAsync(n);
            if (slide == null) return NotFound();

            var vm = new AdminHeroSlideFormViewModel
            {
                N            = slide.N,
                ImageUrl     = slide.ImageUrl,
                EyebrowText  = slide.EyebrowText,
                Title        = slide.Title,
                Subtitle     = slide.Subtitle,
                ButtonText   = slide.ButtonText,
                ButtonUrl    = slide.ButtonUrl,
                DisplayOrder = slide.DisplayOrder,
                IsActive     = slide.IsActive,
            };
            ViewBag.HeroSlideCategories = await _categoryRepo.GetAllAsync();
            return View(vm);
        }

        [HttpPost("hero-slides/edit/{n}")]
        [ValidateAntiForgeryToken]
        [RequirePermission("Content.View", "Content.Edit")]
        [RequestSizeLimit(6 * 1024 * 1024)]
        public async Task<IActionResult> HeroSlideEdit([FromRoute] int n, AdminHeroSlideFormViewModel vm)
        {
            if (n != vm.N) return BadRequest();
            var slide = await _heroSlideRepo.GetByNAsync(n);
            return slide == null ? NotFound() : await SaveHeroAsync(vm, slide);
        }

        [HttpPost("hero-slides/toggle/{n}")]
        [ValidateAntiForgeryToken]
        [RequirePermission("Content.View", "Content.Deactivate")]
        public async Task<IActionResult> HeroSlideToggle(int n)
        {
            await _heroSlideRepo.ToggleActiveAsync(n);
            TempData["Success"] = "Статусът на слайда е обновен.";
            return RedirectToAction(nameof(HeroSlides));
        }

        [HttpPost("hero-slides/upload-image")]
        [ValidateAntiForgeryToken]
        [RequirePermission("Content.View")]
        [RequestSizeLimit(6 * 1024 * 1024)]
        public async Task<IActionResult> HeroSlideUploadImage(IFormFile file)
        {
            if (!await CanAsync("Content.Create") && !await CanAsync("Content.Edit")) return Forbid();
            if (file == null || file.Length == 0) return BadRequest(new { error = "Не е избран файл." });
            try
            {
                var storage = new Algara.Web.Services.ProductImageStorage(_env);
                var prepared = await storage.PrepareAsync([file], HttpContext.RequestAborted);
                var urls = await storage.SaveAsync(prepared, HttpContext.RequestAborted);
                return Ok(new { url = urls.Single() });
            }
            catch (Algara.Web.Services.ProductImageValidationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        // ═══════════════════════════════════════════════════════════
        //  ORDERS
        // ═══════════════════════════════════════════════════════════

        [HttpGet("orders")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        [RequirePermission("Orders.View")]
        public async Task<IActionResult> Orders(OrderStatus? status = null, string? search = null,
            int page = 1, int pageSize = ReportPager.DefaultSize, DeliveryMethod? delivery = null,
            bool splitRequested = false, bool overdue = false)
        {
            var ct = HttpContext.RequestAborted;
            var canViewPayments = await CanAsync("Payments.View");
            if (overdue && !canViewPayments) return Forbid();
            var now = HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
            var query = _shopDb.Orders.AsNoTracking();
            if (delivery.HasValue)
            {
                var matching = AdminOrderRead.WithMethod(_shopDb, delivery.Value);
                query = query.Where(o => matching.Contains(o.N));
            }
            search = search?.Trim();
            if (!string.IsNullOrEmpty(search))
            {
                if (search.Length > 200) search = search[..200];
                int.TryParse(search.TrimStart('#', '№', ' '), out var number);
                var inCity = AdminOrderRead.InCity(_shopDb, search);
                query = query.Where(o => o.N == number || inCity.Contains(o.N) || (o.ContactName != null && o.ContactName.Contains(search)) ||
                    (o.ContactPhone != null && o.ContactPhone.Contains(search)) ||
                    (o.ContactEmail != null && o.ContactEmail.Contains(search)) ||
                    (o.WaybillNumber != null && o.WaybillNumber.Contains(search)));
            }
            var counts = await query.GroupBy(o => o.Status)
                .Select(g => new { Status = g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Status, g => g.Count, ct);
            var requests = OrderSplitRequests.PendingOrders(_shopDb.Set<OrderEvent>());
            var pendingSplits = query.Where(o => (o.Status == OrderStatus.Pending || o.Status == OrderStatus.Confirmed) && o.SubmissionId != null &&
                (o.WaybillNumber == null || o.WaybillNumber == "") && requests.Contains(o.N));
            var splitCount = counts.ContainsKey(OrderStatus.Pending) || counts.ContainsKey(OrderStatus.Confirmed)
                ? await pendingSplits.CountAsync(ct) : 0;
            // Count across the same search and delivery method as the other tabs, before paging.
            int[] overdueIds = canViewPayments && counts.ContainsKey(OrderStatus.Pending)
                ? await OrderAutomation.OverdueIdsAsync(_shopDb, query, now, ct) : [];
            var notifyOverdue = overdueIds.Length > 0 && (await OrderAutomation.SettingsAsync(_shopDb, ct)).NotifyOverdue;
            if (overdue)
            {
                status = null;
                splitRequested = false;
                query = query.Where(o => overdueIds.Contains(o.N));
            }
            else if (splitRequested)
            {
                status = null;
                query = pendingSplits;
            }
            if (status.HasValue) query = query.Where(o => o.Status == status);
            var count = overdue ? overdueIds.Length : splitRequested ? splitCount :
                status.HasValue ? counts.GetValueOrDefault(status.Value) : counts.Values.Sum();
            pageSize = ReportPager.Normalize(pageSize);
            var pages = ReportPager.PageCount(count, pageSize);
            page = Math.Clamp(page, 1, pages);
            var orders = await query.OrderByDescending(o => o.CreatedAt).ThenByDescending(o => o.N)
                .Skip((page - 1) * pageSize).Take(pageSize).Include(o => o.OrderItems).ToListAsync(ct);
            var userNs  = orders.Select(o => o.UserN).Distinct().ToList();
            var userMap = await _identityDb.Users.AsNoTracking()
                .Where(u => userNs.Contains(u.N))
                .Select(u => new { u.N, u.DisplayName, u.UserName, u.Email }).ToDictionaryAsync(u => u.N, ct);

            var previews = await AdminOrderRead.PreviewsAsync(_shopDb, orders, ct);
            var ids = orders.Select(o => o.N).ToArray();
            HashSet<int> requestedIds = splitRequested ? ids.ToHashSet() : splitCount == 0 ? [] :
                await pendingSplits.Where(o => ids.Contains(o.N)).Select(o => o.N).ToHashSetAsync(ct);
            Dictionary<int, decimal>? paid = null;
            IReadOnlyDictionary<int, OrderPaymentAssessment>? assessments = null;
            if (ids.Length > 0 && canViewPayments)
            {
                paid = await _shopDb.OrderPayments.AsNoTracking().Where(p => ids.Contains(p.OrderN))
                    .GroupBy(p => p.OrderN).Select(g => new { N = g.Key, Total = g.Sum(p => p.Amount) })
                    .ToDictionaryAsync(p => p.N, p => p.Total, ct);
                var open = orders.Where(o => o.Status is OrderStatus.Pending or OrderStatus.Confirmed).ToArray();
                if (open.Length > 0) assessments = await OrderAutomation.AssessManyAsync(_shopDb, open, paid, ct);
            }
            var countsByOrder = new Dictionary<int, int>();
            if (await CanAsync("Sales.View"))
                countsByOrder = await OrderIssueService.Sales(_shopDb.ActiveDocuments)
                    .Where(d => d.OrderN.HasValue && ids.Contains(d.OrderN.Value) &&
                        _shopDb.OwnCompanyRegisters.Any(r => r.CompanyN == d.Store.Partner.CompanyPartnerN && r.CompanyN != null))
                    .GroupBy(d => d.OrderN!.Value).Select(g => new { N = g.Key, Count = g.Count() })
                    .ToDictionaryAsync(x => x.N, x => x.Count, ct);
            // Read the page's actual warehouse holds together, including individual
            // products. A complete reservation split between stores still needs transfer.
            var confirmed = orders.Where(o => o.Status == OrderStatus.Confirmed).ToList();
            var salesActive = confirmed.Count > 0 && await WarehouseAvailability.ActiveCompanyAsync(_shopDb, ct) != null;
            var readyInStore = new HashSet<int>();
            var needsTransfer = new HashSet<int>();
            if (salesActive)
            {
                var confirmedIds = confirmed.Select(o => o.N).ToArray();
                var holds = await _shopDb.StoreReservations.Where(r => confirmedIds.Contains(r.OrderItem.OrderN))
                    .Select(r => new { r.OrderItem.OrderN, r.OrderItemN, r.StoreStock.StoreN, r.Quantity })
                    .ToListAsync(ct);
                var byOrder = holds.ToLookup(h => h.OrderN);
                var byItem = holds.ToLookup(h => h.OrderItemN);
                foreach (var order in confirmed)
                {
                    if (byOrder[order.N].Select(h => h.StoreN).Distinct().Skip(1).Any())
                        needsTransfer.Add(order.N);
                    else if (order.OrderItems.Where(i => !i.IsService).All(i => byItem[i.N].Sum(h => h.Quantity) >= i.Quantity))
                        readyInStore.Add(order.N);
                }
            }
            var rows = orders.Select(o => new AdminOrderRowViewModel
            {
                Order           = o,
                SplitRequested  = requestedIds.Contains(o.N),
                DocumentCount   = countsByOrder.GetValueOrDefault(o.N),
                ReadyInStore    = readyInStore.Contains(o.N),
                NeedsTransfer   = needsTransfer.Contains(o.N),
                Preview         = previews[o.N],
                Paid            = paid?.GetValueOrDefault(o.N),
                UpfrontNotice   = AdminOrderUpfrontNotice.Create(o, paid?.GetValueOrDefault(o.N),
                    assessments?.GetValueOrDefault(o.N), now),
                Tracked         = o.CreditedAmount > 0 || o.DebitedAmount > 0 || o.DepositPercent.HasValue || paid?.ContainsKey(o.N) == true,
                UserDisplayName = o.ContactName ?? (userMap.TryGetValue(o.UserN ?? 0, out var u) ? (u.DisplayName ?? u.UserName) : $"#{o.UserN}"),
                UserEmail       = o.ContactEmail ?? (userMap.TryGetValue(o.UserN ?? 0, out var u2) ? u2.Email : string.Empty),
            });

            return View(new AdminOrderListViewModel
            {
                Rows = rows, StatusFilter = status, Search = search, Counts = counts, Delivery = delivery, SalesActive = salesActive,
                SplitRequested = splitRequested, SplitRequestCount = splitCount,
                ActiveWithdrawalCount = await _identityDb.ContractWithdrawals.CountAsync(AdminWithdrawalList.NeedsAttention, ct),
                Overdue = overdue, OverdueCount = canViewPayments ? overdueIds.Length : null, NotifyOverdue = notifyOverdue,
                Page = page, Pages = pages, PageSize = pageSize, Count = count
            });
        }

        [HttpGet("orders/{n}")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        [RequirePermission("Orders.View")]
        public async Task<IActionResult> OrderDetail(int n, [FromServices] Algara.Data.Data.ShopDbContext shop,
            [FromQuery] DateOnly? planDate = null)
        {
            var order = await _orderRepo.GetByNAsync(n);
            if (order == null) return NotFound();
            var clock = HttpContext.RequestServices.GetRequiredService<TimeProvider>();
            var today = PaymentRules.Today(clock);
            ViewData["OrderToday"] = today;
            if (await CanPlanPendingAsync(order))
                ViewData["PlanDate"] = planDate is { Year: >= 2 and <= 9998 } ? planDate : today;

            var user = await _identityDb.Users.FirstOrDefaultAsync(u => u.N == order.UserN);

            var vm = new AdminOrderDetailViewModel
            {
                Order           = order,
                Images = await AdminOrderRead.ImagesAsync(shop, order.OrderItems.Where(i => !i.IsService).Select(i => i.ProductN), HttpContext.RequestAborted),
                History = await shop.Set<OrderEvent>().AsNoTracking().Where(e => e.OrderN == n).OrderByDescending(e => e.OccurredAtUtc).ThenByDescending(e => e.N).ToListAsync(),
                AllStatuses = Enum.GetValues<OrderStatus>().Where(s => s == order.Status || Algara.Web.Services.Checkout.OrderLifecycleService.Allows(order.Status, s)),
                UserDisplayName = order.ContactName ?? (user != null ? (user.DisplayName ?? user.UserName) : $"#{order.UserN}"),
                UserEmail       = order.ContactEmail ?? user?.Email ?? string.Empty,
            };
            if (order.InquiryOfferN.HasValue && order.InquiryN.HasValue)
            {
                var offer = await shop.Set<InquiryOffer>().AsNoTracking()
                    .Where(x => x.N == order.InquiryOfferN && x.InquiryN == order.InquiryN)
                    .Select(x => new { x.Terms, x.Description }).SingleOrDefaultAsync(HttpContext.RequestAborted);
                vm.OfferTerms = offer?.Terms;
                vm.OfferDescription = offer?.Description;
            }
            var actorIds = vm.History.Select(e => e.ActorId).Append(order.CreateById ?? order.CreatedByStaffId ?? "").Distinct().ToArray();
            var actors = await _identityDb.Users.AsNoTracking().Where(u => actorIds.Contains(u.Id))
                .Select(u => new { u.Id, u.FirstName, u.LastName, u.DisplayName }).ToListAsync();
            vm.ActorNames = actors.ToDictionary(u => u.Id, u =>
                !string.IsNullOrWhiteSpace((u.FirstName + " " + u.LastName).Trim())
                    ? (u.FirstName + " " + u.LastName).Trim()
                    : u.DisplayName ?? "Потребител без име");
            if (await CanAsync("Scheduling.View"))
            {
                vm.Visits = await shop.ScheduleVisits.AsNoTracking().Where(v => v.OrderN == n && v.Status != VisitStatus.Cancelled)
                    .OrderBy(v => v.Date).ThenBy(v => v.ArrivalFrom)
                    .Select(v => new ScheduleCalendarVisit(v.N, n, order.ContactName, v.Date, v.ArrivalFrom, v.ArrivalTo,
                        v.TeamName, v.Delivery, v.Assembly, v.Status)).ToListAsync(HttpContext.RequestAborted);
                vm.CanSchedule = (VisitRules.NeedsDelivery(order) && VisitRules.AllowedStatus(order, true) && !vm.Visits.Any(v => v.Delivery))
                    || (VisitRules.NeedsAssembly(order) && VisitRules.AllowedStatus(order, false) && !vm.Visits.Any(v => v.Assembly));
            }
            var canChange = await CanAsync("Orders.ChangeStatus") && vm.AllStatuses.Any(s => s != order.Status);
            vm.CanChange = canChange;
            var canViewPayments = await CanAsync("Payments.View");
            var salesCompany = await WarehouseAvailability.ActiveCompanyAsync(shop, HttpContext.RequestAborted);
            vm.SalesActive = salesCompany.HasValue;
            var mode = await OrderDocumentModes.GetAsync(shop, HttpContext.RequestAborted);
            vm.StockDocuments = mode != OrderDocumentMode.OrdersOnly;
            vm.AccountingDocuments = mode == OrderDocumentMode.Accounting;
            if (salesCompany.HasValue && order.Status == OrderStatus.Confirmed && await CanAsync("Warehouse.View"))
                vm.StockPreview = await OrderIssueService.PreviewAsync(shop, order, salesCompany.Value, HttpContext.RequestAborted);
            if (salesCompany.HasValue && order.Status is OrderStatus.Shipped or OrderStatus.Delivered)
                vm.StockIssuedOn = await shop.ActiveDocuments.Where(d => d.OrderN == n &&
                        d.DocumentTypeN == DocumentType.OrderIssue && d.Store.Partner.CompanyPartnerN == salesCompany)
                    .Select(d => (DateOnly?)d.PostedOn).SingleOrDefaultAsync(HttpContext.RequestAborted);
            if (await CanAsync("Sales.View"))
            {
                var salesDocuments = await (from document in OrderIssueService.Sales(shop.ActiveDocuments)
                    join type in shop.DocumentTypes on document.DocumentTypeN equals type.N
                    where document.OrderN == n && shop.OwnCompanyRegisters.Any(r => r.CompanyN != null &&
                        r.CompanyN == document.Store.Partner.CompanyPartnerN)
                    orderby document.CreatedAtUtc, document.N
                    select new
                    {
                        Link = new WarehouseOption(document.N, DocumentType.DisplayName(type.N, document.Direction, type.Name) +
                            " №" + document.Number + " · " + document.Store.Partner.SiteName),
                        Historical = document.DocumentTypeN == DocumentType.Receipt && document.HandoverOn.HasValue &&
                            document.Items.Any(i => i.IsCatalogueIssue)
                    }).ToListAsync(HttpContext.RequestAborted);
                vm.Documents = salesDocuments.Select(d => d.Link).ToList();
                if (vm.SalesActive && vm.AccountingDocuments && canViewPayments &&
                    order.Status is OrderStatus.Shipped or OrderStatus.Delivered)
                    vm.HistoricalReceiptN = salesDocuments.SingleOrDefault(d => d.Historical)?.Link.N;
                vm.SingleReport = await shop.SalesReportSources.Where(s => s.OrderN == n && s.DocumentN != null &&
                        s.Kind == "Sale" && s.Report.IsSingle && shop.OwnCompanyRegisters.Any(c => c.CompanyN == s.Report.CompanyN))
                    .Select(s => new WarehouseOption(s.DocumentN!.Value, s.Report.Invoice.Number))
                    .SingleOrDefaultAsync(HttpContext.RequestAborted);
                var invoices = await shop.Invoices.Where(i => i.Direction == DocumentDirection.Outgoing &&
                        i.Status == "Issued" && shop.OwnCompanyRegisters.Any(c => c.CompanyN == i.CompanyN) &&
                        (i.InvoiceTypeN == InvoiceType.Sale && i.Receipts.Any(r => r.OrderN == n) ||
                         i.Details != null && i.Details.OrderN == n &&
                            (i.InvoiceTypeN == InvoiceType.Advance ||
                             (i.InvoiceTypeN == InvoiceType.Debit || i.InvoiceTypeN == InvoiceType.Credit) &&
                                 i.Details.SourceInvoice!.CompanyN == i.CompanyN)))
                    .OrderBy(i => i.N).Select(i => new { i.N, i.Number, i.InvoiceTypeN, Combined = i.Receipts.Count > 1 })
                    .ToListAsync(HttpContext.RequestAborted);
                vm.Invoices = invoices.Select(i => new WarehouseOption(i.N,
                    (i.InvoiceTypeN == InvoiceType.Advance ? "Авансова фактура" :
                        i.InvoiceTypeN == InvoiceType.Debit ? "Дебитно известие" :
                        i.InvoiceTypeN == InvoiceType.Credit ? "Кредитно известие" : i.Combined ? "Обща фактура" : "Фактура") +
                    " №" + i.Number)).ToList();
                ViewData["ShowAdvances"] = salesCompany is int companyN && vm.SingleReport == null &&
                    (order.CreationChannel != "DirectSale" ||
                        await SalesQueries.ReopenedHandoverOrders(shop.Documents, companyN).ContainsAsync(n, HttpContext.RequestAborted)) &&
                    (invoices.Any(i => i.InvoiceTypeN == InvoiceType.Advance) ||
                     vm.AccountingDocuments && await shop.OrderPayments.AnyAsync(p => p.OrderN == n && p.Kind == PaymentEntryKind.Receipt &&
                         p.Amount > 0 && p.CombinedInvoiceN == null && (order.Status == OrderStatus.Pending || order.Status == OrderStatus.Confirmed ||
                         shop.ActiveDocuments.Any(d => d.OrderN == n && d.DocumentTypeN == DocumentType.Receipt &&
                             d.Direction == DocumentDirection.Outgoing &&
                             shop.OwnCompanyRegisters.Any(c => c.CompanyN == d.Store.Partner.CompanyPartnerN) &&
                             !d.Items.Any(i => i.IsCatalogueIssue) && (!d.HandoverOn.HasValue || p.PaidOn <= d.HandoverOn) &&
                             p.RecordedAtUtc <= (d.OriginalCreatedAtUtc ?? d.CreatedAtUtc) &&
                             p.SubmissionId != (d.OriginalSubmissionId ?? d.SubmissionId))), HttpContext.RequestAborted));
            }
            if (canChange || canViewPayments)
            {
                var (preview, paid, exempt, days) = await OrderPaymentPreviewAsync(order);
                if (canViewPayments)
                {
                    ViewData["CheckoutPlan"] = await Algara.Web.Services.Checkout.OrderPaymentPlan.LoadAsync(shop, order, HttpContext.RequestAborted);
                    vm.Paid = paid;
                    vm.Tracked = order.CreditedAmount > 0m || order.DebitedAmount > 0m || order.DepositPercent.HasValue || paid != 0m ||
                        await shop.OrderPayments.AnyAsync(p => p.OrderN == n, HttpContext.RequestAborted);
                    vm.RequiredDeposit = PaymentRules.Deposit(preview, exempt);
                    if (order.Status is OrderStatus.Pending or OrderStatus.Confirmed)
                    {
                        var assessment = await OrderAutomation.AssessAsync(shop, order, paid, HttpContext.RequestAborted);
                        vm.UpfrontNotice = AdminOrderUpfrontNotice.Create(order, paid, assessment, clock.GetUtcNow().UtcDateTime);
                    }
                }
                vm.CanOverridePayment = canChange && await CanAsync("Payments.Override");
                if (canChange)
                {
                    foreach (var target in new[] { OrderStatus.Confirmed, OrderStatus.Shipped, OrderStatus.Delivered })
                    {
                        var notice = OrderStatusPaymentNotice.Create(preview, target, paid, exempt, days, vm.CanOverridePayment);
                        if (notice != null) vm.PaymentNotices[target] = notice;
                    }
                }
            }
            return View(vm);
        }

        private async Task<(Order Preview, decimal Paid, bool Exempt, int Days)> OrderPaymentPreviewAsync(Order order)
        {
            var ct = HttpContext.RequestAborted;
            var partner = await PaymentRules.PartnerAsync(_shopDb, order, ct);
            // Calculate missing legacy terms on a detached preview; viewing an order must not freeze them.
            var preview = new Order
            {
                Status = order.Status, TotalAmount = order.TotalAmount, CreditedAmount = order.CreditedAmount,
                DebitedAmount = order.DebitedAmount, DepositPercent = order.DepositPercent,
                DepositRequired = order.DepositRequired, DepositRecheckRequired = order.DepositRecheckRequired,
                DeliverySnapshot = order.DeliverySnapshot, OrderItems = order.OrderItems
            };
            if (preview.DepositPercent == null) await PaymentRules.InitializeAsync(_shopDb, preview, ct);
            var paid = await _shopDb.OrderPayments.Where(p => p.OrderN == order.N).SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;
            var exempt = order.Status == OrderStatus.Pending ? partner?.DepositExempt ?? false : order.DepositExempt ?? partner?.DepositExempt ?? false;
            var days = order.Status == OrderStatus.Pending ? partner?.DeferredPaymentDays ?? 0 : order.DeferredPaymentDays ?? partner?.DeferredPaymentDays ?? 0;
            return (preview, paid, exempt, days);
        }

        private async Task<bool> CanPlanPendingAsync(Order order) =>
            order.Status == OrderStatus.Pending &&
            (Algara.Web.Services.Scheduling.VisitRules.NeedsDelivery(order) ||
             Algara.Web.Services.Scheduling.VisitRules.NeedsAssembly(order)) &&
            await CanAsync("Scheduling.View") && await CanAsync("Scheduling.Manage");

        [HttpPost("orders/{n:int}/request-balance")]
        [ValidateAntiForgeryToken]
        [RequirePermission("Orders.View", "Orders.ChangeStatus", "Payments.View")]
        public async Task<IActionResult> RequestOrderBalance([FromRoute] int n, [FromForm] string version, [FromForm] long expected,
            [FromServices] Algara.Web.Services.Checkout.OrderLifecycleService lifecycle)
        {
            if (ModelState.IsValid && await lifecycle.RequestBalanceAsync(n, version, expected, User, HttpContext.RequestAborted))
                TempData["Success"] = "Известието за доплащане е поставено в опашката за изпращане.";
            else
                TempData["Error"] = "Известието не е добавено. Проверете статуса, остатъка, сметката и имейла на клиента.";
            return RedirectToAction(nameof(OrderDetail), new { n });
        }

        [HttpPost("orders/{n}/status")]
        [ValidateAntiForgeryToken]
        [RequirePermission("Orders.View", "Orders.ChangeStatus")]
        public async Task<IActionResult> OrderUpdateStatus(int n, OrderStatus status, string? version, string? waybill, string? paymentException, DateOnly? deliveredOn, [FromServices] Algara.Web.Services.Checkout.OrderLifecycleService lifecycle,
            DateOnly? planDate = null, bool plan = false)
        {
            var current=await _shopDb.Orders.AsNoTracking().Include(o=>o.OrderItems).SingleOrDefaultAsync(o=>o.N==n);
            if(current==null)return NotFound();
            if (plan && (status != OrderStatus.Confirmed || planDate is not { Year: >= 2 and <= 9998 }
                || !await CanPlanPendingAsync(current)))
                ModelState.AddModelError("status", "За планиране изберете „Потвърдена“ за чакаща поръчка с доставка или монтаж.");
            if (status != current.Status && status is OrderStatus.Shipped or OrderStatus.Delivered &&
                Algara.Web.Services.Checkout.OrderLifecycleService.WaitingForManufacture(current))
                ModelState.AddModelError("status", "Първо отбележете готовността на всички индивидуални изделия.");
            var today=Algara.Web.Services.Payments.PaymentRules.Today(HttpContext.RequestServices.GetRequiredService<TimeProvider>());
            if(status==OrderStatus.Delivered && (!deliveredOn.HasValue || deliveredOn>today || deliveredOn<OrderTime.Day(current.CreatedAt)))
                ModelState.AddModelError("deliveredOn","Посочете действителна дата между създаването на поръчката и днес.");
            if (status is OrderStatus.Confirmed or OrderStatus.Shipped or OrderStatus.Delivered &&
                Algara.Web.Services.Checkout.OrderLifecycleService.Allows(current.Status, status)) {
                var canOverride = await CanAsync("Payments.Override");
                var (preview, paid, exempt, days) = await OrderPaymentPreviewAsync(current);
                var notice = OrderStatusPaymentNotice.Create(preview, status, paid, exempt, days, canOverride);
                if (notice != null && (!canOverride || string.IsNullOrWhiteSpace(paymentException) || paymentException.Length > 1000))
                    ModelState.AddModelError("paymentException", notice.Message + (paymentException?.Length > 1000 ? " Въведената причина е по-дълга от 1000 знака." : ""));
            }
            if (!ModelState.IsValid || !await lifecycle.ChangeAsync(n, status, version, User, HttpContext.RequestAborted, waybill, paymentException, deliveredOn))
            {
                if (ModelState.IsValid)
                    ModelState.AddModelError("status", lifecycle.StockError ?? "Промяната не е записана. Проверете плащанията, датата, наличностите и актуалността на поръчката.");
                ViewData["PostedPaymentException"]=paymentException;
                ViewData["PostedDeliveredOn"]=deliveredOn?.ToString("yyyy-MM-dd");
                ViewData["PostedOrderVersion"]=version;
                ViewData["PostedOrderStatus"]=status;
                ViewData["PostedWaybill"]=waybill;
                _shopDb.ChangeTracker.Clear();
                var result=await OrderDetail(n,_shopDb,planDate);
                if(result is ViewResult view) view.ViewName="OrderDetail";
                return result;
            }
            TempData["Success"] = current.Status == status ? "Товарителницата е записана." : "Статусът на поръчката е обновен.";
            if (plan)
                return RedirectToRoute("ScheduleNew", new { orderN = n, date = planDate?.ToString("yyyy-MM-dd") });
            return RedirectToAction(nameof(OrderDetail), new { n });
        }

        // ═══════════════════════════════════════════════════════════
        //  USERS
        // ═══════════════════════════════════════════════════════════

        [HttpGet("users")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        [RequirePermission("Users.View")]
        public async Task<IActionResult> Users(string? search = null, bool? active = null, int page = 1, bool? staff = null)
        {
            search = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
            if (search?.Length > 200) search = search[..200];
            var query = _identityDb.Users.AsNoTracking();
            if (active.HasValue) query = query.Where(u => u.IsActive == active.Value);
            if (staff.HasValue)
            {
                var memberships = _identityDb.StaffMemberships();
                query = query.Where(u => memberships.Any(m => m.UserN == u.N) == staff.Value);
            }
            if (search != null)
            {
                var numericId = int.TryParse(search, out var parsedId) ? parsedId : -1;
                query = query.Where(u => u.N == numericId || u.UserName.Contains(search) ||
                    u.DisplayName.Contains(search) || u.FullName.Contains(search) || u.Email.Contains(search) ||
                    (u.FirstName != null && u.FirstName.Contains(search)) ||
                    (u.LastName != null && u.LastName.Contains(search)) ||
                    (u.PhoneNumber != null && u.PhoneNumber.Contains(search)));
            }
            var ct = HttpContext.RequestAborted;
            var total = await query.CountAsync(ct);
            var totalPages = Math.Max(1, (int)Math.Ceiling(total / 20d));
            page = Math.Clamp(page, 1, totalPages);
            var canAssignRoles = await CanAsync("Access.AssignRoles");
            var users = await query.OrderBy(u => u.UserName).ThenBy(u => u.N)
                .Skip((page - 1) * 20).Take(20).Select(u => new AdminUserSummaryViewModel
                {
                    N = u.N, UserName = u.UserName, DisplayName = u.DisplayName, Email = u.Email,
                    PhoneNumber = u.PhoneNumber, IsActive = u.IsActive,
                    IsLocked = u.LockoutUntil > DateTime.Now,
                    SecurityStamp = canAssignRoles ? u.SecurityStamp : null
                }).ToListAsync(ct);
            var userNumbers = users.Select(u => u.N).ToArray();
            var roleRows = await _identityDb.UserRoles.AsNoTracking().Where(r => userNumbers.Contains(r.UserN))
                .Select(r => new { r.UserN, r.Role.Name }).ToListAsync(ct);
            var roles = roleRows.ToLookup(r => r.UserN, r => r.Name);
            ViewBag.AllRoles = canAssignRoles
                ? (await _identityDb.Roles.AsNoTracking().Select(r => r.Name).ToListAsync(ct))
                    .Where(StaffRoles.IsStaff)
                    .Select(name => new SelectListItem(AdminAccessFormViewModel.RoleLabel(name), name))
                    .OrderBy(item => item.Text).ToList()
                : new List<SelectListItem>();
            return View(new AdminUserListViewModel
            {
                Rows = users.Select(u => new AdminUserRowViewModel { User = u, Roles = roles[u.N].OrderBy(r => r).ToList() }).ToList(),
                Search = search, Active = active, Staff = staff, Page = page, TotalPages = totalPages, Total = total
            });
        }

        [HttpPost("users/assign-role")]
        [ValidateAntiForgeryToken]
        [RequirePermission("Users.View", "Access.AssignRoles")]
        public async Task<IActionResult> AssignRole(AdminUserRoleViewModel vm)
        {
            var result = await ChangeUserRoleAsync(vm, add: true);
            TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
                ? (result.Changed ? "Ролята е добавена. Потребителят трябва да влезе отново." : "Потребителят вече има тази роля.")
                : result.Error;
            if (Request.Headers["X-Algara-Editor"] == "user-access") return NoContent();
            return RedirectToAction(nameof(Users));
        }

        [HttpPost("users/remove-role")]
        [ValidateAntiForgeryToken]
        [RequirePermission("Users.View", "Access.AssignRoles")]
        public async Task<IActionResult> RemoveRole(AdminUserRoleViewModel vm)
        {
            var result = await ChangeUserRoleAsync(vm, add: false);
            TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
                ? (result.Changed ? "Ролята е отнета. Предишните сесии на потребителя вече са невалидни." : "Потребителят няма тази роля.")
                : result.Error;
            if (Request.Headers["X-Algara-Editor"] == "user-access") return NoContent();
            return RedirectToAction(nameof(Users));
        }

        private async Task<AccessChangeResult> ChangeUserRoleAsync(AdminUserRoleViewModel vm, bool add)
        {
            if (!ModelState.IsValid) return AccessChangeResult.Reject("Невалидни данни. Презаредете страницата.");
            var target = await _identityDb.Users.AsNoTracking().SingleOrDefaultAsync(u => u.UserName == vm.Username, HttpContext.RequestAborted);
            if (target == null) return AccessChangeResult.Reject("Потребителят не е намерен.");
            return await HttpContext.RequestServices.GetRequiredService<AccessManagementService>()
                .SetUserRoleAsync(User, target.Id, vm.RoleName, add, vm.ExpectedSecurityStamp, HttpContext.RequestAborted);
        }

        // ═══════════════════════════════════════════════════════════
        //  PROMOTIONS
        // ═══════════════════════════════════════════════════════════

        [HttpGet("promotions")]
        [RequirePermission("Promotions.View")]
        public async Task<IActionResult> Promotions()
        {
            var promotions = await _promotionRepo.GetAllAsync();
            return View(promotions);
        }

        [HttpGet("promotions/create")]
        [RequirePermission("Promotions.View", "Promotions.Create")]
        public async Task<IActionResult> PromotionCreate()
        {
            var vm = new AdminPromotionFormViewModel();
            await LoadPromotionCategoriesAsync(vm);
            return View(vm);
        }

        [HttpPost("promotions/create")]
        [ValidateAntiForgeryToken]
        [RequirePermission("Promotions.View", "Promotions.Create")]
        public async Task<IActionResult> PromotionCreate(AdminPromotionFormViewModel vm)
        {
            if (!vm.IsActive && !await CanAsync("Promotions.Deactivate")) return Forbid();
            await using var tx = await _shopDb.BeginCatalogWriteAsync(HttpContext.RequestAborted);
            await PreparePromotionPricesAsync(vm, new Dictionary<int, ProductPromotion>());
            await ValidatePromotionAsync(vm, excludePromotionN: null);

            if (!ModelState.IsValid)
            {
                await RehydrateProductRowsAsync(vm, existingMap: new Dictionary<int, ProductPromotion>(), excludePromotionN: null);
                return View(vm);
            }

            var currentUserN = await GetCurrentUserNAsync();

            var promotion = new Promotion
            {
                Name        = vm.Name,
                StartDate   = vm.StartDate,
                EndDate     = vm.EndDate,
                Type        = vm.Type,
                IsActive    = vm.IsActive,
                UserCreated = currentUserN,
                CreatedAt   = DateTime.Now,
            };
            foreach (var row in vm.ProductRows.Where(r => r.Included))
            {
                promotion.ProductPromotions.Add(new ProductPromotion
                {
                    ProductN        = row.ProductN,
                    OriginalPrice   = row.OriginalPrice,
                    PromoPrice      = row.PromoPrice,
                    DiscountPercent = row.DiscountPercent,
                    Note            = string.IsNullOrWhiteSpace(row.Note) ? null : row.Note.Trim(),
                });
            }
            _shopDb.Promotions.Add(promotion);
            await _shopDb.SaveChangesAsync();
            if (tx != null) await tx.CommitAsync(HttpContext.RequestAborted);

            TempData["Success"] = $"Промоцията \"{promotion.Name}\" е създадена успешно.";
            return RedirectToAction(nameof(Promotions));
        }

        [HttpGet("promotions/edit/{n}")]
        [RequirePermission("Promotions.View", "Promotions.Edit")]
        public async Task<IActionResult> PromotionEdit(int n)
        {
            var promotion = await _promotionRepo.GetByNWithProductsAsync(n);
            if (promotion == null) return NotFound();

            var existingMap = promotion.ProductPromotions.ToDictionary(pp => pp.ProductN);

            var vm = new AdminPromotionFormViewModel
            {
                N           = promotion.N,
                Name        = promotion.Name,
                StartDate   = promotion.StartDate,
                EndDate     = promotion.EndDate,
                Type        = promotion.Type,
                IsActive    = promotion.IsActive,
                ProductRows = await LoadProductRowsAsync(existingMap, promotion.StartDate, promotion.EndDate, promotion.N),
            };
            await LoadPromotionCategoriesAsync(vm);
            return View(vm);
        }

        [HttpPost("promotions/edit/{n}")]
        [ValidateAntiForgeryToken]
        [RequirePermission("Promotions.View", "Promotions.Edit")]
        public async Task<IActionResult> PromotionEdit(AdminPromotionFormViewModel vm)
        {
            await using var tx = await _shopDb.BeginCatalogWriteAsync(HttpContext.RequestAborted);
            var promotion = await _shopDb.Promotions
                .Include(pr => pr.ProductPromotions)
                .FirstOrDefaultAsync(pr => pr.N == vm.N);
            if (promotion == null) return NotFound();
            if (vm.IsActive != promotion.IsActive && !await CanAsync("Promotions.Deactivate")) return Forbid();

            var existingMap = promotion.ProductPromotions.ToDictionary(pp => pp.ProductN);
            await PreparePromotionPricesAsync(vm, existingMap);
            await ValidatePromotionAsync(vm, excludePromotionN: vm.N);

            if (!ModelState.IsValid)
            {
                await RehydrateProductRowsAsync(vm, existingMap, excludePromotionN: vm.N);
                return View(vm);
            }

            promotion.Name      = vm.Name;
            promotion.StartDate = vm.StartDate;
            promotion.EndDate   = vm.EndDate;
            promotion.Type      = vm.Type;
            promotion.IsActive  = vm.IsActive;

            var incomingByProductN = vm.ProductRows.Where(r => r.Included).ToDictionary(r => r.ProductN);
            var existingByProductN = promotion.ProductPromotions.ToDictionary(pp => pp.ProductN);

            // Изтрий премахнатите
            foreach (var pp in existingByProductN.Values.Where(pp => !incomingByProductN.ContainsKey(pp.ProductN)).ToList())
                _shopDb.ProductPromotions.Remove(pp);

            // Обнови или добави
            foreach (var row in incomingByProductN.Values)
            {
                var note = string.IsNullOrWhiteSpace(row.Note) ? null : row.Note.Trim();
                if (existingByProductN.TryGetValue(row.ProductN, out var pp))
                {
                    pp.OriginalPrice   = row.OriginalPrice;
                    pp.PromoPrice      = row.PromoPrice;
                    pp.DiscountPercent = row.DiscountPercent;
                    pp.Note            = note;
                }
                else
                {
                    _shopDb.ProductPromotions.Add(new ProductPromotion
                    {
                        ProductN        = row.ProductN,
                        PromotionN      = promotion.N,
                        OriginalPrice   = row.OriginalPrice,
                        PromoPrice      = row.PromoPrice,
                        DiscountPercent = row.DiscountPercent,
                        Note            = note,
                    });
                }
            }

            await _shopDb.SaveChangesAsync();
            if (tx != null) await tx.CommitAsync(HttpContext.RequestAborted);

            TempData["Success"] = $"Промоцията \"{promotion.Name}\" е обновена успешно.";
            return RedirectToAction(nameof(Promotions));
        }

        [HttpPost("promotions/toggle/{n}")]
        [ValidateAntiForgeryToken]
        [RequirePermission("Promotions.View", "Promotions.Deactivate")]
        public async Task<IActionResult> PromotionToggle(int n)
        {
            await using var tx = await _shopDb.BeginCatalogWriteAsync(HttpContext.RequestAborted);
            var promotion = await _shopDb.Promotions.FindAsync(n);
            if (promotion == null) return NotFound();

            if (!promotion.IsActive)
            {
                var ids = await _shopDb.ProductPromotions.Where(pp => pp.PromotionN == n).Select(pp => pp.ProductN).ToListAsync();
                var conflicts = await GetOverlappingPromotionsAsync(ids, promotion.StartDate, promotion.EndDate, n);
                if (conflicts.Count > 0)
                {
                    TempData["Error"] = $"Има включен продукт в активна промоция „{conflicts[0].PromotionName}“ през този период.";
                    return RedirectToAction(nameof(Promotions));
                }
            }
            promotion.IsActive = !promotion.IsActive;
            await _shopDb.SaveChangesAsync();
            if (tx != null) await tx.CommitAsync(HttpContext.RequestAborted);

            TempData["Success"] = promotion.IsActive
                ? $"\"{promotion.Name}\" е активирана."
                : $"\"{promotion.Name}\" е деактивирана.";
            return RedirectToAction(nameof(Promotions));
        }

        [HttpPost("promotions/delete/{n}")]
        [ValidateAntiForgeryToken]
        [RequirePermission("Promotions.View", "Promotions.Delete")]
        public async Task<IActionResult> PromotionDelete(int n)
        {
            await using var tx = await _shopDb.BeginCatalogWriteAsync(HttpContext.RequestAborted);
            await _promotionRepo.DeleteAsync(n);
            if (tx != null) await tx.CommitAsync(HttpContext.RequestAborted);
            TempData["Success"] = "Промоцията е изтрита.";
            return RedirectToAction(nameof(Promotions));
        }

        // ─── Помощни методи за промоции ──────────────────────────

        // Reference prices come only from the database, never from editable/hidden form values.
        private async Task PreparePromotionPricesAsync(
            AdminPromotionFormViewModel vm, IDictionary<int, ProductPromotion> existing)
        {
            var productNs = vm.ProductRows.Select(r => r.ProductN).Distinct().ToList();
            var products = (await _shopDb.Products.Where(p => productNs.Contains(p.N)).ToListAsync())
                .ToDictionary(p => p.N);
            var selected = new HashSet<int>();

            for (var i = 0; i < vm.ProductRows.Count; i++)
            {
                var row = vm.ProductRows[i];
                if (!products.TryGetValue(row.ProductN, out var product) || !product.IsActive || product.IsService)
                {
                    if (row.Included)
                        ModelState.AddModelError($"ProductRows[{i}].Included", "Избраният продукт не е активна стока или не съществува.");
                    continue;
                }
                if (row.Included && !selected.Add(row.ProductN))
                    ModelState.AddModelError($"ProductRows[{i}].Included", "Продуктът е избран повече от веднъж.");

                row.CurrentPrice = product.Price;
                row.OriginalPrice = existing.TryGetValue(row.ProductN, out var saved) && !row.RefreshOriginalPrice
                    ? saved.OriginalPrice : product.Price;
                if (row.PromoPrice > 0 && row.PromoPrice < row.OriginalPrice)
                {
                    // Preserve an entered percentage only when it produces the exact final cents.
                    // Otherwise derive it, so a forged percentage cannot mislabel the discount.
                    var matchesFinalPrice = vm.Type == PromotionType.Percent
                        && row.DiscountPercent > 0 && row.DiscountPercent <= 99.999m
                        && row.DiscountPercent == decimal.Round(row.DiscountPercent, 3)
                        && decimal.Round(row.OriginalPrice * (1m - row.DiscountPercent / 100m),
                            2, MidpointRounding.AwayFromZero) == row.PromoPrice;
                    if (!matchesFinalPrice)
                        row.DiscountPercent = decimal.Round((row.OriginalPrice - row.PromoPrice) / row.OriginalPrice * 100m,
                            3, MidpointRounding.AwayFromZero);
                }
                else
                {
                    row.DiscountPercent = 0m;
                }
            }
        }

        /// <summary>Валидира периода, редовете и припокриването на промоция.</summary>
        private async Task ValidatePromotionAsync(AdminPromotionFormViewModel vm, int? excludePromotionN)
        {
            if (!Enum.IsDefined(vm.Type))
                ModelState.AddModelError(nameof(vm.Type), "Изберете валиден режим.");
            if (vm.EndDate < vm.StartDate)
                ModelState.AddModelError(nameof(vm.EndDate), "Крайната дата трябва да е след началната.");

            var included = vm.ProductRows.Where(r => r.Included).ToList();
            if (included.Count == 0)
                ModelState.AddModelError(string.Empty, "Изберете поне един продукт.");

            // PromoPrice > 0 AND PromoPrice < OriginalPrice
            for (int i = 0; i < vm.ProductRows.Count; i++)
            {
                var row = vm.ProductRows[i];
                if (!row.Included) continue;
                if (row.Note?.Length > 500)
                    ModelState.AddModelError($"ProductRows[{i}].Note", "Бележката може да съдържа най-много 500 знака.");

                if (row.OriginalPrice <= 0)
                {
                    ModelState.AddModelError($"ProductRows[{i}].OriginalPrice",
                        "Оригиналната цена трябва да е положителна.");
                }
                if (row.PromoPrice <= 0)
                {
                    ModelState.AddModelError($"ProductRows[{i}].PromoPrice",
                        "Крайната цена трябва да е по-голяма от 0 €.");
                }
                else if (row.PromoPrice >= row.OriginalPrice)
                {
                    ModelState.AddModelError($"ProductRows[{i}].PromoPrice",
                        "Крайната цена трябва да е по-малка от оригиналната.");
                }
                if (row.PromoPrice != decimal.Round(row.PromoPrice, 2))
                    ModelState.AddModelError($"ProductRows[{i}].PromoPrice", "Крайната цена може да има най-много два знака след десетичния разделител.");
                if (row.DiscountPercent >= 100m)
                    ModelState.AddModelError($"ProductRows[{i}].PromoPrice", "Отстъпката не може да надвишава 99,999%. Увеличете крайната цена.");
            }

            if (included.Count > 0 && vm.EndDate >= vm.StartDate)
            {
                var productNs = included.Select(r => r.ProductN).ToList();
                var overlaps  = await GetOverlappingPromotionsAsync(productNs, vm.StartDate, vm.EndDate, excludePromotionN);

                foreach (var (productN, promoName) in overlaps)
                {
                    var idx = vm.ProductRows.FindIndex(r => r.ProductN == productN);
                    if (idx >= 0)
                    {
                        ModelState.AddModelError($"ProductRows[{idx}].Included",
                            $"Продуктът вече е в активна промоция \"{promoName}\" през този период.");
                    }
                }
            }
        }

        /// <summary>
        /// За списък от продукти връща двойки (ProductN, PromotionName) — първата активна промоция
        /// (различна от excludePromotionN), която се припокрива с [start, end].
        /// </summary>
        private async Task<List<(int ProductN, string PromotionName)>> GetOverlappingPromotionsAsync(
            IEnumerable<int> productNs, DateTime start, DateTime end, int? excludePromotionN)
        {
            var set = productNs.ToHashSet();
            var rows = await _shopDb.ProductPromotions
                .Include(pp => pp.Promotion)
                .Where(pp => set.Contains(pp.ProductN)
                          && pp.Promotion.IsActive
                          && (excludePromotionN == null || pp.PromotionN != excludePromotionN)
                          && pp.Promotion.StartDate <= end
                          && pp.Promotion.EndDate   >= start)
                .Select(pp => new { pp.ProductN, pp.Promotion.Name })
                .ToListAsync();

            return rows
                .GroupBy(r => r.ProductN)
                .Select(g => (g.Key, g.First().Name))
                .ToList();
        }

        private async Task LoadPromotionCategoriesAsync(AdminPromotionFormViewModel vm)
            => vm.Categories = (await _categoryRepo.GetAllWithSubCategoriesAsync()).OrderBy(c => c.Name).ToList();

        private static AdminPromotionProductRowViewModel PromotionRow(Product p, ProductPromotion? saved = null)
            => new()
            {
                ProductN = p.N, ProductName = p.Name, Sku = p.Sku,
                ImageUrl = p.GetMainImageUrl(), CurrentPrice = p.Price,
                Included = true, OriginalPrice = saved?.OriginalPrice ?? p.Price,
                PromoPrice = saved?.PromoPrice ?? p.Price, DiscountPercent = saved?.DiscountPercent ?? 0m,
                Note = saved?.Note, IsAvailable = p.IsActive && !p.IsService
            };

        // Unavailable saved rows remain visible so they cannot disappear silently.
        private async Task<List<AdminPromotionProductRowViewModel>> LoadProductRowsAsync(
            IDictionary<int, ProductPromotion> existing, DateTime startDate, DateTime endDate, int? excludePromotionN)
        {
            var ids = existing.Keys.ToList();
            var products = await _shopDb.Products.Include(p => p.Images).Where(p => ids.Contains(p.N))
                .OrderBy(p => p.Name).ThenBy(p => p.N).ToListAsync();
            var overlaps = (await GetOverlappingPromotionsAsync(ids, startDate, endDate, excludePromotionN))
                .ToDictionary(x => x.ProductN, x => x.PromotionName);
            return products.Select(p =>
            {
                var row = PromotionRow(p, existing[p.N]);
                row.OverlappingPromotionName = overlaps.GetValueOrDefault(p.N);
                return row;
            }).ToList();
        }

        // Preserve submitted order/indices and raw ModelState values for correctly placed errors.
        private async Task RehydrateProductRowsAsync(AdminPromotionFormViewModel vm,
            IDictionary<int, ProductPromotion> existingMap, int? excludePromotionN)
        {
            var ids = vm.ProductRows.Select(r => r.ProductN).Distinct().ToList();
            var products = await _shopDb.Products.Include(p => p.Images).Where(p => ids.Contains(p.N)).ToDictionaryAsync(p => p.N);
            var overlaps = (await GetOverlappingPromotionsAsync(ids, vm.StartDate, vm.EndDate, excludePromotionN))
                .ToDictionary(x => x.ProductN, x => x.PromotionName);
            foreach (var row in vm.ProductRows)
            {
                products.TryGetValue(row.ProductN, out var p);
                row.ProductName = p?.Name ?? "Недостъпен продукт";
                row.Sku = p?.Sku ?? string.Empty;
                row.ImageUrl = p?.GetMainImageUrl();
                row.IsAvailable = p is { IsActive: true, IsService: false };
                row.CurrentPrice = p?.Price ?? 0m;
                row.OriginalPrice = existingMap.TryGetValue(row.ProductN, out var saved) && !row.RefreshOriginalPrice
                    ? saved.OriginalPrice : row.CurrentPrice;
                row.OverlappingPromotionName = overlaps.GetValueOrDefault(row.ProductN);
            }
            await LoadPromotionCategoriesAsync(vm);
        }

        /// <summary>Връща N на текущо логнатия админ; 1 при неуспех (safe fallback).</summary>
        private async Task<int> GetCurrentUserNAsync()
        {
            var username = User.Identity?.Name;
            if (string.IsNullOrEmpty(username)) return 1;

            var user = await _userService.GetUserByUsernameAsync(username);
            return user?.N ?? 1;
        }
    }
}
