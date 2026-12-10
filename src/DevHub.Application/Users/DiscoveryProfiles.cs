using DevHub.Application.Abstractions.Persistence;
using DevHub.Application.Common;
using MediatR;

namespace DevHub.Application.Users;

public sealed record DiscoveryProfile(
    Guid Id,
    string Username,
    string FirstName,
    string LastName,
    string? AvatarUrl,
    string? DisplayName,
    string? Headline,
    string? Bio,
    string? Accent);

public sealed record DiscoveryProfileSettings(string? DisplayName, string? Headline, string? Bio, string? Accent);

public sealed record DiscoveryProfilePage(IReadOnlyList<DiscoveryProfile> Items, string? NextCursor);

public sealed record ListDiscoveryProfilesQuery(Guid ViewerId, string? After) : IRequest<DiscoveryProfilePage>;

public sealed record GetDiscoveryProfileQuery(string Username) : IRequest<DiscoveryProfile?>;

public sealed record UpdateDiscoveryProfileCommand(Guid UserId, DiscoveryProfileSettings Settings)
    : IRequest<Result<DiscoveryProfileSettings>>;

internal sealed class DiscoveryProfileQueries(IUserRepository users)
    : IRequestHandler<ListDiscoveryProfilesQuery, DiscoveryProfilePage>,
        IRequestHandler<GetDiscoveryProfileQuery, DiscoveryProfile?>
{
    private const int PageSize = 100;

    public async Task<DiscoveryProfilePage> Handle(ListDiscoveryProfilesQuery request, CancellationToken cancellationToken)
    {
        var profiles = await users.ListDiscoveryProfilesAsync(
            request.ViewerId, request.After, PageSize + 1, cancellationToken);

        return profiles.Count > PageSize
            ? new DiscoveryProfilePage(profiles.Take(PageSize).ToArray(), profiles[PageSize - 1].Username)
            : new DiscoveryProfilePage(profiles, null);
    }

    public Task<DiscoveryProfile?> Handle(GetDiscoveryProfileQuery request, CancellationToken cancellationToken) =>
        users.GetDiscoveryProfileAsync(request.Username, cancellationToken);
}

internal sealed class UpdateDiscoveryProfileHandler(IUserRepository users, IUnitOfWork unitOfWork, TimeProvider clock)
    : IRequestHandler<UpdateDiscoveryProfileCommand, Result<DiscoveryProfileSettings>>
{
    private const int BioMaxLength = 10_000;

    public async Task<Result<DiscoveryProfileSettings>> Handle(UpdateDiscoveryProfileCommand request, CancellationToken cancellationToken)
    {
        var settings = request.Settings;
        var displayName = OptionalText(settings.DisplayName);
        var headline = OptionalText(settings.Headline);
        var bio = string.IsNullOrWhiteSpace(settings.Bio) ? null : settings.Bio;
        var accent = OptionalText(settings.Accent);

        var errors = new Dictionary<string, string[]>();
        if (displayName is not null && (displayName.Length > 60 || displayName.Any(char.IsControl)))
            errors["displayName"] = ["Use a single line of up to 60 characters."];
        if (headline is not null && (headline.Length > 80 || headline.Any(char.IsControl)))
            errors["headline"] = ["Use a single line of up to 80 characters."];
        if (bio is { Length: > BioMaxLength })
            errors["bio"] = ["Use up to 10,000 characters."];
        if (accent is not (null or "cyan" or "violet" or "mint" or "amber" or "rose"))
            errors["accent"] = ["Choose an available accent color."];
        if (errors.Count > 0)
            return Result<DiscoveryProfileSettings>.Failure(new Error("Users.InvalidDiscoveryProfile",
                "Check the Discovery profile fields.", ErrorType.Validation, errors));

        var user = await users.GetByIdForUpdateAsync(request.UserId, cancellationToken);
        if (user is null)
            return Result<DiscoveryProfileSettings>.Failure(new Error("Users.NotFound", "The requested user was not found.", ErrorType.NotFound));

        user.UpdateDiscoveryProfile(displayName, headline, bio, accent, clock.GetUtcNow());
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<DiscoveryProfileSettings>.Success(new(displayName, headline, bio, accent));
    }

    private static string? OptionalText(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
