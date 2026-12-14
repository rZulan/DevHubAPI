using DevHub.Domain.Users;

namespace DevHub.Application.Users;

internal static class UserMappings
{
    public static string? GetAvatarUrl(this User user) =>
        user.AvatarUrl ?? user.ExternalAccounts
            .OrderBy(account => account.Provider)
            .Select(account => account.AvatarUrl)
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

    public static UserResponse ToUserResponse(this User user)
    {
        return new(
            user.Id,
            user.Email,
            user.Username,
            user.FirstName,
            user.LastName,
            user.DateOfBirth,
            user.GetAvatarUrl(),
            user.ExternalAccounts
                .OrderBy(account => account.Provider)
                .Select(account => new ConnectedAccountResponse(
                    account.Provider,
                    account.ProviderUsername))
                .ToArray(),
            user.CreatedAtUtc);
    }
}
