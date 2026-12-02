using System.Security.Claims;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Identity;

public class CatalogTransferPermissionTests
{
    [Theory]
    [InlineData(PermissionCatalog.Products.Export)]
    [InlineData(PermissionCatalog.Products.Import)]
    public void TransferPermissionsRequireExplicitStaffGrants(string key)
    {
        Assert.NotNull(PermissionCatalog.Find(key));
        Assert.Contains(key, PermissionCatalog.DefaultGrants(StaffRoles.Admin));
        foreach (var role in StaffRoles.All.Where(r => r != StaffRoles.Admin))
            Assert.DoesNotContain(key, PermissionCatalog.DefaultGrants(role));
    }

    [Theory]
    [InlineData(PermissionCatalog.Products.Export)]
    [InlineData(PermissionCatalog.Products.Import)]
    public async Task TransferRequiresProductsViewBeforeDatabaseAccess(string key)
    {
        using var identity = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>().Options);
        var result = await new AccessManagementService(identity).SaveRolePermissionsAsync(
            new ClaimsPrincipal(), StaffRoles.Moderator, [key], 0);
        Assert.False(result.Succeeded);
        Assert.Contains("преглед", result.Error);
    }
}
