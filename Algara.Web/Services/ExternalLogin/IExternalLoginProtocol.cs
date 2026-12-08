namespace Algara.Web.Services.ExternalLogin;

public sealed record ExternalLoginProvider(string Key, string Name);

public sealed record ExternalLoginIdentity(string Subject, string? Email, bool EmailVerified, string? FirstName, string? LastName);

public interface IExternalLoginProtocol
{
    IReadOnlyList<ExternalLoginProvider> Providers { get; }
    Uri? GetCallbackUri(string provider);
    string CreateAuthorizationUrl(string provider, Uri redirectUri, string state, string nonce, string codeVerifier);
    Task<ExternalLoginIdentity?> RedeemAsync(string provider, Uri redirectUri, string code, string nonce, string codeVerifier,
        CancellationToken ct);
}
