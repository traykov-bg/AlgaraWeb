using Algara.Web.ViewModels;
using Microsoft.AspNetCore.Http;

namespace Algara.UnitTests.Models;

public class StorefrontLinkTests
{
    [Theory]
    [InlineData("~/uploads/chair.jpg", "/shop/uploads/chair.jpg")]
    [InlineData("uploads/chair.jpg", "/shop/uploads/chair.jpg")]
    [InlineData("/Product/Detail?n=7", "/shop/Product/Detail?n=7")]
    [InlineData("/shop/Product", "/shop/Product")]
    [InlineData("/shopping", "/shop/shopping")]
    [InlineData(" https://example.com/product/1 ", "https://example.com/product/1")]
    [InlineData("http://example.com/room", "http://example.com/room")]
    public void Resolve_KeepsSitePathsUnderApplicationBaseAndAllowsPublicLinks(string value, string expected)
        => Assert.Equal(expected, StorefrontLink.Resolve(value, new PathString("/shop")));

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,test")]
    [InlineData("https://user@example.com/")]
    [InlineData("//example.com/")]
    [InlineData("~//example.com")]
    [InlineData("/\\example.com")]
    [InlineData("java\nscript:alert(1)")]
    public void Resolve_RejectsUnsafeOrMissingLinks(string? value)
        => Assert.Null(StorefrontLink.Resolve(value, PathString.Empty));

    [Theory]
    [InlineData("/Product/Detail?n=42", 42)]
    [InlineData("/product/detail/?a=x&N=7#photos", 7)]
    [InlineData("/Product/Detail?n=42&n=51", null)]
    [InlineData("/Product/Detail?n=-1", null)]
    [InlineData("/Product/Detail?n=wrong", null)]
    [InlineData("/Other?n=42", null)]
    [InlineData("https://example.com/Product/Detail?n=42", null)]
    public void ProductNumber_OnlyMatchesLocalProductDetailRoute(string href, int? number)
        => Assert.Equal(number, StorefrontLink.ProductNumber(href, "/Product/Detail"));
}
