using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;

namespace DevHub.Infrastructure.Authentication;

public static class GitHubSignInProfile
{
    public static async Task AddClaimsAsync(HttpClient client, string userEndpoint, string accessToken,
        ClaimsIdentity identity, CancellationToken cancellationToken)
    {
        using var profile = await GetAsync(client, userEndpoint, accessToken, cancellationToken);
        using var emails = await GetAsync(client, "https://api.github.com/user/emails", accessToken, cancellationToken);
        var user = profile.RootElement;
        var providerUserId = user.GetProperty("id").GetInt64().ToString(CultureInfo.InvariantCulture);
        var login = ReadString(user, "login");
        var email = emails.RootElement.EnumerateArray()
            .Where(item => item.TryGetProperty("verified", out var verified) && verified.ValueKind == JsonValueKind.True)
            .OrderByDescending(item => item.TryGetProperty("primary", out var primary) && primary.ValueKind == JsonValueKind.True)
            .Select(item => ReadString(item, "email"))
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

        identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, providerUserId));
        identity.AddClaim(new Claim(ClaimTypes.Name, ReadString(user, "name") ?? login ?? providerUserId));
        AddClaim(identity, ExternalAuthenticationConstants.ProviderUsernameClaim, login);
        AddClaim(identity, ExternalAuthenticationConstants.AvatarUrlClaim, ReadString(user, "avatar_url"));
        if (!string.IsNullOrWhiteSpace(email))
        {
            identity.AddClaim(new Claim(ClaimTypes.Email, email));
            identity.AddClaim(new Claim(ExternalAuthenticationConstants.EmailVerifiedClaim, bool.TrueString));
        }
    }

    private static async Task<JsonDocument> GetAsync(HttpClient client, string endpoint, string accessToken,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.UserAgent.ParseAdd("Zhimera");
        using var response = await client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static void AddClaim(ClaimsIdentity identity, string type, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            identity.AddClaim(new Claim(type, value));
    }
}
