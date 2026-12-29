using Algara.Data.Models;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Algara.Web.ViewModels.Admin
{
    public class AdminProductFormViewModel : IValidatableObject
    {
        public int N { get; set; }

        [Display(Name = "Услуга (само за администрацията)")]
        public bool IsService { get; set; }

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            if (!IsService && Price < 0.01m)
                yield return new ValidationResult("Цената на стока трябва да е поне 0,01 евро.", [nameof(Price)]);
            if (decimal.Round(Price, 2) != Price)
                yield return new ValidationResult("Цената допуска най-много два десетични знака.", [nameof(Price)]);
        }

        [MaxLength(64)]
        [Display(Name = "Артикулен код")]
        public string? Sku { get; set; }

        [Required(ErrorMessage = "Името е задължително")]
        [MaxLength(300)]
        [Display(Name = "Наименование")]
        public string Name { get; set; } = string.Empty;

        [Display(Name = "Описание")]
        public string? Description { get; set; }

        [MaxLength(4000)]
        [Display(Name = "Материали")]
        public string? Materials { get; set; }

        [MaxLength(300)]
        [Display(Name = "Наименование на английски")]
        public string? EnglishName { get; set; }

        [Display(Name = "Описание на английски")]
        public string? EnglishDescription { get; set; }

        [MaxLength(4000)]
        [Display(Name = "Материали на английски")]
        public string? EnglishMaterials { get; set; }

        [Range(typeof(decimal), "0.01", "100000", ParseLimitsInInvariantCulture = true, ConvertValueInInvariantCulture = true, ErrorMessage = "Въведете размер между 0,01 и 100 000 см.")]
        [Display(Name = "Ширина (см)")]
        public decimal? WidthCm { get; set; }

        [Range(typeof(decimal), "0.01", "100000", ParseLimitsInInvariantCulture = true, ConvertValueInInvariantCulture = true, ErrorMessage = "Въведете размер между 0,01 и 100 000 см.")]
        [Display(Name = "Височина (см)")]
        public decimal? HeightCm { get; set; }

        [Range(typeof(decimal), "0.01", "100000", ParseLimitsInInvariantCulture = true, ConvertValueInInvariantCulture = true, ErrorMessage = "Въведете размер между 0,01 и 100 000 см.")]
        [Display(Name = "Дълбочина (см)")]
        public decimal? DepthCm { get; set; }

        [Display(Name = "Позволява куриер")]
        public bool AllowsCourier { get; set; }

        [Display(Name = "Потвърждавам, че размерите от каталога са размерите на опакования колет")]
        public bool UseCatalogDimensionsForShipping { get; set; }

        public List<AdminProductShippingParcelViewModel> ShippingParcels { get; set; } = [];

        [Required(ErrorMessage = "Цената е задължителна")]
        [Range(typeof(decimal), "0", "9999999", ParseLimitsInInvariantCulture = true, ConvertValueInInvariantCulture = true, ErrorMessage = "Невалидна цена")]
        [Display(Name = "Цена (€)")]
        public decimal Price { get; set; }

        public string? RowVersion { get; set; }

        [Display(Name = "Начин на поръчване")]
        [EnumDataType(typeof(ProductOrderMode), ErrorMessage = "Изберете валиден начин на поръчване.")]
        public ProductOrderMode OrderMode { get; set; } = ProductOrderMode.StockOnly;

        [Display(Name = "Срок за изработка на този модел в работни дни")]
        [Range(1, 180, ErrorMessage = "Въведете от 1 до 180 работни дни или оставете полето празно.")]
        public int? ManufacturingDays { get; set; }

        public ProductOptionKind OptionKind { get; set; }
        [Range(0, 1_000_000)]
        public int? StockQuantity { get; set; }
        [BindNever]
        public bool WarehouseActive { get; set; }
        [BindNever]
        public bool CanOpenInventory { get; set; }
        [BindNever]
        public ProductStockDisplay? WarehouseStock { get; set; }
        public List<AdminProductVariantViewModel> Variants { get; set; } = [];
        public List<AdminProductFabricSurchargeViewModel> FabricSurcharges { get; set; } = [];
        [BindNever]
        public List<CatalogColor> AvailableColors { get; set; } = [];
        [BindNever]
        public List<Fabric> AvailableFabrics { get; set; } = [];

        public string? GalleryDraftId { get; set; }
        public List<AdminProductImageViewModel> Images { get; set; } = [];

        [Display(Name = "По поръчка")]
        public bool IsCustomizable { get; set; }

        [Display(Name = "Препоръчан")]
        public bool IsFeatured { get; set; }

        [Display(Name = "Активен")]
        public bool IsStaffOnly { get; set; }
        public bool IsActive { get; set; } = true;

        [Display(Name = "Категория")]
        public int? CategoryN { get; set; }

        // Попълва се от контролера за dropdown-а
        public IEnumerable<Category> Categories { get; set; } = [];

        // Под-категории
        public List<int> SelectedSubCategoryNs { get; set; } = new();
        public List<SubCategory> AvailableSubCategories { get; set; } = new();
    }

    public class AdminProductShippingParcelViewModel
    {
        [Required(ErrorMessage = "Въведете теглото с опаковката.")]
        [Range(typeof(decimal), "0.001", "100000", ParseLimitsInInvariantCulture = true, ConvertValueInInvariantCulture = true)]
        public decimal? WeightKg { get; set; }
        public decimal? WidthCm { get; set; }
        public decimal? HeightCm { get; set; }
        public decimal? DepthCm { get; set; }
    }

    public class AdminProductImageViewModel
    {
        public int N { get; set; }

        [Range(0, 10000)]
        public int DisplayOrder { get; set; }
        public string? UploadId { get; set; }

        [BindNever]
        public string ImageUrl { get; set; } = string.Empty;
    }

    public sealed record ProductStockDisplay(long Free, long? Physical, long? Reserved);

    public class AdminProductVariantViewModel
    {
        public int N { get; set; }
        public int CatalogColorN { get; set; }
        [MaxLength(64)]
        public string? Sku { get; set; }
        [Range(0, 1_000_000)]
        public int? StockQuantity { get; set; }
        [BindNever]
        public ProductStockDisplay? WarehouseStock { get; set; }
        public decimal Surcharge { get; set; }
        public int? ProductImageN { get; set; }
        public string? ProductImageUploadId { get; set; }
        public bool IsDefault { get; set; }
        public bool IsActive { get; set; } = true;
    }

    public class AdminProductFabricSurchargeViewModel
    {
        public int FabricN { get; set; }
        public decimal Surcharge { get; set; }
    }
}
