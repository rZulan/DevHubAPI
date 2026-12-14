using System.Reflection;
using DevHub.Application;
using DevHub.Application.Abstractions.Persistence;
using DevHub.Application.Common;
using DevHub.Application.Organizations;
using DevHub.Domain.Organizations;
using DevHub.Domain.Users;
using DevHub.Infrastructure;
using DevHub.Infrastructure.Persistence;
using MediatR;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

var configuration = new ConfigurationBuilder().SetBasePath(Path.GetFullPath("src/DevHub.Api"))
    .AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json", optional: true)
    .AddUserSecrets(Assembly.Load("DevHub.Api"), optional: true).AddEnvironmentVariables().Build();
await using var isolated = new IsolatedSmokeDatabase(configuration);
var services = new ServiceCollection(); services.AddLogging(); services.AddApplication(); services.AddInfrastructure(configuration);
await using var provider = services.BuildServiceProvider();
Guid organizationId = default, ownerId = default, targetId = default, administratorId = default;
void Check(bool condition, string label) {if (!condition) throw new Exception(label); Console.WriteLine("PASS ownership: " + label);}
await using (var seed = provider.CreateAsyncScope())
{
    var db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    var now = DateTimeOffset.UtcNow;
    Guid ownerRoleId = default;
    await isolated.Seed(db, "20261029054418_AddOrganizationAndTeamAvatars",
        prepareLegacyData: async (context, id) =>
    {
        var organization = (await seed.ServiceProvider.GetRequiredService<IOrganizationRepository>().GetByIdAsync(id))!;
        organizationId = organization.Id; ownerId = organization.OwnerUserId;
        var target = User.Create("next@example.test", "next_owner", "Next", "Owner", "test-only", now);
        var admin = User.Create("admin@example.test", "ownership_admin", "Admin", "Member", "test-only", now);
        targetId = target.Id; administratorId = admin.Id; context.Users.AddRange(target, admin);
        organization.AddMember(targetId, now); organization.AddMember(administratorId, now);
        var adminRole = organization.AddRole("Administrator", "#abcdef", [OrganizationPermissions.Administrator], now);
        var retained = organization.AddRole("Reporter", "#aabbcc", [OrganizationPermissions.ManageBugReports], now);
        organization.AddRole("Reviewer", "#f472b6", [], now);
        organization.AssignRole(administratorId, adminRole.Id, now); organization.AssignRole(ownerId, retained.Id, now);
        ownerRoleId = organization.Roles.Single(role => role.IsOwnerRole).Id;
        Check(!organization.AssignRole(targetId, ownerRoleId, now), "ordinary role assignment cannot create another owner");
        Check(!organization.TransferOwnership(administratorId, targetId, now) && !organization.TransferOwnership(ownerId, ownerId, now) && !organization.TransferOwnership(ownerId, Guid.NewGuid(), now), "domain rejects nonowner, self and nonmember transfers");
        Check(!organization.RemoveMember(ownerId, now), "the sole owner cannot leave or be removed");
        await context.SaveChangesAsync();
    },
        verifyMigration: async (context, _) =>
    {
        // The current entity model has columns absent from the historical schema.
        Check(await context.Database.ExecuteSqlAsync($"UPDATE OrganizationMembers SET IsOwner = 1 WHERE OrganizationId = {organizationId} AND UserId = {targetId}") == 1,
            "historical schema accepts a duplicate owner flag");
        await context.Database.ExecuteSqlAsync($"INSERT INTO OrganizationMemberRoles (OrganizationId, UserId, RoleId, AssignedAtUtc) VALUES ({organizationId}, {targetId}, {ownerRoleId}, {now})");
        await context.GetService<IMigrator>().MigrateAsync();
        Check(await context.Set<OrganizationMember>().CountAsync(member => member.OrganizationId == organizationId && member.IsOwner) == 1, "migration removes duplicate owner flags");
        Check(await context.OrganizationMemberRoles.CountAsync(assignment => assignment.OrganizationId == organizationId && assignment.RoleId == ownerRoleId) == 1, "migration removes duplicate owner-role assignments");
        Check((await context.Organizations.AsNoTracking().SingleAsync()).OwnerUserId == ownerId, "migration preserves the recorded owner");
        var upgraded = (await seed.ServiceProvider.GetRequiredService<IOrganizationRepository>().GetByIdAsync(organizationId))!;
        Check(!upgraded.IsOwner(targetId) && !upgraded.HasPermission(targetId, OrganizationPermissions.Administrator), "upgrade does not grant ownership authority to the former duplicate");
        context.ChangeTracker.Clear();
        try
        {
            await context.Database.ExecuteSqlAsync($"UPDATE OrganizationMembers SET IsOwner = 1 WHERE OrganizationId = {organizationId} AND UserId = {targetId}");
            throw new Exception("Duplicate owner accepted by database");
        }
        catch (SqlException error) when (error.Number is 2601 or 2627) {Console.WriteLine("PASS ownership: database prevents a second owner");}
    });
}

async Task<OrganizationRoleResponse[]> ReadRoles()
{
    await using var scope = provider.CreateAsyncScope();
    var result = await scope.ServiceProvider.GetRequiredService<ISender>().Send(new ListOrganizationRolesQuery(organizationId, ownerId));
    return result.Value!.ToArray();
}

