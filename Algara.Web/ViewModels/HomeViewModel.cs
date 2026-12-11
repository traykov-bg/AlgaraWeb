using Algara.Data.Models;
using Algara.Data.Repositories;

namespace Algara.Web.ViewModels
{
    public class HomeViewModel
    {
        public IReadOnlyList<HomeCategory> Categories { get; init; } = [];
        public IReadOnlyList<Product> FeaturedProducts { get; init; } = [];
        public IReadOnlyList<HeroSlide> HeroSlides { get; init; } = [];
        public string? CustomImageUrl { get; init; }
    }
}
