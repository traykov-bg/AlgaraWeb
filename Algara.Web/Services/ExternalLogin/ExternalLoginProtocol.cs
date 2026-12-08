using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.Tokens;

namespace Algara.Web.Services.ExternalLogin;

public sealed partial class ExternalLoginProtocol : IExternalLoginProtocol
{
    private const string Google = "google";
    private const string Facebook = "facebook";
    private const string Apple = "apple";
    internal const string BackchannelName = "Algara.ExternalLogin";
    private static readonly ExternalLoginProvider GoogleProvider = new(Google, "Google");
    private static readonly ExternalLoginProvider FacebookProvider = new(Facebook, "Facebook");
    private static readonly ExternalLoginProvider AppleProvider = new(Apple, "Apple");
    internal static IReadOnlyList<ExternalLoginProvider> SupportedProviders { get; } =
        Array.AsReadOnly(new[] { GoogleProvider, FacebookProvider, AppleProvider });

    private readonly Dictionary<string, ProviderSettings> settings = new(StringComparer.Ordinal);
    private readonly Uri? publicOrigin;
    private readonly IHttpClientFactory clients;
    private readonly TimeProvider clock;
    private readonly SigningKeys googleKeys = new("https://www.googleapis.com/oauth2/v3/certs");
    private readonly SigningKeys appleKeys = new("https://appleid.apple.com/auth/keys");

    public ExternalLoginProtocol(IConfiguration configuration, IHttpClientFactory clients, TimeProvider clock)
    {
        this.clients = clients;
        this.clock = clock;
        var section = configuration.GetSection("ExternalLogin");
        publicOrigin = ParsePublicOrigin(section["PublicOrigin"]);
        if (publicOrigin != null)
        {
            AddOAuthProvider(section, GoogleProvider);
            AddOAuthProvider(section, FacebookProvider);
            AddAppleProvider(section);
        }
        Providers = Array.AsReadOnly(settings.Values.Select(provider => provider.Display).ToArray());
    }

    public IReadOnlyList<ExternalLoginProvider> Providers { get; }

    public Uri? GetCallbackUri(string provider) => settings.ContainsKey(provider)
        ? new Uri(publicOrigin!, $"/Account/ExternalCallback/{provider}")
        : null;

