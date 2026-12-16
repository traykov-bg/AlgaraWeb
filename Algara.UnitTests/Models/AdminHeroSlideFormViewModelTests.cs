using System.ComponentModel.DataAnnotations;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Http;

namespace Algara.UnitTests.Models;

public sealed class AdminHeroSlideFormViewModelTests
{
    [Theory]
    [InlineData("/images/sofa.webp", "/Product", true)]
    [InlineData("https://example.com/image.jpg", "/kategorii/kanapeta", true)]
    [InlineData(null, "/Product", false)]
    [InlineData("//bad.example/sofa.jpg", "/Product", false)]
    [InlineData("/image.jpg", "javascript:void(0)", false)]
    public void Editor_RequiresUsableImageAndTarget(string? url, string target, bool valid)
    {
        var form = new AdminHeroSlideFormViewModel { Title = "Колекция", ImageUrl = url, ButtonUrl = target };
        Assert.Equal(valid, Validator.TryValidateObject(form, new ValidationContext(form), [], true));
    }

    [Fact]
    public void Editor_AcceptsLocalFileInsteadOfSavedAddressBeforeImageValidation()
    {
        using var data = new MemoryStream([1]);
        var form = new AdminHeroSlideFormViewModel
        {
            Title = "Колекция", ImageFile = new FormFile(data, 0, 1, "ImageFile", "sofa.webp")
        };
        Assert.True(Validator.TryValidateObject(form, new ValidationContext(form), [], true));
    }
}