async Task<Result<Unit>> Reorder(Guid actor, IReadOnlyList<Guid> expectedOrder, IReadOnlyList<Guid> order)
{
    await using var scope = provider.CreateAsyncScope();
    return await scope.ServiceProvider.GetRequiredService<ISender>().Send(new ReorderOrganizationRolesCommand(organizationId, actor, expectedOrder, order));
}

var initialRoles = await ReadRoles();
var initialOrder = initialRoles.Where(role => !role.IsOwnerRole && !role.IsDefaultRole).Select(role => role.Id).ToArray();
var lowerOrder = initialOrder[1..];
var protectedRoleId = initialRoles.Single(role => role.IsOwnerRole).Id;
Check((await Reorder(administratorId, lowerOrder, [lowerOrder[1], protectedRoleId])).Error?.Type == ErrorType.Forbidden,
    "a role order draft cannot move the protected role");
Check((await Reorder(administratorId, lowerOrder, [lowerOrder[1], initialOrder[0]])).Error?.Type == ErrorType.Forbidden,
    "a role order draft cannot move the administrator's own role");
Check((await Reorder(administratorId, lowerOrder, lowerOrder.Reverse().ToArray())).IsSuccess,
    "an administrator can save a new order for roles below their own");

var updatedOrder = (await ReadRoles()).Where(role => !role.IsOwnerRole && !role.IsDefaultRole).Select(role => role.Id).ToArray();
Check(updatedOrder.SequenceEqual([initialOrder[0], lowerOrder[1], lowerOrder[0]]), "SQL persists the complete custom role order");
var drafts = new[] {initialOrder, updatedOrder.Reverse().ToArray()};
var orderResults = await Task.WhenAll(drafts.Select(order => Reorder(ownerId, updatedOrder, order)));
Check(orderResults.Count(result => result.IsSuccess) == 1 && orderResults.Count(result => result.Error?.Type == ErrorType.Conflict) == 1,
    "competing drafts from the same role order allow one winner");
var winningOrder = drafts[Array.FindIndex(orderResults, result => result.IsSuccess)];
var finalOrder = await ReadRoles();
Check(finalOrder.Where(role => !role.IsOwnerRole && !role.IsDefaultRole).Select(role => role.Id).SequenceEqual(winningOrder),
    "the losing draft leaves the winning order intact");
Check(finalOrder[0].IsOwnerRole && finalOrder[^1].IsDefaultRole, "saving role order keeps protected roles pinned");
Check((await Reorder(ownerId, updatedOrder, winningOrder)).IsSuccess, "retrying an already saved order is idempotent");

async Task<Result<Unit>> Transfer(Guid actor, Guid target)
{
    await using var scope = provider.CreateAsyncScope();
    return await scope.ServiceProvider.GetRequiredService<ISender>().Send(new TransferOrganizationOwnershipCommand(organizationId, target, actor));
}
Check(!(await Transfer(administratorId, targetId)).IsSuccess, "Administrator cannot transfer an organization they do not own");
Check(!(await Transfer(Guid.NewGuid(), targetId)).IsSuccess && !(await Transfer(ownerId, Guid.NewGuid())).IsSuccess, "outsiders and nonmember targets are rejected");
Check(!(await Transfer(ownerId, ownerId)).IsSuccess, "self transfer is rejected");
Check((await Transfer(ownerId, targetId)).IsSuccess, "current owner can transfer ownership to an existing member");
await using (var read = provider.CreateAsyncScope())
{
    var org = (await read.ServiceProvider.GetRequiredService<IOrganizationRepository>().GetByIdAsync(organizationId))!;
    Check(org.OwnerUserId == targetId && org.Members.Count(member => member.IsOwner) == 1 && org.IsOwner(targetId), "owner ID and flag agree after transfer");
    Check(org.Members.Single(member => member.UserId == ownerId).RoleAssignments.All(assignment => org.Roles.Single(role => role.Id == assignment.RoleId).IsOwnerRole == false), "former owner loses the protected role");
    Check(org.HasMember(ownerId) && org.HasPermission(ownerId, OrganizationPermissions.ManageBugReports) && !org.HasPermission(ownerId, OrganizationPermissions.Administrator), "former owner remains a member and retains only their other roles");
}
Check(!(await Transfer(ownerId, administratorId)).IsSuccess, "former owner cannot transfer again using a stale session");
Check((await Transfer(targetId, ownerId)).IsSuccess, "new owner can transfer back");
var concurrent = await Task.WhenAll(Transfer(ownerId, targetId), Transfer(ownerId, administratorId));
Check(concurrent.Count(result => result.IsSuccess) == 1, "simultaneous transfers allow exactly one winner");
await using (var final = provider.CreateAsyncScope())
{
    var org = (await final.ServiceProvider.GetRequiredService<IOrganizationRepository>().GetByIdAsync(organizationId))!;
    Check(org.Members.Count(member => member.IsOwner) == 1 && org.Members.Single(member => member.IsOwner).UserId == org.OwnerUserId, "simultaneous transfers cannot produce multiple owners");
}
Console.WriteLine("Ownership migration and SQL checks completed; disposable database will be removed.");
