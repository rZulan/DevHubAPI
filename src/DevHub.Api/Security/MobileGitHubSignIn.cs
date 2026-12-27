using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using DevHub.Infrastructure.Authentication;
using Microsoft.Extensions.Caching.Memory;

namespace DevHub.Api.Security;

public sealed class MobileGitHubSignIn(IConfiguration configuration, IHttpClientFactory httpClients, TimeProvider clock) : IDisposable
{
    private const string DeviceEndpoint = "https://github.com/login/device/code";
    private const string DeviceVerificationPage = "https://github.com/login/device";
    private const string TokenEndpoint = "https://github.com/login/oauth/access_token";
    private readonly MemoryCache attempts = new(new MemoryCacheOptions { SizeLimit = 512 });

    public async Task<DeviceSignIn?> StartAsync(string challenge, CancellationToken cancellationToken)
    {
        var clientId = configuration["Authentication:GitHub:ClientId"];
        if (string.IsNullOrWhiteSpace(clientId))
            return null;

        using var client = httpClients.CreateClient("mobile-oauth");
        using var reply = await PostAsync(client, DeviceEndpoint,
            new() { ["client_id"] = clientId, ["scope"] = "read:user user:email" }, cancellationToken);
        var body = reply.RootElement;
        var deviceCode = ReadString(body, "device_code");
        var userCode = ReadString(body, "user_code");
        if (deviceCode is not { Length: > 0 and <= 256 } || userCode is not { Length: 9 } ||
            ReadString(body, "verification_uri") != DeviceVerificationPage ||
            !body.TryGetProperty("interval", out var interval) || !interval.TryGetInt32(out var seconds) || seconds is < 1 or > 60 ||
            !body.TryGetProperty("expires_in", out var lifetime) || !lifetime.TryGetInt32(out var expiresIn) || expiresIn is < 1 or > 900)
            return null;

        var now = clock.GetUtcNow();
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var expires = now.AddSeconds(expiresIn);
        attempts.Set(key, new Attempt(clientId, deviceCode, challenge, expires, seconds, now.AddSeconds(seconds)),
            new MemoryCacheEntryOptions { AbsoluteExpiration = expires, Size = 1 });
        return new DeviceSignIn(key, userCode, DeviceVerificationPage, expiresIn, seconds);
    }

    public async Task<DevicePoll> PollAsync(string key, Func<ClaimsPrincipal, string, Task<DevicePoll>> authorize,
        CancellationToken cancellationToken)
    {
        if (!attempts.TryGetValue<Attempt>(key, out var attempt) || attempt is null || attempt.Expires <= clock.GetUtcNow())
            return new("expired");
        if (!await attempt.Gate.WaitAsync(0, cancellationToken))
            return new("pending", RetryAfter: 5);

        try
        {
            if (attempt.Completed is not null)
                return attempt.Completed;

            var now = clock.GetUtcNow();
            if (attempt.NextPoll > now)
                return new("pending", RetryAfter: (int)Math.Ceiling((attempt.NextPoll - now).TotalSeconds));

            using var client = httpClients.CreateClient("mobile-oauth");
            attempt.NextPoll = now.AddSeconds(attempt.Interval);
            if (attempt.AccessToken is null)
            {
                using var reply = await PostAsync(client, TokenEndpoint, new()
                {
                    ["client_id"] = attempt.ClientId,
                    ["device_code"] = attempt.DeviceCode,
                    ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code"
                }, cancellationToken);

                switch (ReadString(reply.RootElement, "error"))
                {
                    case "authorization_pending": return new("pending", RetryAfter: attempt.Interval);
                    case "slow_down":
                        attempt.Interval += 5;
                        attempt.NextPoll = clock.GetUtcNow().AddSeconds(attempt.Interval);
                        return new("pending", RetryAfter: attempt.Interval);
                    case "access_denied": return attempt.Completed = new("denied");
                    case "expired_token": return attempt.Completed = new("expired");
                    case not null: return attempt.Completed = new("unavailable");
                }

                attempt.AccessToken = ReadString(reply.RootElement, "access_token");
                if (string.IsNullOrWhiteSpace(attempt.AccessToken))
                    return attempt.Completed = new("unavailable");
            }

            var identity = new ClaimsIdentity();
            await GitHubSignInProfile.AddClaimsAsync(client, "https://api.github.com/user", attempt.AccessToken, identity, cancellationToken);
            attempt.Completed = await authorize(new ClaimsPrincipal(identity), attempt.Challenge);
            attempt.AccessToken = null;
            return attempt.Completed;
        }
        finally
        {
            attempt.Gate.Release();
        }
    }

    public sealed record DeviceSignIn(string Key, string UserCode, string VerificationUri, int ExpiresIn, int RetryAfter);
    public sealed record DevicePoll(string Status, string? Code = null, int? RetryAfter = null);

    private static async Task<JsonDocument> PostAsync(HttpClient client, string endpoint,
        Dictionary<string, string> fields, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await client.SendAsync(request, cancellationToken);
        if (response.StatusCode is not (HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.NotFound))
            response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    public void Dispose() => attempts.Dispose();

    private sealed class Attempt(string clientId, string deviceCode, string challenge, DateTimeOffset expires, int interval, DateTimeOffset nextPoll)
    {
        public string ClientId { get; } = clientId;
        public string DeviceCode { get; } = deviceCode;
        public string Challenge { get; } = challenge;
        public DateTimeOffset Expires { get; } = expires;
        public int Interval { get; set; } = interval;
        public DateTimeOffset NextPoll { get; set; } = nextPoll;
        public string? AccessToken { get; set; }
        public DevicePoll? Completed { get; set; }
        public SemaphoreSlim Gate { get; } = new(1, 1);
    }
}
