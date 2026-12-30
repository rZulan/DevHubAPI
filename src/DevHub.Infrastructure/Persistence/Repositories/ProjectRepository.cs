using DevHub.Application.Abstractions.Persistence;
using DevHub.Application.Projects;
using DevHub.Domain.Projects;
using DevHub.Domain.Teams;
using DevHub.Domain.Todos;
using Microsoft.EntityFrameworkCore;

namespace DevHub.Infrastructure.Persistence.Repositories;

internal sealed class ProjectRepository(ApplicationDbContext dbContext) : IProjectRepository
{
    public Task<Project?> GetByIdAsync(
        Guid organizationId,
        Guid id,
        CancellationToken cancellationToken = default) =>
        dbContext.Projects.SingleOrDefaultAsync(
            project => project.Id == id && project.OrganizationId == organizationId,
            cancellationToken);

    public async Task<IReadOnlyList<Project>> ListVisibleAsync(
        Guid organizationId,
        Guid userId,
        bool includeAll,
        CancellationToken cancellationToken = default) =>
        await VisibleTo(dbContext, organizationId, userId, includeAll)
            .OrderBy(project => project.Name)
            .ToListAsync(cancellationToken);

    internal static IQueryable<Project> VisibleTo(ApplicationDbContext db, Guid organizationId, Guid userId, bool includeAll) =>
        db.Projects.AsNoTracking().Where(project => project.OrganizationId == organizationId &&
            (includeAll || db.Set<TeamMember>().Any(member => member.TeamId == project.TeamId && member.UserId == userId)));

    public async Task<IReadOnlyList<ProjectCardResponse>> ListCardsAsync(Guid organizationId, Guid userId, bool includeAll, CancellationToken ct)
    {
        var visible = VisibleTo(dbContext, organizationId, userId, includeAll);
        var cards = await visible.OrderBy(project => project.Name).Select(project => new
        {
            project.Id,
            Appearance = new ProjectCardAppearance(project.CardIcon, project.CardTone, project.CardCoverImage, project.CardIconImage, project.CardCoverFit),
            Todo = dbContext.Set<Todo>().Where(todo => todo.ProjectId == project.Id)
                .OrderByDescending(todo => todo.UpdatedAtUtc ?? todo.CreatedAtUtc).ThenBy(todo => todo.Id)
                .Select(todo => new ProjectToolActivity("todo-board", todo.Name, todo.Id, todo.UpdatedAtUtc ?? todo.CreatedAtUtc))
                .FirstOrDefault(),
            Issue = dbContext.BugReports.Where(report => report.ProjectId == project.Id && !report.Archived)
                .OrderByDescending(report => report.UpdatedAtUtc ?? report.CreatedAtUtc).ThenBy(report => report.Id)
                .Select(report => new ProjectToolActivity("bug-report", report.Title, report.Id, report.UpdatedAtUtc ?? report.CreatedAtUtc))
                .FirstOrDefault(),
        }).ToListAsync(ct);

        var documents = await (
            from document in dbContext.ProjectDocuments.AsNoTracking()
            join project in visible on document.ProjectId equals project.Id
            where document.UpdatedAtUtc != null && document.ContentJson != null &&
                (document.ToolType == "notes" || document.ToolType == "wiki" || document.ToolType == "erd" ||
                 document.ToolType == "uml" || document.ToolType == "sdlc" || document.ToolType == "calendar")
            select new
            {
                document.ProjectId,
                Activity = new ProjectToolActivity(document.ToolType, null, null, document.UpdatedAtUtc!.Value),
            }).ToListAsync(ct);
        var activityByProject = documents.ToLookup(document => document.ProjectId, document => document.Activity);

        return cards.Select(card => new ProjectCardResponse(card.Id, card.Appearance,
            activityByProject[card.Id].Concat(new[] { card.Todo, card.Issue }.OfType<ProjectToolActivity>())
                .OrderByDescending(activity => activity.OccurredAtUtc).ThenBy(activity => activity.Kind).Take(3).ToArray())).ToArray();
    }

    public Task<bool> NameExistsAsync(
        Guid organizationId,
        string name,
        Guid? excludingId = null,
        CancellationToken cancellationToken = default)
    {
        var normalizedName = Project.NormalizeName(name);
        return dbContext.Projects.AnyAsync(
            project => project.OrganizationId == organizationId &&
                       project.NormalizedName == normalizedName &&
                       (!excludingId.HasValue || project.Id != excludingId.Value),
            cancellationToken);
    }

    public void Add(Project project) => dbContext.Projects.Add(project);
    public void Remove(Project project) => dbContext.Projects.Remove(project);
}
