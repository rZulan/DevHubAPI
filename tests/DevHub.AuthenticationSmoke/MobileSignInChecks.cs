using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DevHub.Domain.Authentication;
using DevHub.Domain.Users;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.Tokens;

internal static class MobileSignInChecks
{
    public static async Task Run(HttpClient client, MemoryStore store, FakeMobileProvider provider, MobileTestClock clock,
        Action<string, bool> check)
    {
        var verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var account = User.CreateExternal("workshop-mobile@example.invalid", "workshop_mobile", "Mobile", "Tester", null, DateTimeOffset.UtcNow);
        var now = DateTimeOffset.UtcNow;
        account.AddExternalAccount(ExternalAccount.Create(account.Id, "google", "google-mobile", null, account.Email, null, now));
        account.AddExternalAccount(ExternalAccount.Create(account.Id, "github", "25252", null, account.Email, null, now));
        store.Add(account);

        const string google = "/api/auth/mobile/google";
        using var wrongAudience = await client.PostAsJsonAsync(google, new { challenge, idToken = provider.GoogleToken(audience: "different-app") });
        check("mobile Google rejects a token for another client", wrongAudience.StatusCode == HttpStatusCode.Unauthorized);
        using var wrongPresenter = await client.PostAsJsonAsync(google, new { challenge, idToken = provider.GoogleToken(presenter: "different-phone-app") });
        check("mobile Google rejects a token issued to another presenter", wrongPresenter.StatusCode == HttpStatusCode.Unauthorized);
        using var unverified = await client.PostAsJsonAsync(google, new { challenge, idToken = provider.GoogleToken(verified: false) });
        check("mobile Google requires a verified email", unverified.StatusCode == HttpStatusCode.Unauthorized);
        using var forged = await client.PostAsJsonAsync(google, new { challenge, idToken = provider.GoogleToken(useWrongKey: true) });
        check("mobile Google validates token signatures", forged.StatusCode == HttpStatusCode.Unauthorized);
        using var googleGrant = await client.PostAsJsonAsync(google, new { challenge, idToken = provider.GoogleToken() });
        await CheckGrant(googleGrant, "Google");

        using var start = await client.PostAsJsonAsync("/api/auth/mobile/github/start", new { challenge });
        var started = await start.Content.ReadFromJsonAsync<JsonElement>();
        check("mobile GitHub returns the phone code and hides the provider device secret", start.IsSuccessStatusCode &&
            started.GetProperty("userCode").GetString() == "TEST-CODE" &&
            !started.GetRawText().Contains("private-github-device-code", StringComparison.Ordinal));
        var key = started.GetProperty("key").GetString();
        using var early = await client.PostAsJsonAsync("/api/auth/mobile/github/poll", new { key });
        check("early mobile GitHub polling waits before contacting the provider", early.IsSuccessStatusCode && provider.PollCount == 0);
        clock.AdvanceOneSecond();
        using var pending = await client.PostAsJsonAsync("/api/auth/mobile/github/poll", new { key });
        var pendingBody = await pending.Content.ReadFromJsonAsync<JsonElement>();
        check("mobile GitHub keeps the attempt open while waiting for approval", pendingBody.GetProperty("status").GetString() == "pending" && provider.PollCount == 1);
        clock.AdvanceOneSecond();
        using var githubGrant = await client.PostAsJsonAsync("/api/auth/mobile/github/poll", new { key });
        using var retry = await client.PostAsJsonAsync("/api/auth/mobile/github/poll", new { key });
        check("mobile GitHub can retry delivery without requesting another token", provider.PollCount == 2 &&
            await retry.Content.ReadAsStringAsync() == await githubGrant.Content.ReadAsStringAsync());
        await CheckGrant(githubGrant, "GitHub");

        async Task CheckGrant(HttpResponseMessage grant, string name)
        {
            var body = await grant.Content.ReadFromJsonAsync<JsonElement>();
            var hasCode = body.TryGetProperty("code", out var grantCode) && grantCode.ValueKind == JsonValueKind.String;
            check($"mobile {name} issues a Workshop code without a provider or session token", grant.IsSuccessStatusCode && hasCode &&
                !body.GetRawText().Contains("private-github-access-token", StringComparison.Ordinal) && !grant.Headers.Contains("Set-Cookie"));
            if (!hasCode) return;

            var code = grantCode.GetString();
            using var wrongVerifier = await client.PostAsJsonAsync("/api/auth/desktop/exchange", new { code, verifier = new string('a', 43) });
            using var exchanged = await client.PostAsJsonAsync("/api/auth/desktop/exchange", new { code, verifier });
            using var replay = await client.PostAsJsonAsync("/api/auth/desktop/exchange", new { code, verifier });
            var session = await exchanged.Content.ReadFromJsonAsync<JsonElement>();
            check($"mobile {name} signs in to the linked Workshop account once with the original verifier", exchanged.IsSuccessStatusCode &&
                session.GetProperty("userId").GetGuid() == account.Id && wrongVerifier.StatusCode == HttpStatusCode.Unauthorized &&
                replay.StatusCode == HttpStatusCode.Unauthorized);
        }
    }
}

