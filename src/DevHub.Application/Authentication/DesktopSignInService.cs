using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using DevHub.Application.Abstractions.Authentication;
using DevHub.Application.Abstractions.Persistence;
using DevHub.Domain.Authentication;

namespace DevHub.Application.Authentication;

public sealed class DesktopSignInService(
    IDesktopSignInCodeRepository codes,
    IUserRepository users,
    IRefreshTokenRepository refreshTokens,
    IUnitOfWork unitOfWork,
    IJwtTokenGenerator jwtTokens,
    IRefreshTokenService refreshTokenService,
    TimeProvider clock)
{
    public async Task<string?> AuthorizeAsync(Guid userId, string? challenge, CancellationToken cancellationToken)
    {
        if (!IsChallengeValid(challenge) || await users.GetByIdAsync(userId, cancellationToken) is null)
            return null;

        var now = clock.GetUtcNow();
        var code = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        await codes.DeleteExpiredAsync(now, cancellationToken);
        codes.Add(new DesktopSignInCode(HashCode(code), challenge!, userId, now.AddMinutes(2)));
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return code;
    }

    public async Task<AuthenticationResponse?> ExchangeAsync(string? code, string? verifier, CancellationToken cancellationToken)
    {
        if (!IsSecret(code) || !IsSecret(verifier))
            return null;

        var grant = await codes.FindAsync(HashCode(code!), cancellationToken);
        var challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier!)));
        if (grant is null || grant.ExpiresAtUtc <= clock.GetUtcNow() ||
            !string.Equals(grant.Challenge, challenge, StringComparison.Ordinal))
            return null;

        var user = await users.GetByIdAsync(grant.UserId, cancellationToken);
        if (user is null)
            return null;

        var refresh = refreshTokenService.Generate();
        codes.Remove(grant);
        refreshTokens.Add(RefreshToken.Create(user.Id, refresh.TokenHash, refresh.CreatedAtUtc, refresh.ExpiresAtUtc));
        try
        {
            // The code deletion and the new refresh family commit together. A second redemption loses the tracked delete.
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (PersistenceConcurrencyException)
        {
            return null;
        }

        return user.ToAuthenticationResponse(jwtTokens.Generate(user), refresh);
    }

    public static bool IsChallengeValid(string? challenge) => IsSecret(challenge);

    private static bool IsSecret(string? value) => value is { Length: 43 } &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    private static string HashCode(string code) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(code)));
}
