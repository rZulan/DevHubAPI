using DevHub.Application.Organizations;
using DevHub.Domain.Organizations;
using DevHub.Domain.Users;

namespace DevHub.Application.Abstractions.Persistence;

public interface IOrganizationRepository
{
    Task<OrganizationMember?> GetDashboardMemberAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken = default);
    Task<Organization?> GetDashboardForMemberAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken = default);
    Task<Organization?> GetMembershipForUserAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken = default);
    Task<Organization?> GetAccessForUserAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken = default);
    Task<bool> IsMemberAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DevHub.Application.Organizations.OrganizationResponse>> ListSummariesForUserAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<Organization?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<bool> UpdateConnectionDefaultsAsync(Guid organizationId, bool? todoCalendarEnabled, bool? sdlcTodoEnabled,
        DateTimeOffset updatedAtUtc, CancellationToken cancellationToken);
    Task<OrganizationRoleMoveOutcome> MoveRoleAsync(Guid organizationId, Guid requestingUserId, Guid roleId, int direction, Guid? targetRoleId, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<OrganizationRoleMoveOutcome> ReorderRolesAsync(Guid organizationId, Guid requestingUserId, IReadOnlyList<Guid> expectedOrder,
        IReadOnlyList<Guid> orderedRoleIds, DateTimeOffset now, CancellationToken cancellationToken);
    Task<bool> TryTransferOwnershipAsync(Guid organizationId, Guid currentOwnerId, Guid newOwnerId, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Organization>> ListForUserAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<User>> ListMembersAsync(Guid organizationId, CancellationToken cancellationToken = default);
    Task<DirectoryMemberResponse?> GetDirectoryMemberAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken);
    Task<IReadOnlyList<DirectoryMemberResponse>> ListMemberPageAsync(Guid organizationId, string search, Guid? roleId,
        IReadOnlyList<Guid> userIds, int offset, int take, CancellationToken cancellationToken);
    Task<IReadOnlyList<OrganizationRoleCount>> ListRoleCountsAsync(Guid organizationId, CancellationToken cancellationToken);
    Task<bool> NameExistsAsync(string name, Guid? excludingId = null, CancellationToken cancellationToken = default);
    Task<OrganizationInvite?> GetInviteByTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default);
    Task<OrganizationInvite?> GetInviteByIdAsync(Guid organizationId, Guid inviteId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<OrganizationInvite>> ListActiveInvitesAsync(Guid organizationId, Guid? createdByUserId, DateTimeOffset now, CancellationToken cancellationToken = default);
    void Add(Organization organization);
    void AddInvite(OrganizationInvite invite);
    void Remove(Organization organization);
}

public enum OrganizationRoleMoveOutcome { Moved, OrganizationNotFound, Blocked, OutOfDate }

public sealed record OrganizationRoleCount(OrganizationRole Role, int Count);
