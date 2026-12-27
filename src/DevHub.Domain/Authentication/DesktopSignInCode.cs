namespace DevHub.Domain.Authentication;

public sealed record DesktopSignInCode(
    string CodeHash,
    string Challenge,
    Guid UserId,
    DateTimeOffset ExpiresAtUtc);