    public string CreateAuthorizationUrl(string provider, Uri redirectUri, string state, string nonce, string codeVerifier)
    {
        if (!TryResolve(provider, redirectUri, out var option) || !IsProtocolValue(state) ||
            (provider != Facebook && !IsProtocolValue(nonce)) || (provider == Google && !IsPkceVerifier(codeVerifier)))
            throw new InvalidOperationException("The external sign-in request could not be started.");

        var parameters = new Dictionary<string, string?>
        {
            ["client_id"] = option.ClientId,
            ["redirect_uri"] = redirectUri.AbsoluteUri,
            ["state"] = state,
            ["response_type"] = "code"
        };
        switch (provider)
        {
            case Google:
                parameters["scope"] = "openid email profile";
                parameters["nonce"] = nonce;
                parameters["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));
                parameters["code_challenge_method"] = "S256";
                return QueryHelpers.AddQueryString("https://accounts.google.com/o/oauth2/v2/auth", parameters);
            case Apple:
                parameters["scope"] = "email";
                parameters["nonce"] = nonce;
                parameters["response_mode"] = "form_post";
                return QueryHelpers.AddQueryString("https://appleid.apple.com/auth/authorize", parameters);
            default:
                parameters["scope"] = "public_profile,email";
                return QueryHelpers.AddQueryString($"https://www.facebook.com/{option.GraphVersion}/dialog/oauth", parameters);
        }
    }

    public async Task<ExternalLoginIdentity?> RedeemAsync(string provider, Uri redirectUri, string code, string nonce,
        string codeVerifier, CancellationToken ct)
    {
        if (!TryResolve(provider, redirectUri, out var option) || string.IsNullOrWhiteSpace(code) ||
            code.Length > 4096 || code.Any(char.IsControl) ||
            (provider != Facebook && !IsProtocolValue(nonce)) || (provider == Google && !IsPkceVerifier(codeVerifier)))
            return null;

        try
        {
            using var backchannel = clients.CreateClient(BackchannelName);
            var parameters = new Dictionary<string, string>
            {
                ["client_id"] = option.ClientId,
                ["client_secret"] = provider == Apple ? CreateAppleClientSecret(option, clock.GetUtcNow()) : option.ClientSecret!,
                ["redirect_uri"] = redirectUri.AbsoluteUri,
                ["code"] = code,
                ["grant_type"] = "authorization_code"
            };
            if (provider == Google) parameters["code_verifier"] = codeVerifier;
            using var request = new HttpRequestMessage(HttpMethod.Post, TokenEndpoint(option))
            {
                Content = new FormUrlEncodedContent(parameters)
            };
            using var response = await ReadJsonAsync(backchannel, request, ct);
            if (response == null) return null;

            if (provider == Facebook)
            {
                var accessToken = ReadString(response.RootElement, "access_token");
                return IsBearerValue(accessToken) ? await ReadFacebookIdentityAsync(backchannel, option, accessToken!, ct) : null;
            }

            var identityToken = ReadString(response.RootElement, "id_token");
            return identityToken == null ? null : await ReadOpenIdIdentityAsync(backchannel, option, identityToken, nonce, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or SecurityTokenException or
            CryptographicException or FormatException or ArgumentException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private static async Task<ExternalLoginIdentity?> ReadFacebookIdentityAsync(HttpClient client, ProviderSettings provider,
        string accessToken, CancellationToken ct)
    {
        var appToken = $"{provider.ClientId}|{provider.ClientSecret}";
        var graph = $"https://graph.facebook.com/{provider.GraphVersion}";
        var debugUrl = QueryHelpers.AddQueryString($"{graph}/debug_token", new Dictionary<string, string?>
        {
            ["input_token"] = accessToken,
            ["appsecret_proof"] = FacebookProof(appToken, provider.ClientSecret!)
        });
        using var debugRequest = new HttpRequestMessage(HttpMethod.Get, debugUrl);
        debugRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", appToken);
        using var debugResponse = await ReadJsonAsync(client, debugRequest, ct);
        if (debugResponse == null) return null;
        var data = ReadProperty(debugResponse.RootElement, "data");
        var subject = ReadString(data, "user_id");
        if (!IsSubject(subject) || ReadProperty(data, "is_valid").ValueKind != JsonValueKind.True ||
            ReadString(data, "type") != "USER" || ReadString(data, "app_id") != provider.ClientId)
            return null;

        var profileUrl = QueryHelpers.AddQueryString($"{graph}/me", new Dictionary<string, string?>
        {
            ["fields"] = "id,email,first_name,last_name",
            ["appsecret_proof"] = FacebookProof(accessToken, provider.ClientSecret!)
        });
        using var profileRequest = new HttpRequestMessage(HttpMethod.Get, profileUrl);
        profileRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var profile = await ReadJsonAsync(client, profileRequest, ct);
        if (profile == null || ReadString(profile.RootElement, "id") != subject) return null;

        // Graph may provide a suggested mailbox, never evidence of ownership for Algara.
        return new ExternalLoginIdentity(subject!, Bound(ReadString(profile.RootElement, "email"), 256), false,
            Bound(ReadString(profile.RootElement, "first_name"), 100), Bound(ReadString(profile.RootElement, "last_name"), 100));
    }

    private static string FacebookProof(string token, string secret)
        => Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(token)));

    private bool TryResolve(string provider, Uri redirectUri, out ProviderSettings option)
    {
        if (settings.TryGetValue(provider, out var candidate) && redirectUri.IsAbsoluteUri &&
            string.Equals(GetCallbackUri(provider)!.AbsoluteUri, redirectUri.AbsoluteUri, StringComparison.Ordinal))
        {
            option = candidate;
            return true;
        }
        option = null!;
        return false;
    }

    private static string TokenEndpoint(ProviderSettings option) => option.Display.Key switch
    {
        Google => "https://oauth2.googleapis.com/token",
        Apple => "https://appleid.apple.com/auth/token",
        _ => $"https://graph.facebook.com/{option.GraphVersion}/oauth/access_token"
    };

    private static async Task<JsonDocument?> ReadJsonAsync(HttpClient client, HttpRequestMessage request, CancellationToken ct)
    {
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) return null;
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    private static JsonElement ReadProperty(JsonElement source, string key)
        => source.ValueKind == JsonValueKind.Object && source.TryGetProperty(key, out var value) ? value : default;

    private static string? ReadString(JsonElement source, string key)
        => ReadProperty(source, key) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static string? Bound(string? value, int maxLength)
        => value is { Length: > 0 } && value.Length <= maxLength && !value.Any(char.IsControl) ? value.Trim() : null;

    private static bool IsSubject(string? value) => value is { Length: > 0 and <= 255 } &&
        !value.Any(c => char.IsControl(c) || char.IsWhiteSpace(c));

    private static bool IsProtocolValue(string value) => value.Length is > 0 and <= 4096 && !value.Any(char.IsControl);

    private static bool IsBearerValue(string? value) => value is { Length: > 0 and <= 4096 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '~' or '+' or '/' or '=');

    private static bool IsPkceVerifier(string value) => value.Length is >= 43 and <= 128 &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '~');
}
