using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Controllers;
using Algara.Web.Services;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;
using System.Reflection;

namespace Algara.UnitTests.Services;

public class RetailPartnerSettingsTests
{
    [Theory]
    [InlineData(" 000001 ", "AAAAAAAAAAE=", null)]
    [InlineData("42", "AAAAAAAAAAE=", null)]
    [InlineData(null, "AAAAAAAAAAE=", "InvalidRetail")]
    [InlineData("", "AAAAAAAAAAE=", "InvalidRetail")]
    [InlineData("12.34", "AAAAAAAAAAE=", "InvalidRetail")]
    [InlineData("０１２", "AAAAAAAAAAE=", "InvalidRetail")]
    [InlineData("8900ABC", "AAAAAAAAAAE=", "InvalidRetail")]
    [InlineData("123456789012345678901234567890123", "AAAAAAAAAAE=", "InvalidRetail")]
    [InlineData("41", null, "Stale")]
    [InlineData("41", "AAAAAAAAAA==", "Stale")]
    [InlineData("41", "not-a-token!", "Stale")]
    public void RequiresNumericPartnerCodeAndRowVersion(string? code, string? version, string? error)
    {
        var form = new RetailPartnerSettingsForm { Code = code, Version = version };
        Assert.Equal(error, ServiceProductSettingsService.ValidateRetailPartner(form));
        Assert.Equal(code, form.Code);
        Assert.Equal(version, form.Version);
    }

    [Theory]
    [InlineData(nameof(AdminServiceProductsController.RetailPartnerSearch))]
    [InlineData(nameof(AdminServiceProductsController.RetailPartner))]
    public void ReadingAndSavingPartnerRequireBothPermissions(string action)
    {
        var controller = typeof(AdminServiceProductsController);
        var method = controller.GetMethod(action)!;
        var permissions = controller.GetCustomAttributes<RequirePermissionAttribute>()
            .Concat(method.GetCustomAttributes<RequirePermissionAttribute>()).SelectMany(p => p.Permissions);
        Assert.Contains(PermissionCatalog.Settings.Manage, permissions);
        Assert.Contains(PermissionCatalog.Partners.View, permissions);
        if (action == nameof(AdminServiceProductsController.RetailPartner))
        {
            Assert.NotNull(method.GetCustomAttribute<HttpPostAttribute>());
            Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        }
        else Assert.NotNull(method.GetCustomAttribute<HttpGetAttribute>());
    }
}
