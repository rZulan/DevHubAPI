namespace DevHub.Infrastructure.Authentication;

public static class ExternalAuthenticationConstants
{
    public const string IntentItem = "devhub.intent";
    public const string ProviderItem = "devhub.provider";
    public const string ReturnUrlItem = "devhub.return-url";
    public const string DesktopReturnPath = "/desktop/authorize";
    public const string LinkingUserIdItem = "devhub.linking-user-id";
    public const string ProviderUsernameClaim = "devhub.provider-username";
    public const string AvatarUrlClaim = "devhub.avatar-url";
    public const string EmailVerifiedClaim = "devhub.email-verified";
}
