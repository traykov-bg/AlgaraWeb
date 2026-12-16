using System.ComponentModel.DataAnnotations;

namespace Algara.Web.ViewModels.Admin
{
    public sealed class AdminCategoryRow
    {
        public int N { get; set; }
        public required string Name { get; set; }
        public string? ImageUrl { get; set; }
        public string? Description { get; set; }
        public bool IsActive { get; set; }
        public bool IsFeatured { get; set; }
        public int ProductCount { get; set; }
        public List<string> SubCategories { get; set; } = [];
    }

    public class AdminCategoryFormViewModel
    {
        public int N { get; set; }

        [Required(ErrorMessage = "Името е задължително")]
        [MaxLength(200)]
        [Display(Name = "Наименование")]
        public string Name { get; set; } = string.Empty;

        [MaxLength(200)]
        [RegularExpression(@"^[a-z0-9]+(-[a-z0-9]+)*$",
            ErrorMessage = "Slug-ът трябва да съдържа само малки букви, цифри и тирета")]
        [Display(Name = "URL Slug")]
        public string? Slug { get; set; }

        [Microsoft.AspNetCore.Mvc.ModelBinding.BindNever]
        public string? ImageUrl { get; set; }
        public IFormFile? ImageFile { get; set; }
        public bool RemoveImage { get; set; }

        [Display(Name = "Описание")]
        public string? Description { get; set; }

        [Display(Name = "Препоръчана")]
        public bool IsFeatured { get; set; }

        [Display(Name = "Активна")]
        public bool IsActive { get; set; } = true;

        public List<AdminSubCategoryViewModel> SubCategories { get; set; } = new();
    }

    public class AdminSubCategoryViewModel
    {
        public int N { get; set; }
        public string? Name { get; set; }
        public string? Slug { get; set; }
        public bool Remove { get; set; }
    }
}
