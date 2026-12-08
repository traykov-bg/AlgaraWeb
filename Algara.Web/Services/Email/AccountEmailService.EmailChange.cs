using System.Security.Claims;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Identity.Models;
using Algara.Identity.Services;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Email;

public sealed partial class AccountEmailService
{
    private const int EmailChangeConfirmationHours = 24;
    private const int EmailChangeUndoHours = 48;
    private const string AddressUnavailable = "Този имейл адрес не е достъпен за смяна.";
    private const string InvalidUndo = "Връзката е невалидна, изтекла или вече използвана.";

    public async Task<AccountEmailResult> RequestEmailChangeAsync(ClaimsPrincipal actor, string email, string currentPassword,
        CancellationToken ct = default)
    {
        if (ExternalLoginSession.IsExternal(actor))
            return new(false, "Използвайте вход с местна парола, за да смените имейла.");
        var newEmail = AccountEmailRules.NormalizeEmail(email);
        if (newEmail == null) return new(false, "Въведете валиден нов имейл адрес.");
        var site = await readiness.GetPublicSiteUrlAsync(ct);
        if (site == null) return new(false, Unavailable);

        return await ExecuteAsync(async identity =>
        {
            var sessionId = actor.FindFirstValue("SessionId");
            var user = await StaffAccessService.FindAuthenticatedUserAsync(identity, actor, ct);
            if (sessionId is not { Length: > 0 and <= 128 } || user == null || !await CanChangeLoginAsync(identity, user, ct))
                return new(false, "Смяната на имейл е достъпна от активна клиентска сесия с вход с парола.");
            if (user.LockoutUntil > clock.GetLocalNow().DateTime || !AccountPasswordCodec.Verify(currentPassword, user.PasswordHash, user.Salt))
                return new(false, "Текущата парола не може да бъде потвърдена.");

            var oldEmail = AccountEmailRules.NormalizeEmail(user.Email)!;
            if (oldEmail == newEmail) return new(false, "Въведете адрес, различен от текущия.");
            if (await HasActiveUndoAsync(identity, user.N, ct))
                return new(false, "Можете да поискате нова смяна след изтичане на срока за връщане на предишния имейл.");
            if (await AddressInUseAsync(identity, newEmail, ct)) return new(false, AddressUnavailable);

            var requests = identity.AccountEmailTokens.Where(t => t.UserN == user.N &&
                t.Purpose == AccountEmailPurpose.EmailChangeConfirmation);
            if (!await MayIssueAsync(requests, ct) ||
                !await MayIssueAsync(identity, newEmail, AccountEmailPurpose.EmailChangeConfirmation, ct))
                return new(false, RateLimited);

            await RevokeAsync(identity, requests, ct);
            var token = QueueEmailChangeLink(identity, user, AccountEmailPurpose.EmailChangeConfirmation, newEmail, oldEmail, site, sessionId);
            Audit(identity, token, user, "EmailChangeRequested", "Клиентът поиска потвърждение на новия адрес.");
            return new(true);
        }, false, ct);
    }

    public async Task<AccountEmailResult> ConfirmEmailChangeAsync(string token, CancellationToken ct = default)
    {
        if (!AccountEmailRules.TryParse(token, out var id, out var secret)) return new(false, AccountEmailRules.InvalidLink);
        var site = await readiness.GetPublicSiteUrlAsync(ct);
        if (site == null) return new(false, Unavailable);

        return await ExecuteAsync(async identity =>
        {
            var change = await LoadTokenAsync(identity, id, ct);
            if (!ValidToken(change, AccountEmailPurpose.EmailChangeConfirmation, secret) || change!.UserN is not int userN)
                return new(false, AccountEmailRules.InvalidLink);
            var user = await LoadUserAsync(identity, userN, ct);
            if (user == null || !AccountEmailRules.MatchesTokenUser(change, user) ||
                !await CanChangeLoginAsync(identity, user, ct) || await HasActiveUndoAsync(identity, userN, ct))
                return new(false, AccountEmailRules.InvalidLink);
            if (await AddressInUseAsync(identity, change.Email, ct)) return new(false, AddressUnavailable);

            change.ConsumedAtUtc = Now;
            SetLoginEmail(user, change.Email);
            // Links issued before the session was recorded end every active session.
            await EndSessionsAsync(identity, userN, change.RequestSessionId, ct);
            await RevokeAsync(identity, identity.AccountEmailTokens.Where(t => t.UserN == userN), ct);
            QueueEmailChangeLink(identity, user, AccountEmailPurpose.EmailChangeUndo, change.ExpectedEmail!, change.Email, site);
            Audit(identity, change, user, "EmailChangeConfirmed", "Новият адрес е потвърден. Активните сесии извън сесията на заявката са прекратени, а предишният адрес е запазен за аварийно връщане.");
            return new(true);
        }, false, ct);
    }

