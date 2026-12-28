using Algara.Data.Models;

namespace Algara.Web.ViewModels.Admin
{
    public sealed class AdminProductRow
    {
        public int N { get; set; }
        public required string Sku { get; set; }
        public required string Name { get; set; }
        public string? CategoryName { get; set; }
        public List<string> SubCategories { get; set; } = [];
        public bool IsActive { get; set; }
        public bool IsStaffOnly { get; set; }
        public bool IsService { get; set; }
        public bool IsFeatured { get; set; }
        public decimal Price { get; set; }
        public string? ImageUrl { get; set; }
        public int VariantCount { get; set; }
        public long? Units { get; set; }
        public long? Physical { get; set; }
        public long? Reserved { get; set; }
    }

    public class AdminProductListViewModel
    {
        public IList<AdminProductRow> Products     { get; set; } = [];
        public bool WarehouseActive { get; set; }
        public int                  CurrentPage    { get; set; }
        public int                  TotalCount     { get; set; }
        public string?              Search         { get; set; }
        public string?              Status         { get; set; }
        public string?              PriceFrom      { get; set; }
        public string?              PriceTo        { get; set; }
        public int                  TotalPages     { get; set; }
        public int                  PageSize       { get; set; } = 20;
        public string               Sort           { get; set; } = "name_asc";
        public string               CategoryFilter { get; set; } = "";
        public IList<Category>      AllCategories  { get; set; } = [];

        public static bool TryPriceRange(string? lower, string? upper, out decimal? from, out decimal? to)
        {
            static bool Parse(string? input, out decimal? result)
            {
                result = null;
                if (string.IsNullOrWhiteSpace(input)) return true;
                var price = input.Trim().Replace(',', '.');
                if (price.Contains('.') && price.Length - price.IndexOf('.') > 3) return false;
                if (!decimal.TryParse(price, System.Globalization.NumberStyles.AllowDecimalPoint,
                    System.Globalization.CultureInfo.InvariantCulture, out var value) || value > 9999999999999999.99m)
                    return false;
                result = value;
                return true;
            }

            var validFrom = Parse(lower, out from);
            var validTo = Parse(upper, out to);
            return validFrom && validTo && !(from > to);
        }
    }
}
