using DevHub.Application.Abstractions.Persistence;
using DevHub.Application.Common;
using MediatR;

namespace DevHub.Application.Organizations;

public sealed record MoveOrganizationRoleCommand(Guid OrganizationId, Guid RoleId, Guid RequestingUserId, int Direction, Guid? TargetRoleId = null) : IRequest<Result<Unit>>;
internal sealed class MoveOrganizationRoleCommandHandler(IOrganizationRepository organizations, TimeProvider timeProvider)
    : IRequestHandler<MoveOrganizationRoleCommand, Result<Unit>>
{
    public async Task<Result<Unit>> Handle(MoveOrganizationRoleCommand request, CancellationToken ct)
    {
        var outcome = await organizations.MoveRoleAsync(request.OrganizationId, request.RequestingUserId,
            request.RoleId, request.Direction, request.TargetRoleId, timeProvider.GetUtcNow(), ct);
        return outcome switch
        {
            OrganizationRoleMoveOutcome.Moved => Result<Unit>.Success(Unit.Value),
            OrganizationRoleMoveOutcome.OrganizationNotFound => Result<Unit>.Failure(OrganizationErrors.NotFound),
            _ => Result<Unit>.Failure(OrganizationErrors.RoleHierarchy)
        };
    }
}

public sealed record ReorderOrganizationRolesCommand(Guid OrganizationId, Guid RequestingUserId,
    IReadOnlyList<Guid> ExpectedOrder, IReadOnlyList<Guid> OrderedRoleIds) : IRequest<Result<Unit>>;

internal sealed class ReorderOrganizationRolesCommandHandler(IOrganizationRepository organizations, TimeProvider timeProvider)
    : IRequestHandler<ReorderOrganizationRolesCommand, Result<Unit>>
{
    public async Task<Result<Unit>> Handle(ReorderOrganizationRolesCommand request, CancellationToken cancellationToken)
    {
        var outcome = await organizations.ReorderRolesAsync(request.OrganizationId, request.RequestingUserId,
            request.ExpectedOrder, request.OrderedRoleIds, timeProvider.GetUtcNow(), cancellationToken);
        return outcome switch
        {
            OrganizationRoleMoveOutcome.Moved => Result<Unit>.Success(Unit.Value),
            OrganizationRoleMoveOutcome.OrganizationNotFound => Result<Unit>.Failure(OrganizationErrors.NotFound),
            OrganizationRoleMoveOutcome.OutOfDate => Result<Unit>.Failure(new Error("Organizations.RoleOrderChanged",
                "The role order changed in another session. Review the latest order and try again.", ErrorType.Conflict)),
            _ => Result<Unit>.Failure(OrganizationErrors.RoleHierarchy),
        };
    }
}
