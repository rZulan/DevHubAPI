using DevHub.Domain.Common;
using DevHub.Domain.Teams;

namespace DevHub.Domain.Organizations;

public enum RoleOrderChange { Saved, OutOfDate, Blocked }

public sealed class Organization : BaseEntity
{
    private readonly List<OrganizationMember> _members = [];
    private readonly List<OrganizationRole> _roles = [];
    private readonly List<Team> _teams = [];

    private Organization()
    {
    }

    private Organization(
        Guid id,
        Guid ownerUserId,
        string name,
        string? description,
        DateTimeOffset createdAtUtc)
        : base(id, createdAtUtc)
    {
        OwnerUserId = ownerUserId;
        SetDetails(name, description);
    }

    public Guid OwnerUserId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string NormalizedName { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public string? AvatarUrl { get; private set; }
    public string? DashboardLayoutJson { get; private set; }
    public DateTimeOffset? DashboardPublishedAtUtc { get; private set; }
    public int? DashboardWidgetGap { get; private set; }
    public bool TodoCalendarEnabledByDefault { get; private set; } = true;
    public bool SdlcTodoEnabledByDefault { get; private set; } = true;
    public IReadOnlyCollection<OrganizationMember> Members => _members;
    public IReadOnlyCollection<OrganizationRole> Roles => _roles;
    public IReadOnlyCollection<Team> Teams => _teams;

    public static Organization Create(
        string name,
        string? description,
        Guid creatorUserId,
        DateTimeOffset createdAtUtc)
    {
        var organization = new Organization(
            Guid.NewGuid(),
            creatorUserId,
            name,
            description,
            createdAtUtc);
        var ownerRole = OrganizationRole.CreateOwner(organization.Id, createdAtUtc);
        var memberRole = OrganizationRole.CreateMember(organization.Id, createdAtUtc);
        organization._roles.Add(ownerRole);
        organization._roles.Add(memberRole);
        var creator = OrganizationMember.Create(
            organization.Id, creatorUserId, createdAtUtc, isOwner: true);
        creator.AssignRole(ownerRole.Id, createdAtUtc);
        creator.AssignRole(memberRole.Id, createdAtUtc);
        organization._members.Add(creator);
        return organization;
    }

    public void Update(string name, string? description, DateTimeOffset updatedAtUtc)
    {
        SetDetails(name, description);
        MarkUpdated(updatedAtUtc);
    }

    public void SetAvatar(string? avatarUrl, DateTimeOffset updatedAtUtc)
    {
        if (!AvatarImage.IsValid(avatarUrl)) throw new ArgumentException("Invalid avatar image.", nameof(avatarUrl));
        AvatarUrl = avatarUrl;
        MarkUpdated(updatedAtUtc);
    }

    public void PublishDashboard(string dashboardLayoutJson, DateTimeOffset publishedAtUtc, int? widgetGap = null)
    {
        DashboardLayoutJson = dashboardLayoutJson;
        DashboardPublishedAtUtc = publishedAtUtc;
        if (widgetGap.HasValue) DashboardWidgetGap = widgetGap;
        MarkUpdated(publishedAtUtc);
    }

    public bool HasMember(Guid userId) => _members.Any(member => member.UserId == userId);

    public bool IsOwner(Guid userId) =>
        OwnerUserId == userId && HasMember(userId);

    public bool HasPermission(Guid userId, string permission)
    {
        if (IsOwner(userId)) return true;
        var member = _members.SingleOrDefault(candidate => candidate.UserId == userId);
        return member is not null && member.RoleAssignments.Any(assignment =>
            _roles.SingleOrDefault(role => role.Id == assignment.RoleId) is {IsOwnerRole: false} role && role.HasPermission(permission));
    }

    public int HighestRolePosition(Guid userId)
    {
        if (IsOwner(userId)) return 0;
        var member = _members.SingleOrDefault(candidate => candidate.UserId == userId);
        return member?.RoleAssignments
            .Where(assignment => !_roles.Any(role => role.Id == assignment.RoleId && role.IsOwnerRole))
            .Select(assignment => _roles.SingleOrDefault(role => role.Id == assignment.RoleId)?.Position ?? int.MaxValue)
            .DefaultIfEmpty(int.MaxValue)
            .Min() ?? int.MaxValue;
    }

    public bool CanManageMember(Guid requestingUserId, Guid targetUserId) =>
        requestingUserId != targetUserId &&
        HasPermission(requestingUserId, OrganizationPermissions.ManageMembers) &&
        !IsOwner(targetUserId) &&
        HighestRolePosition(requestingUserId) < HighestRolePosition(targetUserId);

    public bool CanManageRole(Guid requestingUserId, OrganizationRole role) =>
        IsOwner(requestingUserId)
            ? true
            : HasPermission(requestingUserId, OrganizationPermissions.ManageRoles) &&
              !role.IsOwnerRole &&
              HighestRolePosition(requestingUserId) < role.Position;

    public bool CanGrantPermissions(Guid requestingUserId, IEnumerable<string> permissions) =>
        IsOwner(requestingUserId) ||
        permissions.All(permission => HasPermission(requestingUserId, permission));

    public bool AddMember(Guid userId, DateTimeOffset joinedAtUtc)
    {
        if (HasMember(userId))
        {
            return false;
        }

        var member = OrganizationMember.Create(Id, userId, joinedAtUtc);
        var defaultRole = _roles
            .Where(role => !role.IsOwnerRole)
            .OrderByDescending(role => role.Position)
            .FirstOrDefault();
        if (defaultRole is not null) member.AssignRole(defaultRole.Id, joinedAtUtc);
        _members.Add(member);
        return true;
    }

    public OrganizationRole AddRole(
        string name,
        string color,
        IEnumerable<string> permissions,
        DateTimeOffset createdAtUtc)
    {
        var nextPosition = _roles.Where(role => !role.IsOwnerRole && !role.IsDefaultRole)
            .Select(role => role.Position)
            .DefaultIfEmpty(0)
            .Max() + 1;
        var role = OrganizationRole.Create(
            Id, name, color, nextPosition, permissions, createdAtUtc);
        _roles.Add(role);
        return role;
    }

    public bool DeleteRole(Guid roleId)
    {
        var role = _roles.SingleOrDefault(candidate => candidate.Id == roleId);
        if (role is null || role.IsOwnerRole || role.IsDefaultRole) return false;
        foreach (var member in _members) member.RemoveRole(roleId);
        _roles.Remove(role);
        return true;
    }

    public bool MoveRole(Guid requestingUserId, Guid roleId, int direction, DateTimeOffset now, Guid? targetRoleId = null)
    {
        if (direction is not (-1 or 1)) return false;
        var roles = _roles.Where(role => !role.IsOwnerRole && !role.IsDefaultRole).OrderBy(role => role.Position).ToArray();
        var index = Array.FindIndex(roles, role => role.Id == roleId);
        var targetIndex = targetRoleId is { } id ? Array.FindIndex(roles, role => role.Id == id) : index + direction;
        if (index < 0 || targetIndex < 0 || targetIndex >= roles.Length || index == targetIndex) return false;
        if (!CanManageRole(requestingUserId, roles[targetIndex])) return false;

        // An explicit target specifies the gap before or after that role.
        var destination = targetRoleId.HasValue
            ? targetIndex + (direction == 1 ? 1 : 0) - (index < targetIndex ? 1 : 0)
            : targetIndex;
        var first = Math.Min(index, destination);
        var affected = roles[first..(Math.Max(index, destination) + 1)];
        if (affected.Any(role => !CanManageRole(requestingUserId, role))) return false;
        var positions = affected.Select(role => role.Position).ToArray();
        if (positions.Distinct().Count() != affected.Length) return false;
        if (index == destination) return true;

        var moved = affected.ToList();
        moved.RemoveAt(index - first);
        moved.Insert(destination - first, roles[index]);
        for (var i = 0; i < moved.Count; i++) moved[i].MoveToPosition(positions[i], now);
        return true;
    }

    public RoleOrderChange ReorderRoles(Guid requestingUserId, IReadOnlyList<Guid> expectedOrder,
        IReadOnlyList<Guid> orderedRoleIds, DateTimeOffset now)
    {
        if (!HasPermission(requestingUserId, OrganizationPermissions.ManageRoles)) return RoleOrderChange.Blocked;

        var roles = _roles.Where(role => !role.IsOwnerRole && !role.IsDefaultRole && CanManageRole(requestingUserId, role))
            .OrderBy(role => role.Position).ToArray();
        var currentOrder = roles.Select(role => role.Id).ToArray();
        if (currentOrder.SequenceEqual(orderedRoleIds)) return RoleOrderChange.Saved;
        if (!currentOrder.SequenceEqual(expectedOrder)) return RoleOrderChange.OutOfDate;
        var byId = roles.ToDictionary(role => role.Id);
        if (orderedRoleIds.Count != roles.Length || orderedRoleIds.Distinct().Count() != roles.Length ||
            orderedRoleIds.Any(id => !byId.ContainsKey(id)))
            return RoleOrderChange.Blocked;

        var positions = roles.Select(role => role.Position).ToArray();
        var ambiguousPositions = positions.GroupBy(position => position).Where(group => group.Count() > 1)
            .Select(group => group.Key).ToHashSet();
        var changed = Enumerable.Range(0, roles.Length).Where(index => currentOrder[index] != orderedRoleIds[index]).ToArray();
        if (changed.Any(index => ambiguousPositions.Contains(positions[index]))) return RoleOrderChange.Blocked;

        foreach (var index in changed) byId[orderedRoleIds[index]].MoveToPosition(positions[index], now);
        return RoleOrderChange.Saved;
    }

    public bool AssignRole(Guid userId, Guid roleId, DateTimeOffset assignedAtUtc)
    {
        var member = _members.SingleOrDefault(candidate => candidate.UserId == userId);
        var role = _roles.SingleOrDefault(candidate => candidate.Id == roleId);
        return member is not null && role is not null && !role.IsOwnerRole && member.AssignRole(roleId, assignedAtUtc);
    }

    public bool RemoveRole(Guid userId, Guid roleId)
    {
        var member = _members.SingleOrDefault(candidate => candidate.UserId == userId);
        var role = _roles.SingleOrDefault(candidate => candidate.Id == roleId);
        if (member is null || role is null || role.IsOwnerRole) return false;
        return member.RemoveRole(roleId);
    }

    public bool ChangeNickname(Guid userId, string? nickname)
    {
        var member = _members.SingleOrDefault(candidate => candidate.UserId == userId);
        if (member is null) return false;
        member.ChangeNickname(nickname);
        return true;
    }

    public bool TransferOwnership(Guid requestingUserId, Guid userId, DateTimeOffset assignedAtUtc)
    {
        var member = _members.SingleOrDefault(candidate => candidate.UserId == userId);
        var ownerRole = _roles.Single(role => role.IsOwnerRole);
        if (!IsOwner(requestingUserId) || requestingUserId == userId || member is null) return false;
        foreach (var candidate in _members)
        {
            candidate.SetOwner(false);
            if (candidate.UserId != userId) candidate.RemoveRole(ownerRole.Id);
        }
        member.SetOwner(true);
        member.AssignRole(ownerRole.Id, assignedAtUtc);
        OwnerUserId = userId;
        MarkUpdated(assignedAtUtc);
        return true;
    }

    public bool CanAssignRole(Guid requestingUserId, Guid targetUserId, OrganizationRole role) =>
        !role.IsOwnerRole &&
        HasMember(targetUserId) &&
        requestingUserId != targetUserId &&
        CanManageRole(requestingUserId, role) &&
        !IsOwner(targetUserId) &&
        HighestRolePosition(requestingUserId) < HighestRolePosition(targetUserId);

    public bool RemoveMember(Guid userId, DateTimeOffset removedAtUtc)
    {
        if (IsOwner(userId))
        {
            return false;
        }

        var member = _members.SingleOrDefault(candidate => candidate.UserId == userId);
        if (member is null)
        {
            return false;
        }

        if (_teams.Any(team => team.IsLeader(userId))) return false;

        foreach (var team in _teams)
        {
            team.RemoveMember(userId);
        }

        _members.Remove(member);
        return true;
    }

    public static string NormalizeName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return name.Trim().ToUpperInvariant();
    }

    private void SetDetails(string name, string? description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name.Trim();
        NormalizedName = NormalizeName(name);
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
    }
}