    public Task<AccountEmailResult> UndoEmailChangeAsync(string token, string password, CancellationToken ct = default)
    {
        if (!AccountEmailRules.ValidPassword(password))
            return Task.FromResult(new AccountEmailResult(false, "Паролата трябва да е между 6 и 1024 знака."));
        if (!AccountEmailRules.TryParse(token, out var id, out var secret))
            return Task.FromResult(new AccountEmailResult(false, InvalidUndo));

        return ExecuteAsync(async identity =>
        {
            var undo = await LoadTokenAsync(identity, id, ct);
            if (!ValidToken(undo, AccountEmailPurpose.EmailChangeUndo, secret) || undo!.UserN is not int userN)
                return new(false, InvalidUndo);
            var user = await LoadUserAsync(identity, userN, ct);
            if (user == null || !AccountEmailRules.MatchesTokenUser(undo, user) ||
                !await CanChangeLoginAsync(identity, user, ct))
                return new(false, InvalidUndo);
            if (await identity.Users.AnyAsync(u => u.Email == undo.Email || u.UserName == undo.Email, ct))
                return new(false, AddressUnavailable);
            if (AccountPasswordCodec.Verify(password, user.PasswordHash, user.Salt))
                return new(false, "Въведете парола, различна от текущата.");

            undo.ConsumedAtUtc = Now;
            SetLoginEmail(user, undo.Email);
            var credential = AccountPasswordCodec.Create(password);
            user.PasswordHash = credential.Hash;
            user.Salt = credential.Salt;
            user.SecurityStamp = Guid.NewGuid().ToString();
            user.FailedLoginAttempts = 0;
            user.LockoutUntil = null;
            await EndSessionsAsync(identity, userN, sessionToKeep: null, ct);
            await RevokeAsync(identity, identity.AccountEmailTokens.Where(t => t.UserN == userN), ct);
            identity.EmailOutboxMessages.Add(outbox.Create(undo.ExpectedEmail!, "Промяна на имейл в Алгара е върната",
                "Смяната на имейл за вход беше върната. Ако смятате, че това е грешка, свържете се с Алгара.",
                null, Now.AddDays(1), null));
            Audit(identity, undo, user, "EmailChangeUndone", "Предишният адрес е възстановен с нова парола и досегашните сесии са прекратени.");
            return new(true);
        }, false, ct);
    }

    private async Task<bool> AddressInUseAsync(IdentityDbContext identity, string email, CancellationToken ct)
        => await identity.Users.AnyAsync(u => u.Email == email || u.UserName == email, ct) ||
           await AccountEmailAvailability.IsReservedAsync(identity, email, Now, ct);

    private Task<bool> HasActiveUndoAsync(IdentityDbContext identity, int userN, CancellationToken ct)
    {
        var now = Now;
        return identity.AccountEmailTokens.AnyAsync(t => t.UserN == userN && t.Purpose == AccountEmailPurpose.EmailChangeUndo &&
            t.ExpiresAtUtc > now && t.ConsumedAtUtc == null && t.RevokedAtUtc == null, ct);
    }

    private static async Task<bool> CanChangeLoginAsync(IdentityDbContext identity, ApplicationUser user, CancellationToken ct)
    {
        var email = AccountEmailRules.NormalizeEmail(user.Email);
        if (email == null || !string.Equals(email, user.UserName, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrEmpty(user.PasswordHash)) return false;
        var staff = StaffRoles.All.ToArray();
        return !await identity.UserRoles.AnyAsync(r => r.UserN == user.N && staff.Contains(r.Role.Name), ct);
    }

    private void SetLoginEmail(ApplicationUser user, string email)
    {
        user.Email = email;
        user.UserName = email;
        user.EmailConfirmed = true;
        user.EmailConfirmedAtUtc = Now;
    }

    private static async Task EndSessionsAsync(IdentityDbContext identity, int userN, string? sessionToKeep, CancellationToken ct)
    {
        var sessions = await identity.UserSessions.Where(s => s.UserN == userN && s.IsActive).ToListAsync(ct);
        foreach (var session in sessions)
            if (sessionToKeep == null || !string.Equals(session.SessionId, sessionToKeep, StringComparison.Ordinal))
                session.IsActive = false;
    }

    private AccountEmailToken QueueEmailChangeLink(IdentityDbContext identity, ApplicationUser user, AccountEmailPurpose purpose,
        string destination, string expectedEmail, string site, string? requestSessionId = null)
    {
        var confirmation = purpose == AccountEmailPurpose.EmailChangeConfirmation;
        var issued = AccountEmailRules.Issue();
        var now = Now;
        var token = new AccountEmailToken
        {
            Id = issued.Id, Purpose = purpose, UserN = user.N, Email = destination, ExpectedEmail = expectedEmail,
            RequestSessionId = requestSessionId,
            TokenHash = issued.Hash, ExpectedSecurityStamp = confirmation ? user.SecurityStamp : null, CreatedAtUtc = now,
            ExpiresAtUtc = now.AddHours(confirmation ? EmailChangeConfirmationHours : EmailChangeUndoHours),
            CreatedById = user.Id, CreatedByName = ActorName(user)
        };
        identity.AccountEmailTokens.Add(token);
        var route = confirmation ? "ConfirmEmailChange" : "UndoEmailChange";
        var subject = confirmation ? "Потвърдете новия си имейл в Алгара" : "Имейлът ви за вход в Алгара е сменен";
        var message = confirmation
            ? $"Добре дошли в Алгара. Потвърдете новия си адрес чрез еднократната връзка, валидна {EmailChangeConfirmationHours} часа."
            : $"Имейлът ви за вход беше сменен. Ако не сте поискали смяната, върнете стария адрес и задайте нова парола чрез еднократната връзка, валидна {EmailChangeUndoHours} часа.";
        var actionLabel = confirmation ? "Потвърди новия имейл" : "Не бях аз — възстанови стария имейл";
        identity.EmailOutboxMessages.Add(outbox.Create(destination, subject, message,
            $"{site.TrimEnd('/')}/Account/{route}#{issued.LinkValue}", token.ExpiresAtUtc, token.Id, actionLabel));
        return token;
    }
}