internal sealed class MobileTestClock : TimeProvider
{
    private DateTimeOffset now = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => now;
    public void AdvanceOneSecond() => now = now.AddSeconds(1);
}

internal sealed class FakeMobileProvider : HttpMessageHandler
{
    public const string IosClient = "audit-workshop-ios";
    private const string GoogleIssuer = "https://accounts.google.com";
    private readonly RSA key = RSA.Create(2048);
    private const string KeyId = "mobile-google-test";
    public int PollCount { get; private set; }

    public string GoogleToken(string audience = "audit-google-client", string presenter = IosClient, bool verified = true, bool useWrongKey = false)
    {
        using var otherKey = useWrongKey ? RSA.Create(2048) : null;
        var credentials = new SigningCredentials(new RsaSecurityKey(otherKey ?? key) { KeyId = KeyId }, SecurityAlgorithms.RsaSha256);
        var claims = new[]
        {
            new Claim("sub", "google-mobile"), new Claim("azp", presenter),
            new Claim("email", "workshop-mobile@example.invalid"), new Claim("email_verified", verified ? "true" : "false", ClaimValueTypes.Boolean)
        };
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(GoogleIssuer, audience,
            claims, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(5), credentials));
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        if (uri.Host == "accounts.google.com" && uri.AbsolutePath == "/.well-known/openid-configuration")
            return Json(new { issuer = GoogleIssuer, jwks_uri = $"{GoogleIssuer}/test-jwks" });
        if (uri.Host == "accounts.google.com" && uri.AbsolutePath == "/test-jwks")
        {
            var publicKey = key.ExportParameters(false);
            return Json(new { keys = new[] { new { kty = "RSA", kid = KeyId, use = "sig", alg = "RS256",
                n = Base64UrlEncoder.Encode(publicKey.Modulus), e = Base64UrlEncoder.Encode(publicKey.Exponent) } } });
        }
        if (uri.Host == "github.com" && request.Method == HttpMethod.Post)
        {
            var fields = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken));
            if (uri.AbsolutePath == "/login/device/code" && fields["scope"] == "read:user user:email")
                return Json(new { device_code = "private-github-device-code", user_code = "TEST-CODE",
                    verification_uri = "https://github.com/login/device", interval = 1, expires_in = 60 });
            if (uri.AbsolutePath == "/login/oauth/access_token" && fields["device_code"] == "private-github-device-code" &&
                fields["grant_type"] == "urn:ietf:params:oauth:grant-type:device_code")
                return ++PollCount == 1 ? Json(new { error = "authorization_pending" }) : Json(new { access_token = "private-github-access-token" });
        }
        if (uri.Host == "api.github.com" && request.Headers.Authorization?.Parameter == "private-github-access-token")
        {
            if (uri.AbsolutePath == "/user") return Json(new { id = 25252, login = "mobile-test" });
            if (uri.AbsolutePath == "/user/emails") return Json(new[] { new { email = "workshop-mobile@example.invalid", primary = true, verified = true } });
        }
        throw new InvalidOperationException("Unexpected mobile OAuth provider request.");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) key.Dispose();
        base.Dispose(disposing);
    }

    private static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
}
