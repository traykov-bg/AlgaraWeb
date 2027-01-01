using Algara.Identity.Data;
using Algara.Identity.Models;
using Algara.Identity.Services;
using Algara.Web.Services.Email;
using Algara.Web.Services.ExternalLogin;
using Algara.Web.ViewModels;
using Algara.Web.Localization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Controllers;

[Route("Account")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ExternalLoginController(IExternalLoginProtocol protocol, ExternalLoginFlow flow, IdentityDbContext identity,
    AccountEmailService accounts, IUserService users) : Controller
{
    private const string LoginUnavailable = "Входът чрез доставчика не беше потвърден. Започнете отново от страницата за вход.";
    private const string LinkUnavailable = "Свързването не беше потвърдено. Започнете отново от собствения си профил.";
    private CancellationToken Ct => HttpContext.RequestAborted;

    public override void OnActionExecuting(ActionExecutingContext context)
    {
        Response.Headers["Referrer-Policy"] = "no-referrer";
        base.OnActionExecuting(context);
    }

    [AllowAnonymous, HttpPost("ExternalStart"), ValidateAntiForgeryToken, EnableRateLimiting("AccountEmail")]
    public IActionResult Start([FromForm] string provider, [FromForm] string? returnUrl)
    {
        if (User.Identity?.IsAuthenticated == true) return ProfilePage();
        if (!ModelState.IsValid || string.IsNullOrEmpty(provider)) return Unavailable();
        return Begin(provider, returnUrl, null);
    }

    [AllowAnonymous, HttpGet("ExternalCallback/{provider}"), HttpPost("ExternalCallback/{provider}"), IgnoreAntiforgeryToken]
    [RequestSizeLimit(24576), RequestFormLimits(ValueCountLimit = 12, ValueLengthLimit = 12000)]
    [EnableRateLimiting("AccountEmail")]
    public async Task<IActionResult> Callback([FromRoute] string provider)
    {
        if (protocol.GetCallbackUri(provider) is not { } redirectUri) return Unavailable();
        string? state;
        string? code;
        if (provider == "apple" && HttpMethods.IsPost(Request.Method) && Request.HasFormContentType)
        {
            var form = await Request.ReadFormAsync(Ct);
            state = form["state"].Count == 1 ? form["state"][0] : null;
            code = form["code"].Count == 1 && !form.ContainsKey("error") ? form["code"][0] : null;
        }
        else if (provider != "apple" && HttpMethods.IsGet(Request.Method))
        {
            state = Request.Query["state"].Count == 1 ? Request.Query["state"][0] : null;
            code = Request.Query["code"].Count == 1 && !Request.Query.ContainsKey("error") ? Request.Query["code"][0] : null;
        }
        else return Unavailable();

        var attempt = flow.ReadAttempt(HttpContext, provider, state);
        if (attempt == null) return Unavailable();
        if (code is not { Length: > 0 and <= 4096 } || code.Any(char.IsControl))
            return attempt.Owner != null ? LinkFailure(LinkUnavailable) : Unavailable();
        var profile = await protocol.RedeemAsync(provider, redirectUri, code, attempt.Nonce, attempt.CodeVerifier, Ct);
        if (profile == null || !ExternalLoginSession.IsValidIdentity(provider, profile.Subject))
            return attempt.Owner != null ? LinkFailure(LinkUnavailable) : Unavailable();
        var expiresAt = DateTime.UtcNow + ExternalLoginFlow.ProofLifetime;
        var grant = new ExternalLoginGrant { Id = Guid.NewGuid(), ExpiresAtUtc = expiresAt };
        await identity.ExternalLoginGrants.Where(g => g.ExpiresAtUtc <= DateTime.UtcNow).ExecuteDeleteAsync(Ct);
        identity.ExternalLoginGrants.Add(grant);
        await identity.SaveChangesAsync(Ct);
        flow.SetProof(HttpContext, grant.Id, attempt, profile with
        {
            Email = AccountEmailRules.NormalizeEmail(profile.Email),
            FirstName = CleanName(profile.FirstName),
            LastName = CleanName(profile.LastName)
        });
        // Apple posts cross-site without the local Lax session cookie. The redirect restores
        // that cookie for the same owner check, and only this grant can complete the link.
        return attempt.Owner != null ? RedirectToAction(nameof(Finish), new { link = grant.Id }) : RedirectToAction(nameof(Finish));
    }

    [AllowAnonymous, HttpGet("ExternalFinish"), EnableRateLimiting("AccountEmail")]
    public async Task<IActionResult> Finish(Guid? link)
    {
        if (await GetProofAsync() is not { } proof) return Unavailable();
        if (proof.Owner is { } owner)
            return link == proof.GrantId && owner.Matches(User)
                ? await FinishLink(proof, owner)
                : View("Unavailable", LinkUnavailable);
        if (link.HasValue) return Unavailable();
        if (User.Identity?.IsAuthenticated == true) return ProfilePage();

        var linked = await identity.UserExternalLogins.AsNoTracking().Where(l => l.Provider == proof.Provider && l.Subject == proof.Identity.Subject)
            .Select(l => new { l.User.IsActive, l.User.EmailConfirmed, l.User.RequireEmailConfirmation }).SingleOrDefaultAsync(Ct);
        if (linked == null) return RedirectToAction(nameof(Complete));
        flow.ForgetProof(HttpContext);
        if (!linked.IsActive)
        {
            await ExternalLoginGrants.ConsumeAsync(identity, proof.GrantId, Ct);
            return Unavailable();
        }
        if (linked.RequireEmailConfirmation && !linked.EmailConfirmed)
        {
            await ExternalLoginGrants.ConsumeAsync(identity, proof.GrantId, Ct);
            return RedirectToAction(nameof(AccountEmailController.RegistrationPending), "AccountEmail");
        }
        return await SignIn(proof);
    }

    [AllowAnonymous, HttpGet("ExternalComplete")]
    public async Task<IActionResult> Complete()
    {
        if (User.Identity?.IsAuthenticated == true) return ProfilePage();
        if (await GetProofAsync() is not { Owner: null } proof || ProviderName(proof.Provider) is not { } name) return Unavailable();
        return View(new ExternalRegistrationForm
        {
            ProviderName = name, Email = proof.Identity.Email ?? "", FirstName = proof.Identity.FirstName ?? "",
            LastName = proof.Identity.LastName ?? ""
        });
    }

    [AllowAnonymous, HttpPost("ExternalComplete"), ValidateAntiForgeryToken, EnableRateLimiting("AccountEmail")]
    public async Task<IActionResult> Complete([FromForm] ExternalRegistrationForm form)
    {
        if (User.Identity?.IsAuthenticated == true) return ProfilePage();
        if (await GetProofAsync() is not { Owner: null } proof || ProviderName(proof.Provider) is not { } name) return Unavailable();
        form.ProviderName = name;
        var tariffId = await PolicyVersions.CurrentTariffIdAsync(identity, Ct);
        form.CheckRevision(ModelState, tariffId);
        if (!ModelState.IsValid) return View(form);

        var result = await accounts.RegisterExternalAsync(proof.Provider, proof.Identity, proof.GrantId, new RegistrationData
        {
            FirstName = form.FirstName, LastName = form.LastName, Email = form.Email, TermsAccepted = form.TermsAccepted,
            ReturnTariffId = tariffId,
            MarketingConsent = form.MarketingConsent, IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
            UserAgent = Request.Headers.UserAgent.ToString()
        }, Ct);
        if (!result.Success)
        {
            if (result.UpdatedTariffId is int updated) form.CheckRevision(ModelState, updated);
            else ModelState.AddModelError(string.Empty, result.Error ?? AccessResources.Get("ExternalFailed"));
            return View(form);
        }
        return RedirectToAction(nameof(Finish));
    }

    [Authorize, HttpGet("ExternalLink")]
    public IActionResult Link() => ExternalLoginSession.IsExternal(User) || protocol.Providers.Count == 0
        ? Forbid()
        : ProfilePage(openLink: true);

    [Authorize, HttpPost("ExternalLink"), ValidateAntiForgeryToken, EnableRateLimiting("AccountEmailChangeRequest")]
    public async Task<IActionResult> Link([FromForm] ExternalLinkForm form)
    {
        if (ExternalLoginSession.IsExternal(User)) return Forbid();
        if (!ModelState.IsValid)
        {
            var error = ModelState.Values.SelectMany(value => value.Errors)
                .Select(entry => entry.ErrorMessage).FirstOrDefault(message => !string.IsNullOrEmpty(message));
            return LinkFailure(error ?? LinkUnavailable);
        }
        if (protocol.GetCallbackUri(form.Provider) == null)
            return LinkFailure("Изберете достъпен доставчик.");
        var owner = await accounts.AuthorizeExternalLinkAsync(identity, User, form.CurrentPassword, Ct);
        if (owner == null)
            return LinkFailure("Проверете текущата си парола и опитайте отново от собствения си профил.");
        if (await identity.UserExternalLogins.AnyAsync(l => l.User.Id == owner.UserId && l.Provider == form.Provider, Ct))
            return LinkFailure("В профила вече има свързан вход чрез този доставчик.");
        return Begin(form.Provider, null, owner);
    }

    private async Task<IActionResult> FinishLink(ExternalLoginProof proof, ExternalLoginOwner owner)
    {
        flow.ForgetProof(HttpContext);
        var result = await accounts.LinkExternalAsync(User, owner, proof.Provider, proof.Identity, proof.GrantId, Ct);
        if (!result.Success) return LinkFailure(result.Error ?? LinkUnavailable);
        TempData["ProfileStatus"] = "Външният вход е свързан с профила.";
        return ProfilePage();
    }

    private IActionResult LinkFailure(string message)
    {
        TempData["ExternalLinkError"] = message;
        return ProfilePage();
    }

    private IActionResult Begin(string provider, string? returnUrl, ExternalLoginOwner? owner)
    {
        if (!Request.IsHttps || protocol.GetCallbackUri(provider) is not { } redirectUri) return Unavailable();
        var local = returnUrl is { Length: > 0 and <= 512 } && Url.IsLocalUrl(returnUrl) ? returnUrl : null;
        var attempt = flow.Begin(HttpContext, provider, local, owner);
        return Redirect(protocol.CreateAuthorizationUrl(provider, redirectUri, attempt.State, attempt.Nonce, attempt.CodeVerifier));
    }

    private async Task<IActionResult> SignIn(ExternalLoginProof proof)
    {
        try { await users.SignInExternalAsync(HttpContext, proof.Provider, proof.Identity.Subject, proof.GrantId); }
        catch (InvalidOperationException) { return Unavailable(); }
        return proof.ReturnUrl != null && Url.IsLocalUrl(proof.ReturnUrl)
            ? LocalRedirect(proof.ReturnUrl)
            : RedirectToAction(nameof(HomeController.Index), "Home");
    }

    private async Task<ExternalLoginProof?> GetProofAsync()
    {
        var proof = flow.ReadProof(HttpContext);
        return proof != null && ProviderName(proof.Provider) != null && await ExternalLoginGrants.IsCurrentAsync(identity, proof.GrantId, Ct)
            ? proof : null;
    }

    private string? ProviderName(string provider) => protocol.Providers.FirstOrDefault(p => p.Key == provider)?.Name;
    private IActionResult ProfilePage(bool openLink = false) => openLink
        ? RedirectToAction(nameof(AccountController.Profile), "Account", new { tab = "details", link = "1" })
        : RedirectToAction(nameof(AccountController.Profile), "Account", new { tab = "details" });
    private IActionResult Unavailable() => View("Unavailable", LoginUnavailable);

    private static string? CleanName(string? name)
    {
        name = name?.Trim();
        return name is { Length: >= 2 and <= 60 } && !name.Any(char.IsControl) ? name : null;
    }
}
