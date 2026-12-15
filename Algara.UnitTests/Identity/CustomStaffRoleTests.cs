using System.Security.Claims;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.UnitTests.Controllers;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Identity;

public sealed class CustomStaffRoleTests
{
    [Fact]
    public void NormalizedRoleHasStableKeyAndNoDefaultGrants()
    {
        var key = StaffRoles.CustomName("  Екип   Север-2 (БГ)  ");
        Assert.Equal("Custom:Екип Север-2 (БГ)", key);
        Assert.Equal("Екип Север-2 (БГ)", StaffRoles.DisplayName(key));
        Assert.True(StaffRoles.IsStaff(key));
        Assert.Empty(PermissionCatalog.DefaultGrants(key));
        Assert.True(StaffRoles.IsStaff(StaffRoles.CustomName(new string('А', StaffRoles.MaxCustomNameLength))));
        Assert.Empty(StaffRoles.CustomName(new string('А', StaffRoles.MaxCustomNameLength + 1)));
    }

    [Fact]
    public void SystemNamesAndLabelsAreReservedRegardlessOfCaseOrSpacing()
    {
        foreach (var role in StaffRoles.All.Append("User"))
        {
            Assert.Empty(StaffRoles.CustomName(role.ToUpperInvariant()));
            Assert.Empty(StaffRoles.CustomName("  " + StaffRoles.DisplayName(role).ToLowerInvariant().Replace(" ", "   ")));
            Assert.False(StaffRoles.IsStaff(StaffRoles.CustomPrefix + role));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("...")]
    [InlineData("Custom:Склад")]
    [InlineData("Доставки\nСевер")]
    [InlineData("Клиент\u200B")]
    [InlineData("<script>")]
    [InlineData("Администратор")]
    public async Task InvalidNamesAreRejectedBeforeDatabaseAccess(string label)
    {
        using var db = new IdentityDbContext(new DbContextOptions<IdentityDbContext>());
        var result = await new AccessManagementService(db).CreateRoleAsync(new ClaimsPrincipal(), label, []);
        Assert.False(result.Succeeded);
        Assert.False(result.Changed);
        Assert.False(StaffRoles.IsStaff(StaffRoles.CustomPrefix + label));
    }

    [Theory]
    [InlineData("Legacy")]
    [InlineData("custom:Склад")]
    [InlineData("Custom: Склад")]
    [InlineData("Custom:Склад  Север")]
    [InlineData("Custom:Склад ")]
    [InlineData("Custom:модератор")]
    public async Task UnrecognizedOrMalformedStoredRoleCannotConferStaffAccess(string key)
    {
        using var db = new StaffAccessTestContext(key, [PermissionCatalog.Products.View]);
        var access = new StaffAccessService(db);
        var actor = StaffAccessTestContext.Principal();
        Assert.False(await access.IsStaffAsync(actor));
        Assert.False(await access.HasPermissionAsync(actor, PermissionCatalog.Products.View));
    }

    [Theory]
    [InlineData("Access.AssignRoles")]
    [InlineData("Access.ManagePermissions")]
    [InlineData("Settings.Manage")]
    [InlineData("Unknown.Permission")]
    [InlineData("Users.View", "Users.ViewDossier", "Users.ResetPassword")]
    [InlineData("Users.View", "Users.ViewDossier", "Users.RevokeSessions")]
    [InlineData("Users.View", "Users.ViewDossier", "Users.ManagePartnerLinks")]
    [InlineData("Users.View", "Users.ViewDossier", "Users.ManageInvitations")]
    [InlineData("Users.View", "Users.ViewDossier", "Users.ManageInvitations", "Partners.View")]
    [InlineData("Users.View", "Users.ViewDossier", "Users.ManageInvitations", "Users.ManagePartnerLinks")]
    [InlineData("Products.View", "Products.Create")]
    [InlineData("Payments.View", "Payments.Record")]
    [InlineData("PartnerGroups.View", "PartnerGroups.Move")]
    [InlineData("Orders.View", "Scheduling.View", "Scheduling.Override")]
    public async Task CreatingAndEditingRejectTheSameForbiddenAndIncompleteGrants(params string[] grants)
    {
        using var db = new IdentityDbContext(new DbContextOptions<IdentityDbContext>());
        var service = new AccessManagementService(db);
        var create = await service.CreateRoleAsync(new ClaimsPrincipal(), "Склад", grants);
        var update = await service.SaveRolePermissionsAsync(new ClaimsPrincipal(), StaffRoles.CustomName("Склад"), grants, 0);
        Assert.False(create.Succeeded);
        Assert.False(create.Changed);
        Assert.NotEmpty(create.Error!);
        Assert.Equal(create, update);
    }

    [Fact]
    public void InvitationDependenciesMatchTheEndpointAndKeepSeededRolesConsistent()
    {
        Assert.Contains(PermissionCatalog.Users.ManagePartnerLinks,
            PermissionCatalog.RequiredGrants(PermissionCatalog.Users.ManageInvitations));
        Assert.Contains(PermissionCatalog.Partners.View,
            PermissionCatalog.RequiredGrants(PermissionCatalog.Users.ManagePartnerLinks));

        foreach (var role in StaffRoles.All.Append(StaffRoles.CustomName("Обслужване")))
        {
            var grants = PermissionCatalog.DefaultGrants(role);
            Assert.Equal(role == StaffRoles.Admin, grants.Contains(PermissionCatalog.Users.ManageInvitations));
            Assert.Empty(grants.SelectMany(PermissionCatalog.RequiredGrants).Except(grants));
        }
    }

    [Fact]
    public async Task OnlyOrdinaryGrantsAreEffectiveAndRevocationsApplyOnNextRequest()
    {
        var key = StaffRoles.CustomName("Склад");
        using var db = new StaffAccessTestContext(key,
            [PermissionCatalog.Products.View, PermissionCatalog.Users.ResetPassword, PermissionCatalog.Access.ManagePermissions]);
        var actor = StaffAccessTestContext.Principal();
        var service = new StaffAccessService(db);
        Assert.True(await service.IsStaffAsync(actor));
        Assert.True(await service.HasPermissionAsync(actor, PermissionCatalog.Products.View));
        Assert.False(await service.HasPermissionAsync(actor, PermissionCatalog.Products.Edit));
        Assert.False(await service.HasPermissionAsync(actor, PermissionCatalog.Access.ManagePermissions));
        Assert.False(await service.HasPermissionAsync(actor, PermissionCatalog.Users.ResetPassword));
        db.Grants.Clear();
        Assert.False(await new StaffAccessService(db).HasPermissionAsync(actor, PermissionCatalog.Products.View));
    }

    [Fact]
    public void CustomRolesRespectAccountHierarchy()
    {
        var role = StaffRoles.CustomName("Поддръжка");
        Assert.True(StaffAccountManagementRules.CanManage([role], ["User"]));
        Assert.False(StaffAccountManagementRules.CanManage([role], [StaffRoles.CatalogEditor]));
        Assert.False(StaffAccountManagementRules.CanManage([role], [StaffRoles.Admin]));
        Assert.False(StaffAccountManagementRules.CanResetPassword([role], ["User"]));
        Assert.True(StaffAccountManagementRules.CanManage([StaffRoles.Admin], [role]));
    }
}
