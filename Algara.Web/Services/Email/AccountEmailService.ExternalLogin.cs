using System.Security.Claims;
using System.Text.Json;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Identity.Models;
using Algara.Identity.Services;
using Algara.Web.Services.ExternalLogin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Email;

public sealed partial class AccountEmailService
{
    public async Task<AccountEmailResult> RegisterExternalAsync(string provider, ExternalLoginIdentity external, Guid grantId,
        RegistrationData data, CancellationToken ct)
    {
        var email = AccountEmailRules.NormalizeEmail(data.Email);
        if (email == null || !data.TermsAccepted || data.FirstName?.Trim().Length is not (>= 2 and <= 60) ||
            data.LastName?.Trim().Length is not (>= 2 and <= 60) || !ExternalLoginSession.IsValidIdentity(provider, external.Subject))
            return new(false, "Проверете имената, имейла и приемането на условията.");

        var confirmed = external.EmailVerified && email == AccountEmailRules.NormalizeEmail(external.Email);
        var site = confirmed ? null : await readiness.GetPublicSiteUrlAsync(ct);
        if (!confirmed && site == null) return new(false, Unavailable);

        return await ExecuteAsync(async identity =>
        {
            if (!await ExternalLoginGrants.IsCurrentAsync(identity, grantId, ct))
                return new(false, "Външното удостоверяване е изтекло. Започнете отново от страницата за вход.");
            if (await identity.UserExternalLogins.AnyAsync(l => l.Provider == provider && l.Subject == external.Subject, ct))
                return new(false, "Този вход вече е свързан с профил. Върнете се към входа и опитайте отново.");
            if (await AddressInUseAsync(identity, email, ct))
                return new(false, "За този имейл има профил или адресът е запазен. Ако имате профил, влезте в него и свържете доставчика от „Лични данни“.");

            var user = await CreateUserAsync(identity, email, data, confirmed, ct, externalOnly: true);
            AddExternalLogin(identity, user, provider, external.Subject, "ExternalAccountRegistered");
            if (!confirmed)
                await IssueForUserAsync(identity, user, AccountEmailPurpose.EmailConfirmation, site!, null, "Регистрация чрез външен доставчик", ct);
            return new(true);
        }, false, ct);
    }

    public async Task<ExternalLoginOwner?> AuthorizeExternalLinkAsync(IdentityDbContext identity, ClaimsPrincipal actor,
        string password, CancellationToken ct)
    {
        if (ExternalLoginSession.IsExternal(actor)) return null;
        var user = await StaffAccessService.FindAuthenticatedUserAsync(identity, actor, ct);
        if (user == null || !await CanLinkExternalAsync(identity, user, ct) ||
            user.LockoutUntil > clock.GetLocalNow().DateTime || !AccountPasswordCodec.Verify(password, user.PasswordHash, user.Salt))
            return null;
        return new(user.Id, user.SecurityStamp, actor.FindFirstValue("SessionId")!);
    }

    public Task<AccountEmailResult> LinkExternalAsync(ClaimsPrincipal actor, ExternalLoginOwner owner, string provider,
        ExternalLoginIdentity external, Guid grantId, CancellationToken ct)
    {
        if (!owner.Matches(actor) || !ExternalLoginSession.IsValidIdentity(provider, external.Subject))
            return Task.FromResult(new AccountEmailResult(false, "Започнете свързването отново от собствения си профил."));
        return ExecuteAsync(async identity =>
        {
            var user = await StaffAccessService.FindAuthenticatedUserAsync(identity, actor, ct);
            if (user == null || !await CanLinkExternalAsync(identity, user, ct))
                return new(false, "Нужна е активна клиентска сесия с вход с парола.");
            if (!await ExternalLoginGrants.ConsumeAsync(identity, grantId, ct))
                return new(false, "Външното удостоверяване е изтекло. Започнете свързването отново.");

            var existing = await identity.UserExternalLogins.SingleOrDefaultAsync(l => l.Provider == provider && l.Subject == external.Subject, ct);
            if (existing != null)
                return existing.UserN == user.N
                    ? new(true)
                    : new(false, "Този външен вход вече е свързан с друг профил.");
            if (await identity.UserExternalLogins.AnyAsync(l => l.UserN == user.N && l.Provider == provider, ct))
                return new(false, "В профила вече има свързан вход чрез този доставчик.");

            AddExternalLogin(identity, user, provider, external.Subject, "ExternalLoginLinked");
            return new(true);
        }, false, ct);
    }

    private static async Task<bool> CanLinkExternalAsync(IdentityDbContext identity, ApplicationUser user, CancellationToken ct)
    {
        var staff = StaffRoles.All.ToArray();
        return ExternalLoginSession.HasLocalPassword(user) &&
            !await identity.UserRoles.AnyAsync(r => r.UserN == user.N && staff.Contains(r.Role.Name), ct);
    }

    private void AddExternalLogin(IdentityDbContext identity, ApplicationUser user, string provider, string subject, string action)
    {
        identity.UserExternalLogins.Add(new UserExternalLogin
        {
            UserN = user.N, Provider = provider, Subject = subject, LinkedAtUtc = Now
        });
        identity.AccessAuditEvents.Add(new AccessAuditEvent
        {
            ActorId = user.Id, ActorName = ActorName(user), Target = user.Id, TargetName = ActorName(user),
            Action = action, OccurredAtUtc = Now, BeforeJson = "{}", AfterJson = JsonSerializer.Serialize(new { Provider = provider })
        });
    }
}
