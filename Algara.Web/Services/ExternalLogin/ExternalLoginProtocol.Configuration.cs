using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;

namespace Algara.Web.Services.ExternalLogin;

public sealed partial class ExternalLoginProtocol
{
    private static Uri? ParsePublicOrigin(string? input)
    {
        var value = input?.Trim();
        return value is { Length: > 0 and <= 2048 } && !value.Contains('\\') && !value.Any(char.IsControl) &&
            Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host.Length > 0 &&
            uri.AbsolutePath == "/" && uri.Query.Length == 0 && uri.Fragment.Length == 0 && uri.UserInfo.Length == 0
            ? new Uri(uri.GetLeftPart(UriPartial.Authority))
            : null;
    }

    private void AddOAuthProvider(IConfiguration root, ExternalLoginProvider provider)
    {
        var key = provider.Key;
        var section = root.GetSection(provider.Name);
        var clientId = Bound(section["ClientId"], 256);
        var secret = Bound(section["ClientSecret"], 4096);
        if (string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(secret)) return;
        if (key == Facebook && (!clientId.All(char.IsAsciiDigit) || !IsBearerValue(secret))) return;
        var graphVersion = section["GraphVersion"] ?? "v24.0";
        if (key == Facebook && !Regex.IsMatch(graphVersion, @"\Av[1-9][0-9]{0,2}\.0\z", RegexOptions.CultureInvariant))
            return;

        settings.Add(key, new ProviderSettings(provider, clientId)
        {
            ClientSecret = secret,
            GraphVersion = graphVersion
        });
    }

    private void AddAppleProvider(IConfiguration root)
    {
        var section = root.GetSection(AppleProvider.Name);
        var clientId = Bound(section["ClientId"], 256);
        var teamId = Bound(section["TeamId"], 10);
        var keyId = Bound(section["KeyId"], 10);
        var keyPem = section["PrivateKeyPem"]?.Replace("\\n", "\n", StringComparison.Ordinal).Trim();
        if (string.IsNullOrEmpty(clientId) || !IsAppleIdentifier(teamId) || !IsAppleIdentifier(keyId) ||
            keyPem is not { Length: > 0 and <= 4096 } || !keyPem.StartsWith("-----BEGIN PRIVATE KEY-----", StringComparison.Ordinal))
            return;

        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(keyPem);
            if (ecdsa.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7") return;
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            return;
        }

        settings.Add(Apple, new ProviderSettings(AppleProvider, clientId)
        {
            TeamId = teamId,
            KeyId = keyId,
            PrivateKeyPem = keyPem
        });
    }

    private static bool IsAppleIdentifier(string? value) => value is { Length: 10 } &&
        value.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c));

    private static string CreateAppleClientSecret(ProviderSettings provider, DateTimeOffset now)
    {
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(provider.PrivateKeyPem!);
        var header = WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(new { alg = "ES256", kid = provider.KeyId }));
        var payload = WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(new
        {
            iss = provider.TeamId,
            iat = now.ToUnixTimeSeconds(),
            exp = now.AddMinutes(5).ToUnixTimeSeconds(),
            aud = "https://appleid.apple.com",
            sub = provider.ClientId
        }));
        var signingInput = $"{header}.{payload}";
        var signature = ecdsa.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"{signingInput}.{WebEncoders.Base64UrlEncode(signature)}";
    }

    // Keep credentials out of generated record diagnostics.
    private sealed class ProviderSettings(ExternalLoginProvider display, string clientId)
    {
        public ExternalLoginProvider Display { get; } = display;
        public string ClientId { get; } = clientId;
        public string? ClientSecret { get; init; }
        public string? GraphVersion { get; init; }
        public string? TeamId { get; init; }
        public string? KeyId { get; init; }
        public string? PrivateKeyPem { get; init; }
    }
}

public static class ExternalLoginProtocolRegistration
{
    public static IServiceCollection AddExternalLoginProtocol(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpClient(ExternalLoginProtocol.BackchannelName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(12);
            client.MaxResponseContentBufferSize = 1024 * 1024;
        }).RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false
        });
        services.AddSingleton<IExternalLoginProtocol>(sp => new ExternalLoginProtocol(configuration,
            sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<TimeProvider>()));
        return services;
    }
}
