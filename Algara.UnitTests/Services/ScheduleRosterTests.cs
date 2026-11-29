using System.Security.Claims;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.Services.Scheduling;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Services;

public class ScheduleRosterTests
{
    [Fact]
    public void TeamSetupMayStartEmptyAndPeopleDoNotNeedAccounts()
    {
        var form = new ScheduleRosterForm { Name = "  София  " };
        Assert.Empty(ScheduleRosterService.Validate(null, true, form));
        Assert.Empty(ScheduleRosterService.Validate(null, false, form));
    }

    [Theory]
    [InlineData("  ")]
    [InlineData(null)]
    public void MissingNameIsReportedAtItsField(string? name)
    {
        Assert.Contains(ScheduleRosterService.Validate(null, true, new() { Name = name }),
            e => e.Field == nameof(ScheduleRosterForm.Name));
    }

    [Fact]
    public void TeamMembersAreUniquePositiveIdentifiers()
    {
        var form = new ScheduleRosterForm { Name = "А", MemberNs = [17, 17] };
        Assert.Contains(ScheduleRosterService.Validate(null, true, form), e => e.Field == nameof(form.MemberNs));
        form.MemberNs = [-1];
        Assert.Contains(ScheduleRosterService.Validate(null, true, form), e => e.Field == nameof(form.MemberNs));
        form.MemberNs = [17, 18];
        Assert.Empty(ScheduleRosterService.Validate(null, true, form));
        Assert.NotEmpty(ScheduleRosterService.Validate(null, false, form));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("AAAAAAAA")]
    [InlineData("............")]
    public void ExistingRosterRecordRequiresValidVersion(string? token)
    {
        var form = new ScheduleRosterForm { Name = "Екип", Version = token };
        Assert.Contains(ScheduleRosterService.Validate(1, true, form), e => e.MessageKey == "Stale");
        form.Version = "AAAAAAAAAAE=";
        Assert.Empty(ScheduleRosterService.Validate(1, true, form));
    }

    [Fact]
    public void SchedulingRequiresExplicitStaffGrants()
    {
        var keys = new[] { PermissionCatalog.Scheduling.View, PermissionCatalog.Scheduling.Manage, PermissionCatalog.Scheduling.Override };
        foreach (var key in keys)
        {
            Assert.NotNull(PermissionCatalog.Find(key));
            Assert.Contains(key, PermissionCatalog.DefaultGrants(StaffRoles.Admin));
            foreach (var role in StaffRoles.All.Where(r => r != StaffRoles.Admin))
                Assert.DoesNotContain(key, PermissionCatalog.DefaultGrants(role));
        }
    }

    [Fact]
    public async Task RoleEditorRequiresOrdersForScheduleAndManagementForOverrides()
    {
        using var identity = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>().Options);
        var service = new AccessManagementService(identity);
        var noOrders = await service.SaveRolePermissionsAsync(new ClaimsPrincipal(), StaffRoles.Moderator,
            [PermissionCatalog.Scheduling.View], 0);
        Assert.False(noOrders.Succeeded);
        Assert.Contains("поръчките", noOrders.Error);
        var noManage = await service.SaveRolePermissionsAsync(new ClaimsPrincipal(), StaffRoles.Moderator,
            [PermissionCatalog.Orders.View, PermissionCatalog.Scheduling.View, PermissionCatalog.Scheduling.Override], 0);
        Assert.False(noManage.Succeeded);
        Assert.Contains("организиране", noManage.Error);
    }
}
