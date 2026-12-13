using DevHub.Application.Abstractions.Persistence;
using DevHub.Domain.Organizations;
using DevHub.Domain.Users;
using Microsoft.EntityFrameworkCore;
using System.Data;

namespace DevHub.Infrastructure.Persistence.Repositories;

internal sealed class OrganizationRepository(ApplicationDbContext dbContext)
    : IOrganizationRepository
{
    public Task<OrganizationMember?> GetDashboardMemberAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken = default) =>
        dbContext.Set<OrganizationMember>().SingleOrDefaultAsync(
            member => member.OrganizationId == organizationId && member.UserId == userId, cancellationToken);

    public Task<Organization?> GetDashboardForMemberAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken = default) =>
        dbContext.Organizations.AsNoTracking().SingleOrDefaultAsync(
            organization => organization.Id == organizationId && organization.Members.Any(member => member.UserId == userId), cancellationToken);

    public Task<Organization?> GetMembershipForUserAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken = default) =>
        dbContext.Organizations.AsNoTracking().AsSplitQuery()
            .Include(organization => organization.Members).ThenInclude(member => member.RoleAssignments)
            .SingleOrDefaultAsync(organization => organization.Id == organizationId &&
                organization.Members.Any(member => member.UserId == userId), cancellationToken);

    public Task<bool> IsMemberAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken = default) =>
        dbContext.Set<OrganizationMember>().AnyAsync(
            member => member.OrganizationId == organizationId && member.UserId == userId, cancellationToken);

    public Task<Organization?> GetAccessForUserAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken = default) =>
        dbContext.Organizations.AsNoTracking().AsSplitQuery()
            .Include(organization => organization.Members.Where(member => member.UserId == userId))
                .ThenInclude(member => member.RoleAssignments)
            .Include(organization => organization.Roles)
            .SingleOrDefaultAsync(organization => organization.Id == organizationId &&
                organization.Members.Any(member => member.UserId == userId), cancellationToken);

    public async Task<IReadOnlyList<DevHub.Application.Organizations.OrganizationResponse>> ListSummariesForUserAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        await dbContext.Organizations.AsNoTracking()
            .Where(organization => organization.Members.Any(member => member.UserId == userId))
            .OrderBy(organization => organization.Name)
            .Select(organization => new DevHub.Application.Organizations.OrganizationResponse(
                organization.Id, organization.OwnerUserId, organization.Name, organization.Description,
                organization.CreatedAtUtc, organization.UpdatedAtUtc, organization.Members.Count, organization.Teams.Count, organization.AvatarUrl)
            {
                ConnectionDefaults = new DevHub.Application.Organizations.OrganizationConnectionDefaults(
                    organization.TodoCalendarEnabledByDefault, organization.SdlcTodoEnabledByDefault)
            })
            .ToListAsync(cancellationToken);

    public Task<Organization?> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default) =>
        dbContext.Organizations
            .AsSplitQuery()
            .Include(organization => organization.Members)
                .ThenInclude(member => member.RoleAssignments)
            .Include(organization => organization.Roles)
            .Include(organization => organization.Teams)
                .ThenInclude(team => team.Members)
            .SingleOrDefaultAsync(organization => organization.Id == id, cancellationToken);

    public async Task<bool> UpdateConnectionDefaultsAsync(Guid organizationId, bool? todoCalendarEnabled, bool? sdlcTodoEnabled,
        DateTimeOffset updatedAtUtc, CancellationToken cancellationToken) =>
        await dbContext.Organizations.Where(organization => organization.Id == organizationId)
            .ExecuteUpdateAsync(update => update
                .SetProperty(organization => organization.TodoCalendarEnabledByDefault,
                    organization => todoCalendarEnabled ?? organization.TodoCalendarEnabledByDefault)
                .SetProperty(organization => organization.SdlcTodoEnabledByDefault,
                    organization => sdlcTodoEnabled ?? organization.SdlcTodoEnabledByDefault)
                .SetProperty(organization => organization.UpdatedAtUtc, updatedAtUtc), cancellationToken) > 0;

    public Task<OrganizationRoleMoveOutcome> MoveRoleAsync(Guid organizationId, Guid requestingUserId, Guid roleId, int direction, Guid? targetRoleId, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var lockedId = await dbContext.Database.SqlQuery<Guid>($"SELECT [Id] AS [Value] FROM [Organizations] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {organizationId}").SingleOrDefaultAsync(cancellationToken);
            if (lockedId == Guid.Empty) return OrganizationRoleMoveOutcome.OrganizationNotFound;
            var organization = await GetByIdAsync(organizationId, cancellationToken);
            if (organization is null || !organization.HasMember(requestingUserId)) return OrganizationRoleMoveOutcome.OrganizationNotFound;
            if (!organization.MoveRole(requestingUserId, roleId, direction, now, targetRoleId)) return OrganizationRoleMoveOutcome.Blocked;
            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return OrganizationRoleMoveOutcome.Moved;
        });

    public Task<bool> TryTransferOwnershipAsync(Guid organizationId, Guid currentOwnerId, Guid newOwnerId, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            // Serialize transfers and recheck authority after acquiring the lock.
            var owner = await dbContext.Database.SqlQuery<Guid>($"SELECT [OwnerUserId] AS [Value] FROM [Organizations] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {organizationId}").SingleOrDefaultAsync(cancellationToken);
            if (owner != currentOwnerId) return false;
            var organization = await GetByIdAsync(organizationId, cancellationToken);
            if (organization is null || !organization.TransferOwnership(currentOwnerId, newOwnerId, now)) return false;
            // Clear flags before EF writes the new owner, so the unique filtered index is never violated.
            await dbContext.Set<OrganizationMember>().Where(member => member.OrganizationId == organizationId && member.IsOwner)
                .ExecuteUpdateAsync(update => update.SetProperty(member => member.IsOwner, false), cancellationToken);
            var newOwner = organization.Members.Single(member => member.UserId == newOwnerId);
            dbContext.Entry(newOwner).Property(member => member.IsOwner).IsModified = true;
            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        });

    public async Task<IReadOnlyList<Organization>> ListForUserAsync(
        Guid userId,
        CancellationToken cancellationToken = default) =>
        await dbContext.Organizations
            .AsNoTracking()
            .AsSplitQuery()
            .Include(organization => organization.Members)
                .ThenInclude(member => member.RoleAssignments)
            .Include(organization => organization.Roles)
            .Include(organization => organization.Teams)
            .Where(organization => organization.Members.Any(member => member.UserId == userId))
            .OrderBy(organization => organization.Name)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<User>> ListMembersAsync(
        Guid organizationId,
        CancellationToken cancellationToken = default) =>
        await dbContext.Users
            .AsNoTracking()
            .Include(user => user.ExternalAccounts)
            .Where(user => dbContext.Set<OrganizationMember>().Any(
                member => member.OrganizationId == organizationId && member.UserId == user.Id))
            .OrderBy(user => user.FirstName)
            .ThenBy(user => user.LastName)
            .ToListAsync(cancellationToken);

    private IQueryable<OrganizationMember> DirectoryMembers(Guid organizationId) =>
        dbContext.Set<OrganizationMember>().AsNoTracking()
            .Where(member => member.OrganizationId == organizationId)
            .Include(member => member.User)
            .Include(member => member.RoleAssignments);

    public Task<OrganizationMember?> GetMemberAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken) =>
        DirectoryMembers(organizationId).SingleOrDefaultAsync(member => member.UserId == userId, cancellationToken);

    public async Task<IReadOnlyList<OrganizationMember>> ListMemberPageAsync(Guid organizationId, string search,
        Guid? roleId, IReadOnlyList<Guid> userIds, int offset, int take, CancellationToken cancellationToken)
    {
        var members = DirectoryMembers(organizationId);
        if (roleId is { } role)
            members = members.Where(member => member.RoleAssignments.Any(assignment => assignment.RoleId == role));
        if (userIds.Count > 0)
            members = members.Where(member => userIds.Contains(member.UserId));
        if (search.Length > 0)
            members = members.Where(member => (member.Nickname != null && member.Nickname.Contains(search)) ||
                (member.User.FirstName + " " + member.User.LastName).Contains(search) ||
                (member.User.Username != null && member.User.Username.Contains(search)));

        return await members
            .OrderByDescending(member => member.UserId == member.Organization.OwnerUserId)
            .ThenBy(member => member.Nickname ?? member.User.FirstName + " " + member.User.LastName)
            .ThenBy(member => member.UserId)
            .Skip(offset).Take(take).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<OrganizationRoleCount>> ListRoleCountsAsync(Guid organizationId,
        CancellationToken cancellationToken) =>
        await dbContext.Set<OrganizationRole>().AsNoTracking().Where(role => role.OrganizationId == organizationId)
            .OrderBy(role => role.Position)
            .Select(role => new OrganizationRoleCount(role, dbContext.OrganizationMemberRoles.Count(
                assignment => assignment.RoleId == role.Id && assignment.OrganizationId == organizationId)))
            .ToListAsync(cancellationToken);

    public Task<bool> NameExistsAsync(
        string name,
        Guid? excludingId = null,
        CancellationToken cancellationToken = default)
    {
        var normalizedName = Organization.NormalizeName(name);
        return dbContext.Organizations.AnyAsync(
            organization => organization.NormalizedName == normalizedName &&
                            (!excludingId.HasValue || organization.Id != excludingId.Value),
            cancellationToken);
    }

    public Task<OrganizationInvite?> GetInviteByTokenHashAsync(
        string tokenHash,
        CancellationToken cancellationToken = default) =>
        dbContext.OrganizationInvites
            .SingleOrDefaultAsync(invite => invite.TokenHash == tokenHash, cancellationToken);

    public void Add(Organization organization) => dbContext.Organizations.Add(organization);
    public Task<OrganizationInvite?> GetInviteByIdAsync(Guid organizationId, Guid inviteId, CancellationToken cancellationToken = default) =>
        dbContext.OrganizationInvites.SingleOrDefaultAsync(invite => invite.OrganizationId == organizationId && invite.Id == inviteId, cancellationToken);

    public async Task<IReadOnlyList<OrganizationInvite>> ListActiveInvitesAsync(Guid organizationId, Guid? createdByUserId, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        await dbContext.OrganizationInvites.AsNoTracking()
            .Where(invite => invite.OrganizationId == organizationId && invite.ExpiresAtUtc > now && (!createdByUserId.HasValue || invite.CreatedByUserId == createdByUserId))
            .OrderByDescending(invite => invite.CreatedAtUtc).Take(100).ToListAsync(cancellationToken);

    public void AddInvite(OrganizationInvite invite) => dbContext.OrganizationInvites.Add(invite);
    public void Remove(Organization organization) => dbContext.Organizations.Remove(organization);
}
