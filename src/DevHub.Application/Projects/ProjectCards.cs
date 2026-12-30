using DevHub.Application.Abstractions.Persistence;
using DevHub.Application.Common;
using DevHub.Application.Organizations;
using DevHub.Domain.Common;
using DevHub.Domain.Organizations;
using MediatR;

namespace DevHub.Application.Projects;

public sealed record ProjectCardAppearance(string? Icon, string? Tone, string? CoverImage, string? IconImage = null, string? CoverFit = null);

public sealed record ProjectToolActivity(string Kind, string? Title, Guid? ItemId, DateTimeOffset OccurredAtUtc);

public sealed record ProjectCardResponse(Guid ProjectId, ProjectCardAppearance Appearance, IReadOnlyList<ProjectToolActivity> RecentActivity);

public sealed record ListProjectCardsQuery(Guid OrganizationId, Guid RequestingUserId)
    : IRequest<Result<IReadOnlyList<ProjectCardResponse>>>;

public sealed record SetProjectCardAppearanceCommand(Guid OrganizationId, Guid ProjectId, Guid RequestingUserId, ProjectCardAppearance Appearance)
    : IRequest<Result<ProjectCardAppearance>>;

internal sealed class ListProjectCardsQueryHandler(IOrganizationRepository organizations, IProjectRepository projects)
    : IRequestHandler<ListProjectCardsQuery, Result<IReadOnlyList<ProjectCardResponse>>>
{
    public async Task<Result<IReadOnlyList<ProjectCardResponse>>> Handle(ListProjectCardsQuery request, CancellationToken ct)
    {
        var organization = await organizations.GetAccessForUserAsync(request.OrganizationId, request.RequestingUserId, ct);
        if (organization is null) return Result<IReadOnlyList<ProjectCardResponse>>.Failure(OrganizationErrors.NotFound);

        var cards = await projects.ListCardsAsync(request.OrganizationId, request.RequestingUserId,
            organization.HasPermission(request.RequestingUserId, OrganizationPermissions.ViewAllProjects), ct);
        return Result<IReadOnlyList<ProjectCardResponse>>.Success(cards);
    }
}

internal sealed class SetProjectCardAppearanceCommandHandler(IOrganizationRepository organizations, IProjectRepository projects, IUnitOfWork unitOfWork)
    : IRequestHandler<SetProjectCardAppearanceCommand, Result<ProjectCardAppearance>>
{
    public async Task<Result<ProjectCardAppearance>> Handle(SetProjectCardAppearanceCommand request, CancellationToken ct)
    {
        var organization = await organizations.GetByIdAsync(request.OrganizationId, ct);
        if (organization is null || !organization.HasMember(request.RequestingUserId))
            return Result<ProjectCardAppearance>.Failure(OrganizationErrors.NotFound);

        var project = await projects.GetByIdAsync(request.OrganizationId, request.ProjectId, ct);
        if (project is null) return Result<ProjectCardAppearance>.Failure(ProjectErrors.NotFound);

        var team = organization.Teams.Single(candidate => candidate.Id == project.TeamId);
        var canManage = organization.HasPermission(request.RequestingUserId, OrganizationPermissions.ManageProjects);
        if (!canManage && !team.IsLeader(request.RequestingUserId))
            return Result<ProjectCardAppearance>.Failure(team.HasMember(request.RequestingUserId) ||
                organization.HasPermission(request.RequestingUserId, OrganizationPermissions.ViewAllProjects)
                ? ProjectErrors.ManagementRequired : ProjectErrors.NotFound);

        var appearance = request.Appearance;
        var errors = new Dictionary<string, string[]>();
        if (appearance.Icon is not (null or "folder" or "code" or "rocket" or "layers" or "shapes" or "sparkles"))
            errors[nameof(appearance.Icon)] = ["Choose a supported project icon."];
        if (appearance.Tone is not (null or "violet" or "ocean" or "forest" or "ember" or "rose" or "slate"))
            errors[nameof(appearance.Tone)] = ["Choose a supported project color."];
        if (!AvatarImage.IsValid(appearance.CoverImage))
            errors[nameof(appearance.CoverImage)] = ["Choose a PNG, JPEG or WebP cover smaller than 128 KB."];
        if (appearance.CoverFit is not (null or "fit" or "stretch" or "fill"))
            errors[nameof(appearance.CoverFit)] = ["Choose a supported cover fit."];
        if (!AvatarImage.IsValid(appearance.IconImage))
            errors[nameof(appearance.IconImage)] = ["Choose a PNG, JPEG or WebP icon image smaller than 128 KB."];
        if (errors.Count > 0) return Result<ProjectCardAppearance>.Failure(ProjectErrors.Invalid(errors));

        var coverFit = appearance.CoverImage is null ? null : appearance.CoverFit ?? project.CardCoverFit;
        project.SetCardAppearance(appearance.Icon, appearance.Tone, appearance.CoverImage, appearance.IconImage, coverFit);
        await unitOfWork.SaveChangesAsync(ct);
        return Result<ProjectCardAppearance>.Success(appearance with { CoverFit = coverFit });
    }
}
