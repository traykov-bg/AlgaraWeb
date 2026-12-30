using System.Reflection;
using Algara.Identity.Authorization;
using Algara.Identity.Models;
using Algara.Web.Authorization;
using Algara.Web.Controllers;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Algara.UnitTests.Authorization;

public sealed class AdminWithdrawalTests
{
    [Fact]
    public void ListIsPrivateAndRequiresOrderAccess()
    {
        var type = typeof(AdminWithdrawalsController);
        Assert.Contains(type.GetCustomAttributes<AuthorizeAttribute>(),
            a => a.Policy == RequirePermissionAttribute.StaffPolicy);
        var cache = type.GetCustomAttribute<ResponseCacheAttribute>()!;
        Assert.True(cache.NoStore);
        Assert.Equal(ResponseCacheLocation.None, cache.Location);
        var list = type.GetMethod(nameof(AdminWithdrawalsController.Index))!;
        Assert.NotNull(list.GetCustomAttribute<HttpGetAttribute>());
        Assert.Equal(new[] { PermissionCatalog.Orders.View },
            list.GetCustomAttribute<RequirePermissionAttribute>()!.Permissions);
    }

    [Theory]
    [InlineData(nameof(AdminWithdrawalsController.Review))]
    [InlineData(nameof(AdminWithdrawalsController.Retry))]
    public void MutationsRequireBothPermissionsAndPostedVersion(string action)
    {
        var method = typeof(AdminWithdrawalsController).GetMethod(action)!;
        Assert.NotNull(method.GetCustomAttribute<HttpPostAttribute>());
        Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        var permission = Assert.IsType<RequirePermissionAttribute>(method.GetCustomAttribute<RequirePermissionAttribute>());
        Assert.Equal(new[] { PermissionCatalog.Orders.View, PermissionCatalog.Orders.ChangeStatus }, permission.Permissions);
        foreach (var name in new[] { "id", "version" })
            Assert.NotNull(method.GetParameters().Single(p => p.Name == name).GetCustomAttribute<FromFormAttribute>());
    }

    [Theory]
    [InlineData(EmailOutboxStates.Accepted, false, true, false)]
    [InlineData(EmailOutboxStates.Accepted, true, false, false)]
    [InlineData(EmailOutboxStates.Pending, true, true, false)]
    [InlineData(EmailOutboxStates.Processing, true, true, false)]
    [InlineData(EmailOutboxStates.Failed, false, true, true)]
    [InlineData(EmailOutboxStates.Failed, true, true, true)]
    [InlineData(EmailOutboxStates.Cancelled, true, true, true)]
    public void ReviewDoesNotHideUnsentConfirmations(string state, bool reviewed, bool active, bool retry)
    {
        var request = new ContractWithdrawal
        {
            ReviewedAtUtc = reviewed ? DateTime.UtcNow : null,
            EmailMessage = new EmailOutboxMessage { State = state }
        };
        Assert.Equal(active, AdminWithdrawalList.NeedsAttention.Compile()(request));
        Assert.Equal(retry, new AdminWithdrawalRow(request, state).CanRetry);
    }
}
