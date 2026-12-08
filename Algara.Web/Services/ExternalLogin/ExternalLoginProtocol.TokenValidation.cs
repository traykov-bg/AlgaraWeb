using System.IdentityModel.Tokens.Jwt;
using Microsoft.IdentityModel.Tokens;

namespace Algara.Web.Services.ExternalLogin;

public sealed partial class ExternalLoginProtocol
{
    private async Task<ExternalLoginIdentity?> ReadOpenIdIdentityAsync(HttpClient client, ProviderSettings provider,
        string identityToken, string nonce, CancellationToken ct)
    {
        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false, MaximumTokenSizeInBytes = 16 * 1024 };
        if (!handler.CanReadToken(identityToken)) return null;
        var unsigned = handler.ReadJwtToken(identityToken);
        if (unsigned.Header.Kid is not { Length: > 0 and <= 128 } kid || unsigned.Header.Alg != SecurityAlgorithms.RsaSha256)
            return null;

        var apple = provider.Display.Key == Apple;
        var key = await (apple ? appleKeys : googleKeys).FindAsync(kid, client, clock, ct);
        if (key == null) return null;
        var principal = handler.ValidateToken(identityToken, new TokenValidationParameters
        {
            RequireSignedTokens = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = key,
            TryAllIssuerSigningKeys = false,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ValidateIssuer = true,
            ValidIssuers = apple ? ["https://appleid.apple.com"] : ["https://accounts.google.com", "accounts.google.com"],
            ValidateAudience = true,
            IgnoreTrailingSlashWhenValidatingAudience = false,
            ValidAudience = provider.ClientId,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.FromMinutes(1)
        }, out var validated);
        if (validated is not JwtSecurityToken jwt || ClaimValue("nonce") != nonce) return null;

        var audiences = jwt.Audiences.ToArray();
        var parties = principal.FindAll("azp").ToArray();
        if ((audiences.Length > 1 || parties.Length > 0) && (parties.Length != 1 || parties[0].Value != provider.ClientId))
            return null;
        var issuedAt = jwt.Payload.IssuedAt;
        if (issuedAt == DateTime.MinValue || issuedAt > clock.GetUtcNow().AddMinutes(1).UtcDateTime)
            return null;
        var subject = ClaimValue("sub");
        if (!IsSubject(subject)) return null;

        var email = Bound(ClaimValue("email"), 256);
        var emailVerified = !string.IsNullOrEmpty(email) &&
            string.Equals(ClaimValue("email_verified"), "true", StringComparison.OrdinalIgnoreCase) &&
            (apple || email.EndsWith("@gmail.com", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrWhiteSpace(ClaimValue("hd")));
        return new ExternalLoginIdentity(subject!, email, emailVerified,
            Bound(ClaimValue("given_name"), 100), Bound(ClaimValue("family_name"), 100));

        string? ClaimValue(string name)
        {
            var matches = principal.FindAll(name).Take(2).ToArray();
            return matches.Length == 1 ? matches[0].Value : null;
        }
    }

    private sealed class SigningKeys(string endpoint)
    {
        private readonly SemaphoreSlim gate = new(1, 1);
        private IList<SecurityKey> keys = [];
        private DateTimeOffset expiresAt;
        private DateTimeOffset nextRefreshAt;

        public async Task<SecurityKey?> FindAsync(string keyId, HttpClient client, TimeProvider clock, CancellationToken ct)
        {
            await gate.WaitAsync(ct);
            try
            {
                var now = clock.GetUtcNow();
                var existing = Find(keyId);
                if (existing != null && now < expiresAt) return existing;
                if (existing == null && now < nextRefreshAt) return null;

                // Refresh on rotation while bounding the work caused by unknown keys.
                nextRefreshAt = now.AddMinutes(1);
                using var response = await client.GetAsync(endpoint, ct);
                if (!response.IsSuccessStatusCode) return null;
                var refreshed = new JsonWebKeySet(await response.Content.ReadAsStringAsync(ct)).GetSigningKeys();
                if (refreshed.Count == 0) return null;
                keys = refreshed;
                var cache = response.Headers.CacheControl;
                var maxAge = cache?.MaxAge ?? TimeSpan.FromMinutes(15);
                expiresAt = cache is { NoCache: true } or { NoStore: true }
                    ? now
                    : now.Add(maxAge < TimeSpan.FromHours(1) ? maxAge : TimeSpan.FromHours(1));
                return Find(keyId);
            }
            finally
            {
                gate.Release();
            }
        }

        private SecurityKey? Find(string keyId) => keys.FirstOrDefault(key => key.KeyId == keyId);
    }
}
