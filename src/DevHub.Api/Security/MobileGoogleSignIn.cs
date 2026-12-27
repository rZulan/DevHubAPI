using System.Security.Claims;
using DevHub.Infrastructure.Authentication;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace DevHub.Api.Security;

public sealed class MobileGoogleSignIn(IConfiguration configuration, IHttpClientFactory httpClients)
{
    private const string MetadataAddress = "https://accounts.google.com/.well-known/openid-configuration";
    private readonly ConfigurationManager<OpenIdConnectConfiguration> discovery = new(MetadataAddress,
        new OpenIdConnectConfigurationRetriever(), new HttpDocumentRetriever(httpClients.CreateClient("mobile-oauth")));
    private readonly JsonWebTokenHandler tokens = new() { MapInboundClaims = false, MaximumTokenSizeInBytes = 8192 };

    public string? IosClientId => configuration["Authentication:Google:MobileIosClientId"];
    public string? WebClientId => configuration["Authentication:Google:ClientId"];
    public bool IsConfigured => !string.IsNullOrWhiteSpace(IosClientId) && !string.IsNullOrWhiteSpace(WebClientId);

    public async Task<ClaimsPrincipal?> ValidateAsync(string idToken, CancellationToken cancellationToken)
    {
        if (!tokens.CanReadToken(idToken))
            return null;

        var metadata = await discovery.GetConfigurationAsync(cancellationToken);
        var result = await tokens.ValidateTokenAsync(idToken, new TokenValidationParameters
        {
            IssuerSigningKeys = metadata.SigningKeys,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ValidIssuers = ["accounts.google.com", "https://accounts.google.com"],
            ValidAudience = WebClientId,
            IgnoreTrailingSlashWhenValidatingAudience = false,
            ClockSkew = TimeSpan.FromMinutes(1)
        });
        if (!result.IsValid)
        {
            if (result.Exception is SecurityTokenSignatureKeyNotFoundException)
                discovery.RequestRefresh();
            return null;
        }

        var payload = result.ClaimsIdentity;
        var presenter = payload.FindFirst("azp")?.Value;
        if (presenter is not null && presenter != IosClientId && presenter != WebClientId)
            return null;

        var identity = new ClaimsIdentity();
        CopyClaim("sub", ClaimTypes.NameIdentifier);
        CopyClaim("email", ClaimTypes.Email);
        CopyClaim("email_verified", ExternalAuthenticationConstants.EmailVerifiedClaim);
        CopyClaim("name", ClaimTypes.Name);
        CopyClaim("given_name", ClaimTypes.GivenName);
        CopyClaim("family_name", ClaimTypes.Surname);
        CopyClaim("picture", ExternalAuthenticationConstants.AvatarUrlClaim);
        return new ClaimsPrincipal(identity);

        void CopyClaim(string source, string destination)
        {
            if (payload.FindFirst(source)?.Value is { Length: > 0 } value)
                identity.AddClaim(new Claim(destination, value));
        }
    }
}
