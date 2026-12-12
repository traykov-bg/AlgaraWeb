using System.Diagnostics;
using Algara.Data.Repositories;
using Algara.Web.Helpers;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.Mvc;

namespace Algara.Web.Controllers
{
    public class HomeController : Controller
    {
        private readonly ILogger<HomeController> _logger;
        private readonly IProductRepository _productRepository;
        private readonly ICategoryRepository _categoryRepository;
        private readonly IHeroSlideRepository _heroSlideRepository;

        public HomeController(
            ILogger<HomeController> logger,
            IProductRepository productRepository,
            ICategoryRepository categoryRepository,
            IHeroSlideRepository heroSlideRepository)
        {
            _logger = logger;
            _productRepository = productRepository;
            _categoryRepository = categoryRepository;
            _heroSlideRepository = heroSlideRepository;
        }

        public async Task<IActionResult> Index()
        {
            _logger.LogInformation("Index page accessed.");
            var model = new HomeViewModel
            {
                Categories       = await _categoryRepository.GetForHomeAsync(),
                FeaturedProducts = (await _productRepository.GetFeaturedAsync()).OrderBy(CatalogAvailability.Rank).ToArray(),
                HeroSlides       = (await _heroSlideRepository.GetActiveOrderedAsync()).ToArray(),
                CustomImageUrl   = await _productRepository.GetPublicFabricImageAsync(),
            };
            return View(model);
        }

        public IActionResult Privacy()
        {
            return View();
        }

        public IActionResult Terms()
        {
            return View();
        }

        public IActionResult Delivery()
        {
            return View();
        }

        [Route("Home/HttpError/{code:int}")]
        public IActionResult HttpError([FromRoute] int code)
        {
            Response.StatusCode = code;
            return View(code);
        }

        public IActionResult About()
        {
            return View();
        }

        public IActionResult Contact()
        {
            return View();
        }

        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public IActionResult Error()
        {
            return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
        }
    }
}
