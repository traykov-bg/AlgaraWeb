using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Data.Repositories;
using Algara.Identity.Data;
using Algara.Identity.Authorization;
using Algara.Web.Helpers;
using Algara.Web.Services.Payments;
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
        //  DASHBOARD
        // ═══════════════════════════════════════════════════════════

        [HttpGet("")]
        [HttpGet("index")]
        [RequirePermission("Dashboard.View")]
        public async Task<IActionResult> Index()
        {
            var products = await CanAsync("Products.View");
            var categories = await CanAsync("Categories.View");
            var users = await CanAsync("Users.View");
            var orders = await CanAsync("Orders.View");
            var vm = new AdminDashboardViewModel
            {
                TotalActiveProducts = products ? await _shopDb.Products.CountAsync(p => p.IsActive) : 0,
                TotalCategories     = categories ? await _shopDb.Categories.CountAsync(c => c.IsActive) : 0,
                TotalUsers          = users ? await _identityDb.Users.CountAsync() : 0,
                OrdersPending       = orders ? await _orderRepo.GetCountByStatusAsync(OrderStatus.Pending) : 0,
                OrdersConfirmed     = orders ? await _orderRepo.GetCountByStatusAsync(OrderStatus.Confirmed) : 0,
                OrdersShipped       = orders ? await _orderRepo.GetCountByStatusAsync(OrderStatus.Shipped) : 0,
                OrdersDelivered     = orders ? await _orderRepo.GetCountByStatusAsync(OrderStatus.Delivered) : 0,
                OrdersCancelled     = orders ? await _orderRepo.GetCountByStatusAsync(OrderStatus.Cancelled) : 0,
            };
            return View(vm);
        }

        // ═══════════════════════════════════════════════════════════
        //  PRODUCTS
        // ═══════════════════════════════════════════════════════════

        [HttpGet("products")]
        [RequirePermission("Products.View")]
        public async Task<IActionResult> Products(int page = 1, string sort = "name_asc", string cats = "")
        {
            const int pageSize = 20;

            var allCategories = await _shopDb.Categories.OrderBy(c => c.Name).ToListAsync();

            IQueryable<Product> baseQuery = _shopDb.Products.Include(p => p.Category);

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
                        baseQuery = baseQuery.Where(p => p.CategoryN == null || realIds.Contains(p.CategoryN!.Value));
                    else if (hasNull)
                        baseQuery = baseQuery.Where(p => p.CategoryN == null);
                    else
                        baseQuery = baseQuery.Where(p => p.CategoryN != null && realIds.Contains(p.CategoryN!.Value));
                }
            }

            // Apply multi-column sort
            IOrderedQueryable<Product>? ordered = null;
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
                        ("category", true)  => baseQuery.OrderBy(p => p.Category!.Name),
                        ("category", false) => baseQuery.OrderByDescending(p => p.Category!.Name),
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
                        ("category", true)  => ordered.ThenBy(p => p.Category!.Name),
                        ("category", false) => ordered.ThenByDescending(p => p.Category!.Name),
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
            var items = await ordered.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();

            var vm = new AdminProductListViewModel
            {
                Products       = items,
                CurrentPage    = page,
                TotalPages     = (int)Math.Ceiling(total / (double)pageSize),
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
        public async Task<IActionResult> ProductToggle(int n)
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
            return RedirectToAction(nameof(Products));
        }

        // ═══════════════════════════════════════════════════════════
        //  CATEGORIES
        // ═══════════════════════════════════════════════════════════

        [HttpGet("categories")]
        [RequirePermission("Categories.View")]
        public async Task<IActionResult> Categories()
        {
            var categories = await _shopDb.Categories
                .Include(c => c.Products)
                .OrderBy(c => c.Name)
                .ToListAsync();
            return View(categories);
        }

        [HttpGet("categories/create")]
        [RequirePermission("Categories.View", "Categories.Create")]
        public IActionResult CategoryCreate()
            => View(new AdminCategoryFormViewModel());

        [HttpPost("categories/create")]
        [ValidateAntiForgeryToken]
        [RequirePermission("Categories.View", "Categories.Create")]
        public async Task<IActionResult> CategoryCreate(AdminCategoryFormViewModel vm)
        {
            if (!vm.IsActive && !await CanAsync("Categories.Deactivate")) return Forbid();
            // Ако slug-ът е празен, го генерираме от Name
            if (string.IsNullOrWhiteSpace(vm.Slug))
                vm.Slug = SlugHelper.Generate(vm.Name);

            if (!ModelState.IsValid) return View(vm);

            var category = new Category
            {
                Name        = vm.Name,
                Slug        = vm.Slug,
                Description = vm.Description,
                IsFeatured  = vm.IsFeatured,
                IsActive    = vm.IsActive,
            };
            await _categoryRepo.AddAsync(category);

            TempData["Success"] = $"Категорията \"{category.Name}\" е добавена успешно.";
            return RedirectToAction(nameof(Categories));
        }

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
        public async Task<IActionResult> CategoryEdit(AdminCategoryFormViewModel vm)
        {
            // Ако slug-ът е празен, го генерираме от Name
            if (string.IsNullOrWhiteSpace(vm.Slug))
                vm.Slug = SlugHelper.Generate(vm.Name);

            if (!ModelState.IsValid)
            {
                // Зареди под-категориите отново при грешка
                vm.SubCategories = await _shopDb.SubCategories
                    .Where(sc => sc.CategoryN == vm.N && sc.IsActive)
                    .Select(sc => new AdminSubCategoryViewModel { N = sc.N, Name = sc.Name, Slug = sc.Slug })
                    .ToListAsync();
                return View(vm);
            }

            var category = await _shopDb.Categories.FindAsync(vm.N);
            if (category == null) return NotFound();
            if (vm.IsActive != category.IsActive && !await CanAsync("Categories.Deactivate")) return Forbid();

            category.Name        = vm.Name;
            category.Slug        = vm.Slug;
            category.Description = vm.Description;
            category.IsFeatured  = vm.IsFeatured;
            category.IsActive    = vm.IsActive;

            await _categoryRepo.UpdateAsync(category);

            TempData["Success"] = $"Категорията \"{category.Name}\" е обновена успешно.";
            return RedirectToAction(nameof(Categories));
        }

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

            var category = await _shopDb.Categories.FindAsync(n);
            if (category == null) return NotFound();

            var slug = SlugHelper.Generate(name);
            _shopDb.SubCategories.Add(new SubCategory
            {
                CategoryN = n,
                Name      = name.Trim(),
                Slug      = slug,
                IsActive  = true,
            });
            await _shopDb.SaveChangesAsync();

            TempData["Success"] = $"Под-категорията \"{name.Trim()}\" е добавена.";
            return RedirectToAction(nameof(CategoryEdit), new { n });
        }

        [HttpPost("categories/subcategories/delete/{sn}")]
        [ValidateAntiForgeryToken]
        [RequirePermission("Categories.View", "Categories.Delete")]
        public async Task<IActionResult> SubCategoryDelete(int sn)
        {
            var sub = await _shopDb.SubCategories.FindAsync(sn);
            if (sub == null) return NotFound();

            int categoryN = sub.CategoryN;
            sub.IsActive = false;
            await _shopDb.SaveChangesAsync();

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
            var category = await _shopDb.Categories.FindAsync(n);
            if (category == null) return NotFound();

            category.IsActive = !category.IsActive;
            await _shopDb.SaveChangesAsync();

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
        {
            var slides = await _heroSlideRepo.GetAllAsync();
            return View(slides.OrderBy(s => s.Title,
                StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo("bg-BG"), true)).ThenBy(s => s.N));
        }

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
        public async Task<IActionResult> HeroSlideCreate(AdminHeroSlideFormViewModel vm)
        {
            if (!vm.IsActive && !await CanAsync("Content.Deactivate")) return Forbid();
            if (!ModelState.IsValid)
            {
                ViewBag.HeroSlideCategories = await _categoryRepo.GetAllAsync();
                return View(vm);
            }

            var slide = new HeroSlide
            {
                ImageUrl     = vm.ImageUrl,
                EyebrowText  = vm.EyebrowText,
                Title        = vm.Title,
                Subtitle     = vm.Subtitle,
                ButtonText   = vm.ButtonText,
                ButtonUrl    = vm.ButtonUrl,
                IsActive     = vm.IsActive,
            };
            await _heroSlideRepo.AddAsync(slide);

            TempData["Success"] = $"Слайдът \"{slide.Title}\" е добавен успешно.";
            return RedirectToAction(nameof(HeroSlides));
        }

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
        public async Task<IActionResult> HeroSlideEdit(AdminHeroSlideFormViewModel vm)
        {
            if (!ModelState.IsValid)
            {
                ViewBag.HeroSlideCategories = await _categoryRepo.GetAllAsync();
                return View(vm);
            }

            var slide = await _heroSlideRepo.GetByNAsync(vm.N);
            if (slide == null) return NotFound();
            if (vm.IsActive != slide.IsActive && !await CanAsync("Content.Deactivate")) return Forbid();

            slide.ImageUrl     = vm.ImageUrl;
            slide.EyebrowText  = vm.EyebrowText;
            slide.Title        = vm.Title;
            slide.Subtitle     = vm.Subtitle;
            slide.ButtonText   = vm.ButtonText;
            slide.ButtonUrl    = vm.ButtonUrl;
            slide.IsActive     = vm.IsActive;

            await _heroSlideRepo.UpdateAsync(slide);

            TempData["Success"] = $"Слайдът \"{slide.Title}\" е обновен успешно.";
            return RedirectToAction(nameof(HeroSlides));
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
        public async Task<IActionResult> HeroSlideUploadImage(IFormFile file)
        {
            if (!await CanAsync("Content.Create") && !await CanAsync("Content.Edit")) return Forbid();
            if (file == null || file.Length == 0)
                return BadRequest(new { error = "Не е избран файл." });

            var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            var allowed = new[] { ".jpg", ".jpeg", ".png", ".gif", ".webp" };
            if (!allowed.Contains(ext))
                return BadRequest(new { error = "Позволени формати: JPG, PNG, GIF, WEBP." });

            if (file.Length > 5 * 1024 * 1024)
                return BadRequest(new { error = "Файлът е твърде голям (max 5 MB)." });

            var dir = Path.Combine(_env.WebRootPath, "images", "uploads");
            Directory.CreateDirectory(dir);

            // If the file was already uploaded (e.g. user selected it from the uploads folder),
            // reuse the existing file instead of creating a duplicate with a new GUID.
            var originalName = Path.GetFileName(file.FileName);
            var existingPath = Path.Combine(dir, originalName);
            if (System.IO.File.Exists(existingPath))
                return Ok(new { url = $"/images/uploads/{originalName}" });

            var fileName = $"{Guid.NewGuid()}{ext}";
            var filePath = Path.Combine(dir, fileName);

            using var stream = new FileStream(filePath, FileMode.Create);
            await file.CopyToAsync(stream);

            return Ok(new { url = $"/images/uploads/{fileName}" });
        }

        // ═══════════════════════════════════════════════════════════
        //  ORDERS
        // ═══════════════════════════════════════════════════════════

        [HttpGet("orders")]
        [RequirePermission("Orders.View")]
        public async Task<IActionResult> Orders(OrderStatus? status = null, string? search = null)
        {
            var allOrders = await _orderRepo.GetAllAsync();
            var orders    = status.HasValue
                ? allOrders.Where(o => o.Status == status)
                : allOrders;

            search=search?.Trim();
            if(!string.IsNullOrEmpty(search)) orders=orders.Where(o=>o.N.ToString()==search.TrimStart('#') ||
                (o.ContactName?.Contains(search,StringComparison.OrdinalIgnoreCase)??false) ||
                (o.ContactPhone?.Contains(search,StringComparison.OrdinalIgnoreCase)??false));
            var userNs  = orders.Select(o => o.UserN).Distinct().ToList();
            var userMap = await _identityDb.Users
                .Where(u => userNs.Contains(u.N))
                .ToDictionaryAsync(u => u.N);

            var rows = orders.Select(o => new AdminOrderRowViewModel
            {
                Order           = o,
                UserDisplayName = o.ContactName ?? (userMap.TryGetValue(o.UserN ?? 0, out var u) ? (u.DisplayName ?? u.UserName) : $"#{o.UserN}"),
                UserEmail       = o.ContactEmail ?? (userMap.TryGetValue(o.UserN ?? 0, out var u2) ? u2.Email : string.Empty),
            });

            return View(new AdminOrderListViewModel { Rows = rows, StatusFilter = status, Search = search });
        }

        [HttpGet("orders/{n}")]
        [RequirePermission("Orders.View")]
        public async Task<IActionResult> OrderDetail(int n, [FromServices] Algara.Data.Data.ShopDbContext shop)
        {
            var order = await _orderRepo.GetByNAsync(n);
            if (order == null) return NotFound();

            var user = await _identityDb.Users.FirstOrDefaultAsync(u => u.N == order.UserN);

            var vm = new AdminOrderDetailViewModel
            {
                Order           = order,
                History = await shop.Set<OrderEvent>().AsNoTracking().Where(e => e.OrderN == n).OrderByDescending(e => e.OccurredAtUtc).ThenByDescending(e => e.N).ToListAsync(),
                AllStatuses = Enum.GetValues<OrderStatus>().Where(s => s == order.Status || Algara.Web.Services.Checkout.OrderLifecycleService.Allows(order.Status, s)),
                UserDisplayName = order.ContactName ?? (user != null ? (user.DisplayName ?? user.UserName) : $"#{order.UserN}"),
                UserEmail       = order.ContactEmail ?? user?.Email ?? string.Empty,
            };
            var actorIds = vm.History.Select(e => e.ActorId).Append(order.CreatedByStaffId ?? "").Distinct().ToArray();
            var actors = await _identityDb.Users.AsNoTracking().Where(u => actorIds.Contains(u.Id))
                .Select(u => new { u.Id, u.FirstName, u.LastName, u.DisplayName }).ToListAsync();
            vm.ActorNames = actors.ToDictionary(u => u.Id, u =>
                !string.IsNullOrWhiteSpace((u.FirstName + " " + u.LastName).Trim())
                    ? (u.FirstName + " " + u.LastName).Trim()
                    : u.DisplayName ?? "Потребител без име");
            if (await CanAsync("Orders.ChangeStatus"))
            {
                vm.CanOverridePayment = await CanAsync("Payments.Override");
                foreach (var target in new[] { OrderStatus.Confirmed, OrderStatus.Shipped, OrderStatus.Delivered })
                {
                    var notice = await StatusPaymentNoticeAsync(order, target, vm.CanOverridePayment);
                    if (notice != null) vm.PaymentNotices[target] = notice;
                }
            }
            return View(vm);
        }

        private async Task<OrderStatusPaymentNotice?> StatusPaymentNoticeAsync(Order order, OrderStatus target, bool canOverride)
        {
            if (!Algara.Web.Services.Checkout.OrderLifecycleService.Allows(order.Status, target)) return null;
            var ct = HttpContext.RequestAborted;
            var partner = await PaymentRules.PartnerAsync(_shopDb, order, ct);
            // Calculate missing legacy terms on a detached preview; viewing an order must not freeze them.
            var preview = new Order
            {
                Status = order.Status, TotalAmount = order.TotalAmount, DepositPercent = order.DepositPercent,
                DepositRequired = order.DepositRequired, DepositRecheckRequired = order.DepositRecheckRequired,
                DeliverySnapshot = order.DeliverySnapshot, OrderItems = order.OrderItems
            };
            if (preview.DepositPercent == null) await PaymentRules.InitializeAsync(_shopDb, preview, ct);
            var paid = await _shopDb.OrderPayments.Where(p => p.OrderN == order.N).SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;
            var exempt = target == OrderStatus.Confirmed ? partner?.DepositExempt ?? false : order.DepositExempt ?? partner?.DepositExempt ?? false;
            var days = target == OrderStatus.Confirmed ? partner?.DeferredPaymentDays ?? 0 : order.DeferredPaymentDays ?? partner?.DeferredPaymentDays ?? 0;
            return OrderStatusPaymentNotice.Create(preview, target, paid, exempt, days, canOverride);
        }

        [HttpPost("orders/{n}/status")]
        [ValidateAntiForgeryToken]
        [RequirePermission("Orders.View", "Orders.ChangeStatus")]
        public async Task<IActionResult> OrderUpdateStatus(int n, OrderStatus status, string? version, string? waybill, string? paymentException, DateOnly? deliveredOn, [FromServices] Algara.Web.Services.Checkout.OrderLifecycleService lifecycle)
        {
            var current=await _shopDb.Orders.AsNoTracking().Include(o=>o.OrderItems).SingleOrDefaultAsync(o=>o.N==n);
            if(current==null)return NotFound();
            var today=Algara.Web.Services.Payments.PaymentRules.Today(HttpContext.RequestServices.GetRequiredService<TimeProvider>());
            if(status==OrderStatus.Delivered && (!deliveredOn.HasValue || deliveredOn>today || deliveredOn<DateOnly.FromDateTime(current.CreatedAt)))
                ModelState.AddModelError("deliveredOn","Посочете действителна дата между създаването на поръчката и днес.");
            if(status is OrderStatus.Confirmed or OrderStatus.Shipped or OrderStatus.Delivered) {
                var canOverride = await CanAsync("Payments.Override");
                var notice = await StatusPaymentNoticeAsync(current, status, canOverride);
                if (notice != null && (!canOverride || string.IsNullOrWhiteSpace(paymentException) || paymentException.Length > 1000))
                    ModelState.AddModelError("paymentException", notice.Message + (paymentException?.Length > 1000 ? " Въведената причина е по-дълга от 1000 знака." : ""));
            }
            if (!ModelState.IsValid || !await lifecycle.ChangeAsync(n, status, version, User, HttpContext.RequestAborted, waybill, paymentException, deliveredOn))
            {
                if (ModelState.IsValid)
                    ModelState.AddModelError("status", "Промяната не е записана. Проверете плащанията, датата, наличностите и актуалността на поръчката.");
                ViewData["PostedPaymentException"]=paymentException;
                ViewData["PostedDeliveredOn"]=deliveredOn?.ToString("yyyy-MM-dd");
                ViewData["PostedOrderVersion"]=version;
                ViewData["PostedOrderStatus"]=status;
                _shopDb.ChangeTracker.Clear();
                var result=await OrderDetail(n,_shopDb);
                if(result is ViewResult view) view.ViewName="OrderDetail";
                return result;
            }
            TempData["Success"] = "Статусът на поръчката е обновен.";
            return RedirectToAction(nameof(OrderDetail), new { n });
        }

        // ═══════════════════════════════════════════════════════════
        //  USERS
        // ═══════════════════════════════════════════════════════════

        [HttpGet("users")]
        [RequirePermission("Users.View")]
        public async Task<IActionResult> Users(string? search = null, bool? active = null, int page = 1)
        {
            search = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
            if (search?.Length > 200) search = search[..200];
            var query = _identityDb.Users.AsNoTracking();
            if (active.HasValue) query = query.Where(u => u.IsActive == active.Value);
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
                    SecurityStamp = canAssignRoles ? u.SecurityStamp : null
                }).ToListAsync(ct);
            var userNumbers = users.Select(u => u.N).ToArray();
            var roleRows = await _identityDb.UserRoles.AsNoTracking().Where(r => userNumbers.Contains(r.UserN))
                .Select(r => new { r.UserN, r.Role.Name }).ToListAsync(ct);
            var roles = roleRows.ToLookup(r => r.UserN, r => r.Name);
            ViewBag.AllRoles = canAssignRoles
                ? (await _identityDb.Roles.AsNoTracking().Where(r => StaffRoles.All.Contains(r.Name) || r.Name == "User")
                    .OrderBy(r => r.Name).Select(r => r.Name).ToListAsync(ct))
                    .Select(name => new SelectListItem(AdminAccessFormViewModel.RoleLabel(name), name)).ToList()
                : new List<SelectListItem>();
            return View(new AdminUserListViewModel
            {
                Rows = users.Select(u => new AdminUserRowViewModel { User = u, Roles = roles[u.N].OrderBy(r => r).ToList() }).ToList(),
                Search = search, Active = active, Page = page, TotalPages = totalPages, Total = total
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
            var vm = new AdminPromotionFormViewModel
            {
                ProductRows = await LoadProductRowsAsync(
                    existing: new Dictionary<int, ProductPromotion>(),
                    startDate: DateTime.Today,
                    endDate:   DateTime.Today.AddDays(7),
                    excludePromotionN: null),
            };
            return View(vm);
        }

        [HttpPost("promotions/create")]
        [ValidateAntiForgeryToken]
        [RequirePermission("Promotions.View", "Promotions.Create")]
        public async Task<IActionResult> PromotionCreate(AdminPromotionFormViewModel vm)
        {
            if (!vm.IsActive && !await CanAsync("Promotions.Deactivate")) return Forbid();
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
            _shopDb.Promotions.Add(promotion);
            await _shopDb.SaveChangesAsync();

            foreach (var row in vm.ProductRows.Where(r => r.Included))
            {
                _shopDb.ProductPromotions.Add(new ProductPromotion
                {
                    ProductN        = row.ProductN,
                    PromotionN      = promotion.N,
                    OriginalPrice   = row.OriginalPrice,
                    PromoPrice      = row.PromoPrice,
                    DiscountPercent = row.DiscountPercent,
                    Note            = string.IsNullOrWhiteSpace(row.Note) ? null : row.Note.Trim(),
                });
            }
            await _shopDb.SaveChangesAsync();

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
            return View(vm);
        }

        [HttpPost("promotions/edit/{n}")]
        [ValidateAntiForgeryToken]
        [RequirePermission("Promotions.View", "Promotions.Edit")]
        public async Task<IActionResult> PromotionEdit(AdminPromotionFormViewModel vm)
        {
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

            TempData["Success"] = $"Промоцията \"{promotion.Name}\" е обновена успешно.";
            return RedirectToAction(nameof(Promotions));
        }

        [HttpPost("promotions/toggle/{n}")]
        [ValidateAntiForgeryToken]
        [RequirePermission("Promotions.View", "Promotions.Deactivate")]
        public async Task<IActionResult> PromotionToggle(int n)
        {
            var promotion = await _shopDb.Promotions.FindAsync(n);
            if (promotion == null) return NotFound();

            promotion.IsActive = !promotion.IsActive;
            await _shopDb.SaveChangesAsync();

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
            await _promotionRepo.DeleteAsync(n);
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
                if (!products.TryGetValue(row.ProductN, out var product) || !product.IsActive)
                {
                    if (row.Included)
                        ModelState.AddModelError($"ProductRows[{i}].Included", "Избраният продукт вече не е активен или не съществува.");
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

        /// <summary>
        /// Строи списъка с редове от ВСИЧКИ активни продукти — markирайки вече включените в текущата
        /// промоция (existing) и показвайки warning за продукти, попадащи в друга припокриваща промоция.
        /// </summary>
        private async Task<List<AdminPromotionProductRowViewModel>> LoadProductRowsAsync(
            IDictionary<int, ProductPromotion> existing,
            DateTime startDate,
            DateTime endDate,
            int? excludePromotionN)
        {
            var products = await _shopDb.Products
                .Where(p => p.IsActive)
                .OrderBy(p => p.Name)
                .ToListAsync();

            var overlaps = (await GetOverlappingPromotionsAsync(
                products.Select(p => p.N), startDate, endDate, excludePromotionN))
                .ToDictionary(x => x.ProductN, x => x.PromotionName);

            return products.Select(p =>
            {
                var row = new AdminPromotionProductRowViewModel
                {
                    ProductN     = p.N,
                    ProductName  = p.Name,
                    ImageUrl     = p.ImageUrl,
                    CurrentPrice = p.Price,
                };

                if (existing.TryGetValue(p.N, out var pp))
                {
                    row.Included        = true;
                    row.OriginalPrice   = pp.OriginalPrice;
                    row.PromoPrice      = pp.PromoPrice;
                    row.DiscountPercent = pp.DiscountPercent;
                    row.Note            = pp.Note;
                }
                else
                {
                    row.OriginalPrice = p.Price;
                    row.PromoPrice = p.Price;
                }

                if (overlaps.TryGetValue(p.N, out var otherName))
                    row.OverlappingPromotionName = otherName;

                return row;
            }).ToList();
        }

        /// <summary>
        /// След неуспешен POST — попълва в ProductRows прозводните полета (ProductName, ImageUrl,
        /// CurrentPrice, OverlappingPromotionName), които не се пост-ват обратно от формата.
        /// </summary>
        private async Task RehydrateProductRowsAsync(
            AdminPromotionFormViewModel vm,
            IDictionary<int, ProductPromotion> existingMap,
            int? excludePromotionN)
        {
            var products = await _shopDb.Products
                .Where(p => p.IsActive)
                .OrderBy(p => p.Name)
                .ToListAsync();

            var postedByN = vm.ProductRows.GroupBy(r => r.ProductN).ToDictionary(g => g.Key, g => g.First());

            var overlaps = (await GetOverlappingPromotionsAsync(
                products.Select(p => p.N), vm.StartDate, vm.EndDate, excludePromotionN))
                .ToDictionary(x => x.ProductN, x => x.PromotionName);

            var rebuilt = new List<AdminPromotionProductRowViewModel>(products.Count);
            foreach (var p in products)
            {
                AdminPromotionProductRowViewModel row;
                if (postedByN.TryGetValue(p.N, out var posted))
                {
                    row = posted;
                }
                else
                {
                    row = new AdminPromotionProductRowViewModel
                    {
                        ProductN      = p.N,
                        OriginalPrice = existingMap.TryGetValue(p.N, out var saved) ? saved.OriginalPrice : p.Price,
                        PromoPrice    = existingMap.TryGetValue(p.N, out saved) ? saved.PromoPrice : p.Price,
                        DiscountPercent = existingMap.TryGetValue(p.N, out saved) ? saved.DiscountPercent : 0m,
                    };
                }

                row.ProductName  = p.Name;
                row.ImageUrl     = p.ImageUrl;
                row.CurrentPrice = p.Price;

                if (overlaps.TryGetValue(p.N, out var otherName))
                    row.OverlappingPromotionName = otherName;

                rebuilt.Add(row);
            }
            vm.ProductRows = rebuilt;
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
