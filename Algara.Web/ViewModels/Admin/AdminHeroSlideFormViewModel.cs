using System.ComponentModel.DataAnnotations;

namespace Algara.Web.ViewModels.Admin;

public class AdminHeroSlideFormViewModel : IValidatableObject
{
    public int N { get; set; }

    [MaxLength(2048)]
    [Display(Name = "URL на изображение")]
    public string? ImageUrl { get; set; }
    public IFormFile? ImageFile { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (ImageFile == null && StorefrontLink.Resolve(ImageUrl, PathString.Empty) == null)
            yield return new ValidationResult("Изберете снимка или въведете валиден адрес.", [nameof(ImageUrl)]);
        if (StorefrontLink.Resolve(ButtonUrl, PathString.Empty) == null)
            yield return new ValidationResult("Въведете адрес от сайта или валидна уеб връзка.", [nameof(ButtonUrl)]);
    }

    [MaxLength(200)]
    [Display(Name = "Малък текст (eyebrow)")]
    public string? EyebrowText { get; set; }

    [Required(ErrorMessage = "Заглавието е задължително")]
    [MaxLength(300)]
    [Display(Name = "Заглавие")]
    public string Title { get; set; } = string.Empty;

    [MaxLength(500)]
    [Display(Name = "Подзаглавие")]
    public string? Subtitle { get; set; }

    [Required(ErrorMessage = "Текстът на бутона е задължителен")]
    [MaxLength(100)]
    [Display(Name = "Текст на бутон")]
    public string ButtonText { get; set; } = "Разгледай каталога";

    [Required(ErrorMessage = "URL при кликане е задължителен")]
    [MaxLength(2048)]
    [Display(Name = "URL при кликане на слайда")]
    public string ButtonUrl { get; set; } = "/Product";

    [Display(Name = "Поредност (по-малко = по-напред)")]
    public int DisplayOrder { get; set; } = 0;

    [Display(Name = "Активен")]
    public bool IsActive { get; set; } = true;
}
