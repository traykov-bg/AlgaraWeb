using System.Globalization;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.Http;

namespace Algara.Web.Helpers;

public static class CatalogQueryString
{
    public static string ForPage(CatalogViewModel model, int page)
        => Build(model, page, model.ActiveSubSlug);

    // A null selection means all subcategories, independently of the active filter.
    public static string ForSubcategory(CatalogViewModel model, string? subcategory)
        => Build(model, 1, subcategory);

    public static string ForFilters(CatalogViewModel model, string? clear = null, bool? list = null)
        => Build(model, list.HasValue && clear == null ? model.Page : 1,
            clear is "category" or "all" ? null : model.ActiveSubSlug, clear, list);

    private static string Build(CatalogViewModel model, int page, string? subcategory,
        string? clear = null, bool? list = null)
    {
        var values = new List<KeyValuePair<string, string?>>();

        void Add(string key, string? value)
        {
            if (!string.IsNullOrEmpty(value))
                values.Add(new(key, value));
        }

        Add("sub", subcategory);
        if (clear is not ("all" or "query")) Add("q", model.SearchQuery);
        if (model.Sort != "newest") Add("sort", model.Sort);
        if (model.PageSize != 20) Add("pageSize", model.PageSize.ToString(CultureInfo.InvariantCulture));
        if (clear is not ("all" or "price"))
        {
            Add("minPrice", model.MinPrice?.ToString(CultureInfo.InvariantCulture));
            Add("maxPrice", model.MaxPrice?.ToString(CultureInfo.InvariantCulture));
        }
        if (model.InStock && clear is not ("all" or "stock")) Add("inStock", "true");
        if (model.OnSale && clear is not ("all" or "sale")) Add("onSale", "true");
        if (list ?? model.IsList) Add("view", "list");

        // An empty href would retain the current query instead of returning to page 1.
        Add("page", Math.Max(1, page).ToString(CultureInfo.InvariantCulture));
        return QueryString.Create(values).ToString();
    }
}
