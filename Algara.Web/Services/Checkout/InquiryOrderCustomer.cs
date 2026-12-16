using System.Security.Claims;
using Algara.Data.Data;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Checkout;

public sealed record InquiryOrderPartner(int N, string Label, byte[]? LinkVersion = null);

/// <summary>Choices belong to the author of the inquiry. A retail sale does not grant account membership.</summary>
public sealed record InquiryOrderCustomer(int? UserN, string Account, IReadOnlyList<InquiryOrderPartner> Partners,
    string? Error = null)
{
    public const string ChooseSite = "Изберете обект на клиента за тази поръчка.";
    public const string ConfigureRetail = "В „Настройки“ → „Служебни регистри“ изберете за „Клиент на дребно“ активен контрагент без фирма и без свързани профили. Ако липсва, създайте го в „Контрагенти“.";
    public int DefaultPartnerN => Partners.Count == 1 ? Partners[0].N : 0;

    public string? Validate(int? userN, int partnerN)
    {
        if (Error != null) return Error;
        if (userN != UserN) return "Клиентският акаунт не съответства на запитването. Проверете данните и изчислете отново.";
        if (Partners.Any(p => p.N == partnerN)) return null;
        return Partners.Count > 1 ? ChooseSite : "Контрагентът по запитването е променен. Проверете избора и изчислете отново.";
    }

    public static async Task<InquiryOrderCustomer> LoadAsync(ShopDbContext db, IdentityDbContext identity,
        string customerId, ClaimsPrincipal actor, CancellationToken ct)
    {
        var access = new StaffAccessService(identity);
        if (!await access.HasPermissionAsync(actor, PermissionCatalog.Users.View, ct) ||
            !await access.HasPermissionAsync(actor, PermissionCatalog.Users.ViewDossier, ct))
            return new(null, "Ограничен достъп", [], "Нямате право да преглеждате клиентския акаунт по това запитване.");

        var user = await identity.Users.AsNoTracking().Where(u => u.Id == customerId && u.IsActive)
            .Select(u => new { u.N, u.FirstName, u.LastName, u.Email }).SingleOrDefaultAsync(ct);
        if (user == null)
            return new(null, "Недостъпен акаунт", [], "Проверете дали клиентският акаунт по запитването е активен.");

        var actorId = actor.FindFirstValue(ClaimTypes.NameIdentifier);
        var actorRoles = await identity.UserRoles.Where(r => r.User.Id == actorId).Select(r => r.Role.Name).ToListAsync(ct);
        var targetRoles = await identity.UserRoles.Where(r => r.UserN == user.N).Select(r => r.Role.Name).ToListAsync(ct);
        if (!StaffAccountManagementRules.CanManage(actorRoles, targetRoles))
            return new(null, "Ограничен достъп", [], "Нямате право да обслужвате този акаунт.");

        var userN = user.N;
        var account = (user.FirstName + " " + user.LastName).Trim() + " — " + user.Email;
        if (!await CustomerOrderAccess.IsStaffAsync(identity, user.N, ct))
        {
            var sites = await CustomerOrderAccess.SiteMemberships(db).Where(l => l.UserN == user.N)
                .OrderBy(l => l.Partner.SiteName).ThenBy(l => l.PartnerN)
                .Select(l => new { l.Partner.Code, l.RowVersion, Site = new CustomerSite(l.PartnerN,
                    l.Partner.SiteName, l.Partner.Address.City, l.Partner.Address.Street, l.Partner.Address.Building) })
                .ToListAsync(ct);
            if (sites.Count > 0)
                return new(userN, account, sites.Select(s =>
                    new InquiryOrderPartner(s.Site.N, $"{s.Code} · {s.Site.Label}", s.RowVersion)).ToList());
        }

        var retail = await RetailPartnerRegistry.ResolveAsync(db, ct);
        return retail == null
            ? new(userN, account, [], ConfigureRetail)
            : new(userN, account, [new(retail.N, $"{retail.Code} · {retail.SiteName}")]);
    }
}
