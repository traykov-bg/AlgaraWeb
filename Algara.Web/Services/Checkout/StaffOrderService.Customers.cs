using System.Security.Claims;
using Algara.Data.Data;
using Algara.Data.Repositories;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Checkout;

public sealed partial class StaffOrderService
{
    internal static async Task LoadCustomersAsync(StaffOrderForm form, ShopDbContext shop,
        IdentityDbContext identity, ClaimsPrincipal actor, CancellationToken ct)
    {
        var linkedIds = await shop.ActivePartnerLinks().Where(l => l.PartnerN == form.PartnerN)
            .Select(l => l.UserN).ToListAsync(ct);
        var activeIds = await identity.Users.Where(u => linkedIds.Contains(u.N) && u.IsActive)
            .Select(u => u.N).ToListAsync(ct);
        form.ActiveAccountCount = activeIds.Count;
        var access = new StaffAccessService(identity);
        if (form.Partner is { AllowAccountLinks: true } &&
            await access.HasPermissionAsync(actor, PermissionCatalog.Users.View, ct) &&
            await access.HasPermissionAsync(actor, PermissionCatalog.Users.ViewDossier, ct))
        {
            var actorId = actor.FindFirstValue(ClaimTypes.NameIdentifier);
            var actorRoles = await identity.UserRoles.Where(r => r.User.Id == actorId)
                .Select(r => r.Role.Name).ToListAsync(ct);
            var users = await identity.Users.AsNoTracking().Where(u => activeIds.Contains(u.N) && u.IsActive)
                .OrderBy(u => u.FirstName).ToListAsync(ct);
            foreach (var user in users)
            {
                var roles = await identity.UserRoles.Where(r => r.UserN == user.N).Select(r => r.Role.Name).ToListAsync(ct);
                if (StaffAccountManagementRules.CanManage(actorRoles, roles))
                {
                    var name = (user.FirstName + " " + user.LastName).Trim();
                    form.Customers.Add(new(user.N, name + " — " + user.Email, name, user.PhoneNumber, user.Email));
                }
            }
        }
        if (form.ActiveAccountCount == form.Customers.Count) form.DefaultSingleCustomer(activeIds);
    }
}
