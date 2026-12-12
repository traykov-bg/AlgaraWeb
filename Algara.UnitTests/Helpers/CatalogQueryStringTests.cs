using Algara.UnitTests.Models;
using Algara.Web.Helpers;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.WebUtilities;

namespace Algara.UnitTests.Helpers;

public class CatalogQueryStringTests
{
    [Theory]
    [InlineData("/store/Product?q=123&inStock=true&page=2", null)]
    [InlineData("/store/kategorii/soft?sub=chairs&view=list&sort=price_asc&page=2", "chairs")]
    [InlineData("/store/kategorii/soft", null)]
    public void Detail_returns_to_the_public_source_with_filters(string from, string? sub)
    {
        var result = CatalogQueryString.ResolveOrigin(from, "/store/Product", "/store/kategorii/soft");
        Assert.Equal(from, result.Href);
        Assert.Equal(sub, result.Subcategory);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://example.org/store/Product")]
    [InlineData("//example.org/store/Product")]
    [InlineData("/store/Product/Detail?n=7")]
    [InlineData("/store/kategorii/other?sub=chairs")]
    [InlineData("/store/Product#other")]
    [InlineData("/store/Product?x=1\r\n")]
    public void Detail_ignores_sources_outside_the_public_catalogue(string? from)
    {
        var result = CatalogQueryString.ResolveOrigin(from, "/store/Product", "/store/kategorii/soft");
        Assert.Equal("/store/Product", result.Href);
        Assert.Null(result.Subcategory);
    }

    [Fact]
    public void All_subcategories_clears_selection_and_resets_page_while_preserving_filters()
    {
        var model = FilteredCatalog();

        var query = QueryHelpers.ParseQuery(CatalogQueryString.ForSubcategory(model, null));

        Assert.False(query.ContainsKey("sub"));
        Assert.Equal("1", query["page"].ToString());
        Assert.Equal(model.SearchQuery, query["q"].ToString());
        Assert.Equal(model.Sort, query["sort"].ToString());
        Assert.Equal("40", query["pageSize"].ToString());
        Assert.Equal("100.25", query["minPrice"].ToString());
        Assert.Equal("999.99", query["maxPrice"].ToString());
    }

    [Fact]
    public void Changing_subcategory_replaces_selection_and_resets_page()
    {
        var query = QueryHelpers.ParseQuery(CatalogQueryString.ForSubcategory(FilteredCatalog(), "stolove"));

        Assert.Equal("stolove", query["sub"].ToString());
        Assert.Equal("1", query["page"].ToString());
    }

    [Fact]
    public void Pagination_preserves_subcategory_and_filters()
    {
        var model = FilteredCatalog();

        var query = QueryHelpers.ParseQuery(CatalogQueryString.ForPage(model, 3));

        Assert.Equal(model.ActiveSubSlug, query["sub"].ToString());
        Assert.Equal(model.SearchQuery, query["q"].ToString());
        Assert.Equal(model.Sort, query["sort"].ToString());
        Assert.Equal("40", query["pageSize"].ToString());
        Assert.Equal("100.25", query["minPrice"].ToString());
        Assert.Equal("999.99", query["maxPrice"].ToString());
        Assert.Equal("3", query["page"].ToString());
        Assert.Equal("true", query["inStock"].ToString());
        Assert.Equal("true", query["onSale"].ToString());
        Assert.Equal("list", query["view"].ToString());
    }

    [Theory]
    [InlineData("category", "sub")]
    [InlineData("price", "minPrice,maxPrice")]
    [InlineData("stock", "inStock")]
    [InlineData("sale", "onSale")]
    [InlineData("query", "q")]
    [InlineData("all", "q,sub,minPrice,maxPrice,inStock,onSale")]
    public void Removing_filters_only_clears_the_selected_values_and_resets_the_page(string clear, string removed)
    {
        var model = FilteredCatalog();
        var query = QueryHelpers.ParseQuery(CatalogQueryString.ForFilters(model, clear));
        var previous = QueryHelpers.ParseQuery(CatalogQueryString.ForPage(model, 1));

        foreach (var key in removed.Split(',')) Assert.True(previous.Remove(key));
        Assert.Equal(previous.OrderBy(pair => pair.Key), query.OrderBy(pair => pair.Key));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Switching_view_keeps_current_page_and_filters(bool list)
    {
        var model = FilteredCatalog();
        var query = QueryHelpers.ParseQuery(CatalogQueryString.ForFilters(model, list: list));

        Assert.Equal("5", query["page"].ToString());
        Assert.Equal(model.ActiveSubSlug, query["sub"].ToString());
        Assert.Equal(model.SearchQuery, query["q"].ToString());
        Assert.Equal(list, query.ContainsKey("view"));
    }

    [Theory]
    [InlineData("bg-BG")]
    [InlineData("en-US")]
    public void Price_filters_keep_cents_independently_of_display_culture(string culture)
    {
        using var scope = new CultureScope(culture);

        var query = QueryHelpers.ParseQuery(CatalogQueryString.ForPage(FilteredCatalog(), 2));

        Assert.Equal("100.25", query["minPrice"].ToString());
        Assert.Equal("999.99", query["maxPrice"].ToString());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public void First_page_with_default_filters_has_an_explicit_query(int page)
    {
        var model = new CatalogViewModel { Page = 2 };

        Assert.Equal("?page=1", CatalogQueryString.ForPage(model, page));
    }

    private static CatalogViewModel FilteredCatalog() => new()
    {
        ActiveSubSlug = "divani",
        SearchQuery = "диван & маса+стол",
        Sort = "price_asc",
        Page = 5,
        PageSize = 40,
        MinPrice = 100.25m,
        MaxPrice = 999.99m,
        InStock = true,
        OnSale = true,
        IsList = true
    };
}
