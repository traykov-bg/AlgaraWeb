using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Algara.Identity.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;

namespace Algara.Web.Services.ExternalLogin;

public sealed record ExternalLoginOwner(string UserId, string SecurityStamp, string SessionId)
{
    public bool Matches(ClaimsPrincipal actor) => actor.Identity?.IsAuthenticated == true && !ExternalLoginSession.IsExternal(actor) &&
        actor.FindFirstValue(ClaimTypes.NameIdentifier) == UserId && actor.FindFirstValue("SecurityStamp") == SecurityStamp &&
        actor.FindFirstValue("SessionId") == SessionId;
}

public sealed record ExternalLoginAttempt(string Provider, string State, string Nonce, string CodeVerifier, string? ReturnUrl,
    ExternalLoginOwner? Owner);
public sealed record ExternalLoginProof(Guid GrantId, string Provider, ExternalLoginIdentity Identity, string? ReturnUrl, ExternalLoginOwner? Owner);

public sealed class ExternalLoginFlow(IDataProtectionProvider protection)
{
    private const string AttemptCookie = "__Host-AlgaraExternalAttempt";
    private const string ProofCookie = "__Host-AlgaraExternalProof";
    private static readonly TimeSpan AttemptLifetime = TimeSpan.FromMinutes(10);
    internal static readonly TimeSpan ProofLifetime = TimeSpan.FromMinutes(15);
    private readonly ITimeLimitedDataProtector attemptProtector = protection.CreateProtector("Algara.ExternalLogin.Attempt.v1").ToTimeLimitedDataProtector();
    private readonly ITimeLimitedDataProtector proofProtector = protection.CreateProtector("Algara.ExternalLogin.Proof.v1").ToTimeLimitedDataProtector();

    public ExternalLoginAttempt Begin(HttpContext context, string provider, string? returnUrl, ExternalLoginOwner? owner)
    {
        var attempt = new ExternalLoginAttempt(provider, RandomValue(), RandomValue(), RandomValue(), returnUrl, owner);
        ForgetProof(context);
        context.Response.Cookies.Append(AttemptCookie, attemptProtector.Protect(JsonSerializer.Serialize(attempt), AttemptLifetime),
            Cookie(SameSiteMode.None, AttemptLifetime));
        return attempt;
    }

    public ExternalLoginAttempt? ReadAttempt(HttpContext context, string provider, string? state)
    {
        if (state?.Length != 43 || Read<ExternalLoginAttempt>(context, AttemptCookie, attemptProtector) is not { } attempt ||
            attempt.Provider != provider || attempt.State != state) return null;
        context.Response.Cookies.Delete(AttemptCookie, Cookie(SameSiteMode.None, null));
        return attempt;
    }

    public void SetProof(HttpContext context, Guid grantId, ExternalLoginAttempt attempt, ExternalLoginIdentity identity)
    {
        var proof = new ExternalLoginProof(grantId, attempt.Provider, identity, attempt.ReturnUrl, attempt.Owner);
        context.Response.Cookies.Append(ProofCookie, proofProtector.Protect(JsonSerializer.Serialize(proof), ProofLifetime),
            Cookie(SameSiteMode.Lax, ProofLifetime));
    }

    public ExternalLoginProof? ReadProof(HttpContext context) => Read<ExternalLoginProof>(context, ProofCookie, proofProtector);

    public void ForgetProof(HttpContext context) => context.Response.Cookies.Delete(ProofCookie, Cookie(SameSiteMode.Lax, null));

    private static T? Read<T>(HttpContext context, string cookieName, ITimeLimitedDataProtector protector) where T : class
    {
        if (!context.Request.Cookies.TryGetValue(cookieName, out var value) || value.Length is 0 or > 4096) return null;
        try { return JsonSerializer.Deserialize<T>(protector.Unprotect(value)); }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException) { return null; }
    }

    private static CookieOptions Cookie(SameSiteMode sameSite, TimeSpan? maxAge) => new()
    {
        Path = "/", HttpOnly = true, Secure = true, IsEssential = true, SameSite = sameSite, MaxAge = maxAge
    };

    private static string RandomValue() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
}
