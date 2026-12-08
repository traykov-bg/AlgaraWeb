using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Algara.Web.Services.ExternalLogin;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;

namespace Algara.UnitTests.Services;

public sealed class ExternalLoginProtocolTests
{
    private const string Nonce = "fixture-nonce";
    private const string Subject = "fixture-provider-user";
    private const string Verifier = "9YSjGvskRHXjJ3yQYYkXHA_vj4H1bfygavQ2bk4YElA";
    private static readonly Uri GoogleCallback = new("https://algara.example.test/Account/ExternalCallback/google");
    private static readonly Uri FacebookCallback = new("https://algara.example.test/Account/ExternalCallback/facebook");
    private static readonly Uri AppleCallback = new("https://algara.example.test/Account/ExternalCallback/apple");

    [Theory]
    [InlineData("http://algara.example.test")]
    [InlineData("https://algara.example.test/foreign/path")]
    [InlineData("https://user@algara.example.test")]
    public void InsecureOrNonOriginConfigurationDoesNotEnableProviders(string origin)
    {
        var client = Protocol(_ => throw new InvalidOperationException(), origin: origin);
        Assert.Empty(client.Providers);
        Assert.Null(client.GetCallbackUri("google"));
    }

    [Fact]
    public async Task GoogleStartsWithBoundCallbackStateNonceAndPkce()
    {
        var client = Protocol(_ => throw new InvalidOperationException());
        Assert.Equal(GoogleCallback, client.GetCallbackUri("google"));
        Assert.Null(client.GetCallbackUri("apple"));
        Assert.Null(client.GetCallbackUri("unexpected"));

        var url = new Uri(client.CreateAuthorizationUrl("google", GoogleCallback, "fixture-state", Nonce, Verifier));
        var query = QueryHelpers.ParseQuery(url.Query);
        Assert.Equal("https://accounts.google.com/o/oauth2/v2/auth", url.GetLeftPart(UriPartial.Path));
        Assert.Equal(GoogleCallback.AbsoluteUri, query["redirect_uri"].ToString());
        Assert.Equal("fixture-state", query["state"].ToString());
        Assert.Equal(Nonce, query["nonce"].ToString());
        Assert.Equal("S256", query["code_challenge_method"].ToString());
        Assert.Equal(WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(Verifier))), query["code_challenge"].ToString());

        var foreignCallback = new Uri("https://other.example.test/Account/ExternalCallback/google");
        Assert.Throws<InvalidOperationException>(() => client.CreateAuthorizationUrl("google", foreignCallback, "fixture-state", Nonce, Verifier));
        Assert.Null(await client.RedeemAsync("google", foreignCallback, "fixture-code", Nonce, Verifier, default));
    }

    [Theory]
    [InlineData("customer@gmail.com", null, true)]
    [InlineData("customer@example.test", "example.test", true)]
    [InlineData("customer@example.test", null, false)]
    [InlineData(null, null, false)]
    public async Task GoogleTrustsOnlyCurrentEvidenceOfMailboxOwnership(string? email, string? hostedDomain, bool verified)
    {
        using var signer = RSA.Create(2048);
        var token = SignedToken(signer, "https://accounts.google.com", "google-client", Nonce, email, hostedDomain);
        var protocol = Protocol(request =>
        {
            if (request.RequestUri!.Host == "www.googleapis.com") return Json(Keys(signer));
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://oauth2.googleapis.com/token", request.RequestUri.AbsoluteUri);
            var form = ReadForm(request);
            Assert.Equal(Verifier, form["code_verifier"].ToString());
            Assert.Equal("fixture-code", form["code"].ToString());
            Assert.Equal(GoogleCallback.AbsoluteUri, form["redirect_uri"].ToString());
            return Json(new { id_token = token });
        });

        var identity = await protocol.RedeemAsync("google", GoogleCallback, "fixture-code", Nonce, Verifier, default);
        Assert.Equal(new ExternalLoginIdentity(Subject, email, verified, "First", "Last"), identity);
    }

    [Theory]
    [InlineData("nonce")]
    [InlineData("issuer")]
    [InlineData("audience")]
    [InlineData("signing-key")]
    [InlineData("expired")]
    public async Task GoogleRejectsCredentialsOutsideTheAuthorizationRequest(string changed)
    {
        using var signer = RSA.Create(2048);
        using var differentSigner = RSA.Create(2048);
        var token = SignedToken(changed == "signing-key" ? differentSigner : signer,
            changed == "issuer" ? "https://other.example.test" : "https://accounts.google.com",
            changed == "audience" ? "other-client" : "google-client",
            changed == "nonce" ? "other-nonce" : Nonce, "customer@gmail.com", expired: changed == "expired");
        var protocol = Protocol(request => request.RequestUri!.Host == "www.googleapis.com"
            ? Json(Keys(signer)) : Json(new { id_token = token }));
        Assert.Null(await protocol.RedeemAsync("google", GoogleCallback, "fixture-code", Nonce, Verifier, default));
    }

    [Fact]
    public async Task AppleExchangesCodeUsingAnEs256ClientAssertionAndValidatesProviderIdentity()
    {
        using var applePrivateKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var providerSigner = RSA.Create(2048);
        const string appleClient = "test.example.service";
        const string appleEmail = "relay@privaterelay.appleid.com";
        var token = SignedToken(providerSigner, "https://appleid.apple.com", appleClient, Nonce, appleEmail,
            verificationAsString: true);
        var protocol = Protocol(request =>
        {
            Assert.Equal("appleid.apple.com", request.RequestUri!.Host);
            if (request.RequestUri.AbsolutePath == "/auth/keys") return Json(Keys(providerSigner));

            Assert.Equal(HttpMethod.Post, request.Method);
            var values = ReadForm(request);
            var clientSecret = values["client_secret"].ToString().Split('.');
            Assert.Equal(3, clientSecret.Length);
            Assert.True(applePrivateKey.VerifyData(Encoding.ASCII.GetBytes($"{clientSecret[0]}.{clientSecret[1]}"),
                WebEncoders.Base64UrlDecode(clientSecret[2]), HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
            using var claims = JsonDocument.Parse(WebEncoders.Base64UrlDecode(clientSecret[1]));
            Assert.Equal("ABCDE12345", claims.RootElement.GetProperty("iss").GetString());
            Assert.Equal("https://appleid.apple.com", claims.RootElement.GetProperty("aud").GetString());
            Assert.Equal(appleClient, claims.RootElement.GetProperty("sub").GetString());
            Assert.Equal(300, claims.RootElement.GetProperty("exp").GetInt64() - claims.RootElement.GetProperty("iat").GetInt64());
            Assert.Equal(AppleCallback.AbsoluteUri, values["redirect_uri"].ToString());
            return Json(new { id_token = token });
        }, applePrivateKey);
        var url = new Uri(protocol.CreateAuthorizationUrl("apple", AppleCallback, "fixture-state", Nonce, Verifier));
        var query = QueryHelpers.ParseQuery(url.Query);
        Assert.Equal("form_post", query["response_mode"].ToString());
        Assert.Equal(Nonce, query["nonce"].ToString());
        Assert.Equal(new ExternalLoginIdentity(Subject, appleEmail, true, "First", "Last"),
            await protocol.RedeemAsync("apple", AppleCallback, "fixture-code", Nonce, Verifier, default));
    }

    [Theory]
    [InlineData("123456789", true, Subject, true)]
    [InlineData("987654321", true, Subject, false)]
    [InlineData("123456789", false, Subject, false)]
    [InlineData("123456789", true, "other-subject", false)]
    public async Task FacebookRequiresThisAppsValidUserTokenAndTheMatchingProfile(string appId, bool valid,
        string profileId, bool expected)
    {
        var protocol = Protocol(request =>
        {
            Assert.Equal("graph.facebook.com", request.RequestUri!.Host);
            return request.RequestUri.AbsolutePath switch
            {
                "/v24.0/oauth/access_token" => Json(new { access_token = "fixture-facebook-token" }),
                "/v24.0/debug_token" => Json(new { data = new { app_id = appId, type = "USER", is_valid = valid, user_id = Subject } }),
                "/v24.0/me" => Json(new { id = profileId, email = "customer@example.test", first_name = "First", last_name = "Last" }),
                _ => throw new InvalidOperationException()
            };
        });

        var identity = await protocol.RedeemAsync("facebook", FacebookCallback, "fixture-code", Nonce, Verifier, default);
        Assert.Equal(expected ? new ExternalLoginIdentity(Subject, "customer@example.test", false, "First", "Last") : null, identity);
    }

    private static ExternalLoginProtocol Protocol(Func<HttpRequestMessage, HttpResponseMessage> respond, ECDsa? appleKey = null,
        string origin = "https://algara.example.test")
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ExternalLogin:PublicOrigin"] = origin,
            ["ExternalLogin:Google:ClientId"] = "google-client",
            ["ExternalLogin:Google:ClientSecret"] = "fixture-google-secret",
            ["ExternalLogin:Facebook:ClientId"] = "123456789",
            ["ExternalLogin:Facebook:ClientSecret"] = "fixture-facebook-secret",
            ["ExternalLogin:Apple:ClientId"] = "test.example.service",
            ["ExternalLogin:Apple:TeamId"] = "ABCDE12345",
            ["ExternalLogin:Apple:KeyId"] = "FGHIJ67890",
            ["ExternalLogin:Apple:PrivateKeyPem"] = appleKey?.ExportPkcs8PrivateKeyPem()
        }).Build();
        return new ExternalLoginProtocol(configuration, new BackchannelFactory(respond), TimeProvider.System);
    }

    private static Dictionary<string, Microsoft.Extensions.Primitives.StringValues> ReadForm(HttpRequestMessage request)
        => QueryHelpers.ParseQuery(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());

    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    private static object Keys(RSA rsa)
    {
        var parameters = rsa.ExportParameters(false);
        return new { keys = new[] { new
        {
            kty = "RSA", kid = "fixture-rsa", use = "sig", alg = "RS256",
            n = WebEncoders.Base64UrlEncode(parameters.Modulus!), e = WebEncoders.Base64UrlEncode(parameters.Exponent!)
        } } };
    }

    private static string SignedToken(RSA signer, string issuer, string audience, string nonce, string? email, string? hostedDomain = null,
        bool expired = false, bool verificationAsString = false)
    {
        var now = DateTime.UtcNow;
        var key = new RsaSecurityKey(signer) { KeyId = "fixture-rsa" };
        var claims = new List<Claim>
        {
            new("sub", Subject), new("nonce", nonce), new("given_name", "First"), new("family_name", "Last")
        };
        if (email != null)
        {
            claims.Add(new Claim("email", email));
            claims.Add(new Claim("email_verified", "true", verificationAsString ? ClaimValueTypes.String : ClaimValueTypes.Boolean));
        }
        if (hostedDomain != null) claims.Add(new Claim("hd", hostedDomain));
        var token = new JwtSecurityToken(new JwtHeader(new SigningCredentials(key, SecurityAlgorithms.RsaSha256)),
            new JwtPayload(issuer, audience, claims, now.AddMinutes(-20), now.AddMinutes(expired ? -5 : 10), now.AddMinutes(-2)));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private sealed class BackchannelFactory(Func<HttpRequestMessage, HttpResponseMessage> respond) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Backchannel(respond));
    }

    private sealed class Backchannel(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }
}
