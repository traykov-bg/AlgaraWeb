using System.Globalization;
using Algara.Data.Models;
using Algara.Data.Repositories;
using Algara.Web.Helpers;
using Algara.Web.Services.Inquiries;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.Mvc;

namespace Algara.Web.Controllers
{
    public class ProductController : Controller
    {
        private readonly IProductRepository  _productRepository;
        private readonly ICategoryRepository _categoryRepository;
        private readonly ILogger<ProductController> _logger;

        public ProductController(
            IProductRepository productRepository,
            ICategoryRepository categoryRepository,
            ILogger<ProductController> logger)
        {
            _productRepository  = productRepository;
            _categoryRepository = categoryRepository;
            _logger             = logger;
        }

        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public Task<IActionResult> Index(
            string? q = null, string? sort = null, int page = 1, int pageSize = 20,
            [ModelBinder(typeof(InquiryPriceBinder))] decimal? minPrice = null,
            [ModelBinder(typeof(InquiryPriceBinder))] decimal? maxPrice = null,
            bool inStock = false, bool onSale = false, string? view = null)
            => Catalog(null, null, q, sort, page, pageSize, minPrice, maxPrice, inStock, onSale, view);

        [Route("/kategorii/{slug}")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public Task<IActionResult> Category(
            string slug, string? sub = null, string? sort = null, int page = 1, int pageSize = 20,
            [ModelBinder(typeof(InquiryPriceBinder))] decimal? minPrice = null,
            [ModelBinder(typeof(InquiryPriceBinder))] decimal? maxPrice = null,
            string? q = null, bool inStock = false, bool onSale = false, string? view = null)
            => Catalog(slug, sub, q, sort, page, pageSize, minPrice, maxPrice, inStock, onSale, view);

        private async Task<IActionResult> Catalog(
            string? slug, string? sub, string? q, string? sort, int page, int pageSize,
            decimal? minPrice, decimal? maxPrice, bool inStock, bool onSale, string? view)
        {
            var categories = (await _categoryRepository.GetAllWithSubCategoriesAsync())
                .Where(c => c.IsActive)
                .OrderByDescending(c => c.IsFeatured).ThenBy(c => c.Name).ThenBy(c => c.N)
                .ToList();
            var category = categories.FirstOrDefault(c => c.Slug.Equals(slug, StringComparison.OrdinalIgnoreCase));
            if (slug != null && category == null) return NotFound();

            var subCategories = category?.SubCategories.Where(sc => sc.IsActive)
                .OrderBy(sc => sc.Name).ThenBy(sc => sc.N).ToList();
            var activeSub = subCategories?.FirstOrDefault(sc => sc.Slug.Equals(sub, StringComparison.OrdinalIgnoreCase));

            var products = await _productRepository.GetAllAsync();
            var now = DateTime.Now;
            q = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
            minPrice = NormalizePrice(minPrice);
            maxPrice = NormalizePrice(maxPrice);
            pageSize = CatalogViewModel.PageSizeOptions.Contains(pageSize) ? pageSize : CatalogViewModel.PageSizeOptions[0];
            sort = sort is "name_asc" or "name_desc" or "price_asc" or "price_desc" ? sort : "newest";

            var categoryCounts = categories.ToDictionary(c => c.N, _ => 0);
            var subParents = categories.SelectMany(c => c.SubCategories.Where(sc => sc.IsActive),
                (c, sc) => (Id: sc.N, Parent: c.N)).ToDictionary(sc => sc.Id, sc => sc.Parent);
            var subCounts = subParents.Keys.ToDictionary(n => n, _ => 0);
            var allCount = 0;
            var inStockCount = 0;
            var onSaleCount = 0;
            var ceiling = 1m;
            decimal? rangeMin = null, rangeMax = null;
            var matches = new List<CatalogItem>();

            // Compute each public price once for the slider, counts, filtering and ordering.
            // Each counter retains the other filters but replaces its own selection.
            foreach (var product in products)
            {
                if (!IsPublic(product)) continue;
                var price = product.GetCatalogPrice(now);
                ceiling = Math.Max(ceiling, price);
                if (q != null && !Matches(product, q)) continue;

                var selected = category == null || product.CategoryN == category.N &&
                    (activeSub == null || product.ProductSubCategories.Any(link => link.SubCategoryN == activeSub.N));
                if (selected)
                {
                    rangeMin = Math.Min(rangeMin ?? price, price);
                    rangeMax = Math.Max(rangeMax ?? price, price);
                }

                if (price < minPrice || price > maxPrice) continue;
                var rank = CatalogAvailability.Rank(product);
                var available = rank == 0;
                var discounted = product.GetActivePromotion(now) != null;
                if (selected && available && (!onSale || discounted)) inStockCount++;
                if (selected && discounted && (!inStock || available)) onSaleCount++;
                if ((inStock && !available) || (onSale && !discounted)) continue;

                allCount++;
                if (product.CategoryN is int categoryN && categoryCounts.ContainsKey(categoryN))
                {
                    categoryCounts[categoryN]++;
                    foreach (var link in product.ProductSubCategories)
                        if (subParents.TryGetValue(link.SubCategoryN, out var parent) && parent == categoryN)
                            subCounts[link.SubCategoryN]++;
                }
                if (selected) matches.Add(new CatalogItem(product, price, rank));
            }

            var mode = HttpContext?.Request.Headers["X-Algara-Catalog"].ToString();
            page = Math.Clamp(page, 1, Math.Max(1, (int)Math.Ceiling((double)matches.Count / pageSize)));
            var model = new CatalogViewModel
            {
                Products = mode == "filters" ? [] : ApplySort(matches, sort)
                    .Skip((page - 1) * pageSize).Take(pageSize).Select(item => item.Product).ToList(),
                PricingAt = now,
                TotalCount = matches.Count,
                Page = page,
                PageSize = pageSize,
                Sort = sort,
                MinPrice = minPrice,
                MaxPrice = maxPrice,
                RangeMin = decimal.Floor(rangeMin ?? 0m),
                RangeMax = decimal.Ceiling(rangeMax ?? 0m),
                PriceCeiling = decimal.Ceiling(ceiling),
                SearchQuery = q,
                Categories = categories,
                CategorySlug = category?.Slug,
                CategoryName = category?.Name,
                SubCategories = subCategories,
                ActiveSubSlug = activeSub?.Slug,
                InStock = inStock,
                OnSale = onSale,
                IsList = view == "list",
                AllCount = allCount,
                InStockCount = inStockCount,
                OnSaleCount = onSaleCount,
                CategoryCounts = categoryCounts,
                SubCategoryCounts = subCounts,
            };

            return mode switch
            {
                "filters" => PartialView("_CatalogFilters", model),
                "results" => PartialView("_CatalogBody", model),
                _ => category == null ? View(model) : View("Index", model)
            };
        }

        // GET /Product/Search?q=диван  (JSON — за live search dropdown)
        [HttpGet]
        public async Task<IActionResult> Search(string? q)
        {
            q = q?.Trim();
            if (string.IsNullOrEmpty(q) || q.Length < 2)
                return Json(Array.Empty<object>());

            var allProducts = await _productRepository.GetAllAsync();
            var now = DateTime.Now;
            var results = allProducts
                .Where(p => IsPublic(p) && Matches(p, q))
                .OrderBy(CatalogAvailability.Rank)
                .Take(5)
                .Select(p => new
                {
                    n        = p.N,
                    name     = p.GetName(),
                    category = p.Category is { IsActive: true } category ? category.Name : null,
                    price    = p.GetCatalogPrice(now),
                    url      = Url.Action(nameof(Detail), new { n = p.N }),
                    imageUrl = p.GetMainImageUrl(),
                }).ToList();

            return Json(results);
        }

        // GET /Product/Detail?n=123
        public async Task<IActionResult> Detail(int n, int? variant = null, int quantity = 1)
        {
            var product = await _productRepository.GetPublicDetailAsync(n);
            if (product == null || !IsPublic(product)) return NotFound();
            ViewData["SelectedVariantN"] = product.GetSelectableVariants()
                .FirstOrDefault(candidate => candidate.N == variant)?.N ?? product.GetDefaultVariant()?.N;
            ViewData["SelectedQuantity"] = quantity is >= 1 and <= 99 ? quantity : 1;
            return View(product);
        }

        private static decimal? NormalizePrice(decimal? price)
            => price.HasValue ? decimal.Round(Math.Max(0m, price.Value), 2, MidpointRounding.AwayFromZero) : null;

        private static bool IsPublic(Product product)
            => product.IsActive && !product.IsStaffOnly && !product.IsService;

        private static bool Matches(Product product, string query)
            => product.GetName().Contains(query, StringComparison.OrdinalIgnoreCase) ||
                product.Sku.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                product.GetDescription()?.Contains(query, StringComparison.OrdinalIgnoreCase) == true ||
                product.Category is { IsActive: true } category &&
                (category.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    product.ProductSubCategories.Any(link => link.SubCategory is { IsActive: true } sc &&
                        sc.CategoryN == category.N && sc.Name.Contains(query, StringComparison.OrdinalIgnoreCase)));

        private readonly record struct CatalogItem(Product Product, decimal Price, int AvailabilityRank);

        private static IEnumerable<CatalogItem> ApplySort(IEnumerable<CatalogItem> products, string sort)
        {
            var ranked = products.OrderBy(x => x.AvailabilityRank);
            var comparer = StringComparer.Create(CultureInfo.CurrentUICulture, false);
            var ordered = sort switch
            {
                "name_asc"   => ranked.ThenBy(x => x.Product.GetName(), comparer),
                "name_desc"  => ranked.ThenByDescending(x => x.Product.GetName(), comparer),
                "price_asc"  => ranked.ThenBy(x => x.Price),
                "price_desc" => ranked.ThenByDescending(x => x.Price),
                _            => ranked.ThenByDescending(x => x.Product.CreatedAt),
            };
            return ordered.ThenBy(x => x.Product.N);
        }
    }
}
