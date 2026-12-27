using MediatR;
using DevHub.Application.Abstractions.Authentication;
using DevHub.Application.Abstractions.Persistence;
using DevHub.Application.Common;
using DevHub.Application.Users;
using DevHub.Domain.Authentication;
using DevHub.Domain.Users;

namespace DevHub.Application.Authentication.ExternalAuthentication;

internal sealed class ExternalSignInCommandHandler(
    IExternalAccountRepository externalAccountRepository,
    IUserRepository userRepository,
    IRefreshTokenRepository refreshTokenRepository,
    IUnitOfWork unitOfWork,
    IJwtTokenGenerator jwtTokenGenerator,
    IRefreshTokenService refreshTokenService,
    DesktopSignInService desktopSignIn,
    TimeProvider timeProvider)
    : IRequestHandler<ExternalSignInCommand, Result<AuthenticationResponse>>,
      IRequestHandler<AuthorizeMobileSignInCommand, Result<string>>
{
    public async Task<Result<AuthenticationResponse>> Handle(
        ExternalSignInCommand request,
        CancellationToken cancellationToken)
    {
        var account = await ResolveUserAsync(request.Identity, cancellationToken);
        if (!account.IsSuccess)
            return Result<AuthenticationResponse>.Failure(account.Error!);

        var user = account.Value!;
        var refreshToken = refreshTokenService.Generate();
        refreshTokenRepository.Add(RefreshToken.Create(
            user.Id, refreshToken.TokenHash, refreshToken.CreatedAtUtc, refreshToken.ExpiresAtUtc));

        if (!await SaveAsync(cancellationToken))
            return Result<AuthenticationResponse>.Failure(AuthenticationErrors.ExternalAccountAlreadyLinked);

        return Result<AuthenticationResponse>.Success(
            user.ToAuthenticationResponse(jwtTokenGenerator.Generate(user), refreshToken));
    }

    public async Task<Result<string>> Handle(AuthorizeMobileSignInCommand request, CancellationToken cancellationToken)
    {
        if (!DesktopSignInService.IsChallengeValid(request.Challenge))
            throw new ArgumentException("Invalid mobile sign-in challenge.", nameof(request));

        var account = await ResolveUserAsync(request.Identity, cancellationToken);
        if (!account.IsSuccess)
            return Result<string>.Failure(account.Error!);

        if (!await SaveAsync(cancellationToken))
            return Result<string>.Failure(AuthenticationErrors.ExternalAccountAlreadyLinked);

        var code = await desktopSignIn.AuthorizeAsync(account.Value!.Id, request.Challenge, cancellationToken)
            ?? throw new InvalidOperationException("Could not authorize a mobile sign-in for the saved account.");
        return Result<string>.Success(code);
    }

    private async Task<Result<User>> ResolveUserAsync(ExternalIdentity identity, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var externalAccount = await externalAccountRepository.GetByProviderIdentityAsync(
            identity.Provider,
            identity.ProviderUserId,
            cancellationToken);
        User user;

        if (externalAccount is not null)
        {
            user = await userRepository.GetByIdAsync(externalAccount.UserId, cancellationToken)
                ?? throw new InvalidOperationException("An external account references a missing user.");

            externalAccount.UpdateProviderProfile(
                identity.ProviderUsername,
                identity.Email,
                identity.AvatarUrl,
                now);
        }
        else
        {
            if (await userRepository.GetByEmailAsync(identity.Email, cancellationToken) is not null)
            {
                return Result<User>.Failure(
                    AuthenticationErrors.ExistingAccountMustBeLinked);
            }

            var preferredUsername = identity.ProviderUsername ?? identity.Email.Split('@', 2)[0];
            var username = await UsernamePolicy.CreateAvailableAsync(
                preferredUsername,
                userRepository,
                cancellationToken);

            user = User.CreateExternal(
                identity.Email,
                username,
                identity.FirstName,
                identity.LastName,
                identity.AvatarUrl,
                now);

            externalAccount = ExternalAccount.Create(
                user.Id,
                identity.Provider,
                identity.ProviderUserId,
                identity.ProviderUsername,
                identity.Email,
                identity.AvatarUrl,
                now);

            user.AddExternalAccount(externalAccount);
            userRepository.Add(user);
        }

        return Result<User>.Success(user);
    }

    private async Task<bool> SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (UniqueConstraintViolationException)
        {
            return false;
        }
    }
}
