using System.Diagnostics;
using Algara.Data.Repositories;
using Algara.Identity.Data;
using Algara.Identity.Models;
using Algara.Web.Services.Shipping;
using Microsoft.EntityFrameworkCore;
using Algara.Web.Helpers;
using Algara.Web.Services.Email;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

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

        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> Terms([FromServices] IdentityDbContext identity, CancellationToken ct)
        {
            var tariff = await identity.Set<ReturnTransportTariff>().AsNoTracking()
                .OrderByDescending(t => t.Id).FirstOrDefaultAsync(ct);
            return View(ReturnTransportZones.Terms25(tariff));
        }

        public IActionResult Delivery()
        {
            return View();
        }

        [Route("Home/HttpError/{code:int}")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult HttpError([FromRoute] int code)
        {
            if (code is < 400 or > 599)
                code = StatusCodes.Status404NotFound;

            Response.StatusCode = code;
            return View("Error", new ErrorViewModel(code));
        }

        public IActionResult About()
        {
            return View();
        }

        public IActionResult Contact()
        {
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("StoreContact")]
        [RequestSizeLimit(32768)]
        public async Task<IActionResult> SendMessage([FromForm] StoreContactMessage form,
            [FromServices] StoreContactService service, CancellationToken ct)
        {
            if (!ModelState.IsValid || !await service.QueueAsync(form, ct))
                return BadRequest(new { queued = false });

            return Accepted(new { queued = true });
        }

        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public IActionResult Error()
        {
            Response.StatusCode = StatusCodes.Status500InternalServerError;
            return View(new ErrorViewModel(Response.StatusCode, Activity.Current?.Id ?? HttpContext.TraceIdentifier));
        }
    }
}
