using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Controllers;
using Algara.Web.Helpers;
using Algara.Web.Services.Checkout;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.Reflection;

namespace Algara.UnitTests.Controllers;

public sealed class AdminAccessControllerTests
{
    private static AdminAccessController Controller(StaffAccessTestContext db) =>
        new(db, new AccessManagementService(db))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = StaffAccessTestContext.Principal() }
            }
        };

    private static AdminAccessFormViewModel Form(IActionResult result) =>
        Assert.IsType<AdminAccessFormViewModel>(Assert.IsType<ViewResult>(result).Model);

    [Fact]
    public void CreationRequiresPermissionAndAnAntiforgeryTokenOnPost()
    {
        var actions = typeof(AdminAccessController).GetMethods().Where(m => m.Name == "Create").ToList();
        Assert.Equal(2, actions.Count);
        foreach (var action in actions)
            Assert.Equal(PermissionCatalog.Access.ManagePermissions,
                Assert.Single(action.GetCustomAttribute<RequirePermissionAttribute>()!.Permissions));
        var post = Assert.Single(actions, m => m.IsDefined(typeof(HttpPostAttribute)));
        Assert.True(post.IsDefined(typeof(ValidateAntiForgeryTokenAttribute)));
        Assert.True(PermissionCatalog.Find(PermissionCatalog.Access.ManagePermissions)!.AdminOnly);
    }

    [Fact]
    public async Task GalleryAndEditorShowActualMembersAndOnlyEffectiveGrants()
    {
        var key = StaffRoles.CustomName("Логистика");
        using var db = new StaffAccessTestContext(key, [PermissionCatalog.Orders.View, PermissionCatalog.Users.ResetPassword,
            PermissionCatalog.Access.ManagePermissions, "Unknown.View"]);
        db.Assignments[0].Role.PermissionsVersion = 4;
        var controller = Controller(db);
        var gallery = Form(await controller.Index());
        Assert.False(gallery.ShowEditor);
        Assert.Equal(key, Assert.Single(gallery.AvailableRoles));
        Assert.Equal(2, gallery.MemberCounts[key]);
        Assert.Equal(1, gallery.GrantCounts[key]);
        Assert.Equal("Поръчки", Assert.Single(gallery.VisibleModules[key]));
        var edit = Form(await controller.Index(key));
        Assert.True(edit.ShowEditor);
        Assert.False(edit.IsReadOnly);
        Assert.Equal(4, edit.ExpectedVersion);
        Assert.Equal(PermissionCatalog.Orders.View, Assert.Single(edit.PermissionKeys));
        Assert.True(Form(await controller.Index(key, preview: true)).IsReadOnly);
        Assert.IsType<NotFoundResult>(await controller.Index("User"));
        Assert.IsType<NotFoundResult>(await controller.Index(StaffRoles.CustomName("Липсваща")));
        Assert.Equal("Логистика", AdminAccessFormViewModel.RoleLabel(key));
        Assert.Equal("Създадена роля", AccessHistoryDisplay.ActionLabel("RoleCreated"));
    }

    [Fact]
    public async Task CreateStartsEmptyAndPreservesTheDraftOnValidationFailure()
    {
        using var db = new StaffAccessTestContext();
        var controller = Controller(db);
        var blank = Form(await controller.Create());
        Assert.True(blank.IsCreating && blank.ShowEditor && !blank.IsReadOnly);
        Assert.Empty(blank.PermissionKeys);
        var rejected = Form(await controller.Create(new AdminRoleCreateForm
        {
            NewRoleName = "Оператор", PermissionKeys = [PermissionCatalog.Products.Create]
        }));
        Assert.False(controller.ModelState.IsValid);
        Assert.Equal("Оператор", rejected.NewRoleName);
        Assert.Equal(PermissionCatalog.Products.Create, Assert.Single(rejected.PermissionKeys));
        Assert.True(rejected.IsCreating && rejected.ShowEditor);
    }

    [Fact]
    public async Task BuiltInAdminIsReadOnlyAndCannotBeOverwritten()
    {
        using var db = new StaffAccessTestContext();
        var controller = Controller(db);
        var admin = Form(await controller.Index(StaffRoles.Admin));
        Assert.True(admin.IsReadOnly);
        Assert.Equal(PermissionCatalog.All.Count, admin.PermissionKeys.Count);
        Assert.IsType<BadRequestResult>(await controller.Index(new AdminAccessFormViewModel { RoleName = StaffRoles.Admin }));
    }

    [Theory]
    [InlineData("Custom:Доставки", true)]
    [InlineData("CatalogEditor", true)]
    [InlineData("User", false)]
    [InlineData("Vendor", false)]
    public async Task CustomerOnlyQueriesExcludeStaffIncludingRolesWithoutGrants(string role, bool expected)
    {
        using var db = new StaffAccessTestContext(role);
        Assert.Equal(expected, await CustomerOrderAccess.IsStaffAsync(db, db.PrimaryUser.N, default));
    }
}
