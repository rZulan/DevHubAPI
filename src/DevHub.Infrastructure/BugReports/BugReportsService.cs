using System.Data;
using System.Net.Mail;
using System.Text.Json;
using DevHub.Application.Abstractions.Persistence;
using DevHub.Application.BugReports;
using DevHub.Application.Common;
using DevHub.Application.Connections;
using DevHub.Application.Ideas;
using DevHub.Domain.Organizations;
using DevHub.Domain.Projects;
using DevHub.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using DevHub.Application.Notifications;

namespace DevHub.Infrastructure.BugReports;

internal sealed class BugReportsService(ApplicationDbContext db, IIdeasService access, IOrganizationRepository organizations, IWorkshopActivity activity,
    DevHub.Infrastructure.Workshops.WorkshopStorage storage, IConnectionEvents events) : IBugReportsService
{
    private static readonly ConnectionNodeRef BugsTool = new("bug-reports");

    private Task QueueReport(Guid organizationId, Guid actor, BugReport report, string kind, CancellationToken ct, string? previousStatus = null)
    {
        var fields = new Dictionary<string, string>
        {
            ["status"] = report.Status, ["priority"] = report.Priority, ["source"] = report.Source,
            ["categoryId"] = report.CategoryId?.ToString() ?? "", ["reference"] = report.Reference
        };
        if (previousStatus is not null) fields["previousStatus"] = previousStatus;
        return events.Enqueue(organizationId, report.ProjectId, actor, new(new("bug-report", report.Id.ToString()), kind, fields, [BugsTool]), ct);
    }

    private static readonly Error Missing = new("Bugs.NotFound", "The report or submission link is unavailable.", ErrorType.NotFound);
    private static readonly Error Conflict = new("Bugs.Conflict", "This item changed in another session. Reload and try again.", ErrorType.Conflict);
    private static Error Invalid(string message) => new("Bugs.Invalid", message, ErrorType.Validation);
    private static readonly BugStatusResponse[] DefaultStatuses =
        [new("new", "Pending", true), new("triaged", "Open", true), new("closed", "Closed", true)];
    private static bool ValidPriority(string priority) => priority is "low" or "medium" or "high" or "critical";
    private async Task<Error?> Access(BugScope scope, CancellationToken ct, string? permission = null)
    {
        if (!await access.CanView(scope.OrganizationId, scope.ProjectId, scope.UserId, ct)) return Missing;
        if (permission is null || (await organizations.GetAccessForUserAsync(scope.OrganizationId, scope.UserId, ct))?.HasPermission(scope.UserId, permission) == true)
            return null;
        var label = permission == OrganizationPermissions.ManageBugReports ? "Manage issues" : permission;
        return new("Bugs.Forbidden", $"You need the {label} permission for this action.", ErrorType.Forbidden);
    }
    private Task<List<BugCategoryResponse>> Categories(Guid projectId, CancellationToken ct) => db.BugCategories.AsNoTracking().Where(c => c.ProjectId == projectId).OrderBy(c => c.Name).Select(c => new BugCategoryResponse(c.Id, c.Name, c.Archived)).ToListAsync(ct);
    private async Task<BugWorkflowResponse> ReadWorkflow(Guid projectId, BugReportWorkflow? saved, CancellationToken ct)
    {
        if (saved is not null) return new(saved.Revision, JsonSerializer.Deserialize<BugStatusResponse[]>(saved.StatusesJson)!);

        // Existing reports keep their statuses when a project first opens the new workflow.
        var legacyIds = await db.BugReports.AsNoTracking().Where(r => r.ProjectId == projectId && (r.Status == "in-progress" || r.Status == "resolved"))
            .Select(r => r.Status).Distinct().ToListAsync(ct);
        var statuses = DefaultStatuses.ToList();
        if (legacyIds.Contains("resolved")) statuses.Insert(2, new("resolved", "Resolved", false));
        if (legacyIds.Contains("in-progress")) statuses.Insert(2, new("in-progress", "In progress", false));
        return new(-1, statuses);
    }

    private async Task<BugWorkflowResponse> ReadWorkflow(Guid projectId, CancellationToken ct) =>
        await ReadWorkflow(projectId, await db.BugReportWorkflows.AsNoTracking().SingleOrDefaultAsync(w => w.ProjectId == projectId, ct), ct);

    public async Task<Result<BugWorkflowResponse>> GetWorkflow(BugScope scope, CancellationToken ct)
    {
        if (await Access(scope, ct) is { } error) return Result<BugWorkflowResponse>.Failure(error);
        return Result<BugWorkflowResponse>.Success(await ReadWorkflow(scope.ProjectId, ct));
    }

    public async Task<Result<BugWorkflowResponse>> SaveWorkflow(BugScope scope, SaveBugWorkflowRequest request, CancellationToken ct)
    {
        if (await Access(scope, ct, OrganizationPermissions.ManageBugReports) is { } error) return Result<BugWorkflowResponse>.Failure(error);
        if (request.Statuses is not { Count: >= 3 and <= 30 } || request.Revision is < -1 or int.MaxValue)
            return Result<BugWorkflowResponse>.Failure(Invalid("Use between 3 and 30 statuses."));

        var attempts = 0;
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (attempts++ > 0) db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var saved = await db.BugReportWorkflows.SingleOrDefaultAsync(w => w.ProjectId == scope.ProjectId, ct);
            var current = await ReadWorkflow(scope.ProjectId, saved, ct);
            if (current.Revision != request.Revision) return Result<BugWorkflowResponse>.Failure(Conflict);

            var existing = current.Statuses.ToDictionary(status => status.Id);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var statuses = new List<BugStatusResponse>();
            foreach (var input in request.Statuses)
            {
                var name = input?.Name?.Trim();
                if (string.IsNullOrEmpty(name) || name.Length > 50 || !names.Add(name))
                    return Result<BugWorkflowResponse>.Failure(Invalid("Give each status a unique name of 1–50 characters."));
                var id = input!.Id ?? $"status-{Guid.NewGuid():N}"[..20];
                if (!ids.Add(id) || input.Id is not null && !existing.ContainsKey(id))
                    return Result<BugWorkflowResponse>.Failure(Invalid("This status is unavailable. Reload the status list."));
                var builtIn = existing.TryGetValue(id, out var status) && status.BuiltIn;
                if (builtIn && name != status!.Name)
                    return Result<BugWorkflowResponse>.Failure(Invalid("Pending, Open, and Closed cannot be renamed."));
                statuses.Add(new(id, name, builtIn));
            }
            if (statuses[0].Id != "new" || statuses[^1].Id != "closed" ||
                !statuses.Where(s => s.BuiltIn).Select(s => s.Id).SequenceEqual(DefaultStatuses.Select(s => s.Id)))
                return Result<BugWorkflowResponse>.Failure(Invalid("Keep Pending first, Open between the other built-in statuses, and Closed last."));

            var removed = existing.Keys.Where(id => !ids.Contains(id)).ToArray();
            if (removed.Length > 0 && await db.BugReports.AnyAsync(r => r.ProjectId == scope.ProjectId && removed.Contains(r.Status), ct))
                return Result<BugWorkflowResponse>.Failure(Invalid("Move active and archived issues to another status before removing a status in use."));

            var json = JsonSerializer.Serialize(statuses);
            if (saved is null) {saved = BugReportWorkflow.Create(scope.ProjectId, json); db.BugReportWorkflows.Add(saved);}
            else saved.Update(json);
            await activity.Queue(new(scope.OrganizationId, scope.UserId, "bug-settings", "Issue statuses", scope.ProjectId, scope.ProjectId, scope.ProjectId), ct);
            try {await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);}
            catch (PersistenceConcurrencyException) {return Result<BugWorkflowResponse>.Failure(Conflict);}
            catch (UniqueConstraintViolationException) {return Result<BugWorkflowResponse>.Failure(Conflict);}
            return Result<BugWorkflowResponse>.Success(new(saved.Revision, statuses));
        });
    }

    public async Task<Result<BugInboxResponse>> List(BugScope scope, string? status, Guid? categoryId, string? search, int page, CancellationToken ct, bool archived = false, string? sort = null)
    {
        if (await Access(scope, ct) is { } error) return Result<BugInboxResponse>.Failure(error);
        if (page < 0 || page > 10000 || status?.Length > 20 || search?.Length > 200 || sort is not (null or "newest" or "oldest" or "title"))
            return Result<BugInboxResponse>.Failure(Invalid("Invalid issue filters or sort order."));
        var workflow = await ReadWorkflow(scope.ProjectId, ct);
        var all = db.BugReports.AsNoTracking().Where(r => r.ProjectId == scope.ProjectId && r.Archived == archived);
        var query = all;
        if (status is not null) query = query.Where(r => r.Status == status);
        if (categoryId is not null) query = query.Where(r => r.CategoryId == categoryId);
        if (!string.IsNullOrWhiteSpace(search)) {var term = search.Trim(); query = query.Where(r => r.Title.Contains(term) || r.Email.Contains(term) || r.Reference.Contains(term));}
        var total = await query.CountAsync(ct);
        var ordered = sort switch
        {
            "oldest" => query.OrderBy(r => r.CreatedAtUtc),
            "title" => query.OrderBy(r => r.Title),
            _ => query.OrderByDescending(r => r.CreatedAtUtc)
        };
        var items = await ordered.ThenBy(r => r.Id).Skip(page * 25).Take(25)
            .Select(r => new BugSummary(r.Id, r.Reference, r.Email, r.Title, r.Status, r.Priority, r.CategoryId, r.Source, r.CreatedAtUtc, r.Attachments.Count, r.Archived)).ToListAsync(ct);
        var statusCounts = await all.GroupBy(r => r.Status).Select(group => new { Status = group.Key, Count = group.Count() })
            .ToDictionaryAsync(group => group.Status, group => group.Count, ct);
        var resolved = statusCounts.GetValueOrDefault("resolved") + statusCounts.GetValueOrDefault("closed");
        return Result<BugInboxResponse>.Success(new(items, total, statusCounts.GetValueOrDefault("new"), statusCounts.Values.Sum() - resolved,
            resolved, await Categories(scope.ProjectId, ct), statusCounts, workflow));
    }
    private IQueryable<BugDetail> Details(Guid projectId, Guid reportId) => db.BugReports.AsNoTracking().Where(r => r.ProjectId == projectId && r.Id == reportId)
        .Select(r => new BugDetail(r.Id, r.Reference, r.Email, r.Title, r.Description, r.Steps, r.Environment, r.Status, r.Priority, r.CategoryId, r.InternalNotes, r.Source, r.CreatedAtUtc, r.UpdatedAtUtc, r.Revision, r.Attachments.Select(a => new BugAttachmentResponse(a.Id, a.FileName, a.ContentType, a.Size)).ToList(), r.Archived));
    public async Task<Result<BugDetail>> Get(BugScope scope, Guid reportId, CancellationToken ct)
    {
        if (await Access(scope, ct) is { } error) return Result<BugDetail>.Failure(error);
        var report = await Details(scope.ProjectId, reportId).SingleOrDefaultAsync(ct);
        return report is null ? Result<BugDetail>.Failure(Missing) : Result<BugDetail>.Success(report);
    }
    public async Task<Result<BugDetail>> Triage(BugScope scope, Guid reportId, TriageBugRequest request, CancellationToken ct)
    {
        if (await Access(scope, ct, OrganizationPermissions.ManageBugReports) is { } error) return Result<BugDetail>.Failure(error);
        if (!ValidPriority(request.Priority) || request.InternalNotes is null || request.InternalNotes.Length > 10000 || request.Revision < 0 || request.Revision == int.MaxValue) return Result<BugDetail>.Failure(Invalid("Invalid priority or internal notes."));
        var attempts = 0;
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (attempts++ > 0) db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var workflow = await ReadWorkflow(scope.ProjectId, ct);
            if (!workflow.Statuses.Any(status => status.Id == request.Status))
                return Result<BugDetail>.Failure(Invalid("Choose a status from this project."));
            var result = await SaveTriage(scope, reportId, request, ct);
            if (result.IsSuccess) await tx.CommitAsync(ct);
            return result;
        });
    }

    private async Task<Result<BugDetail>> SaveTriage(BugScope scope, Guid reportId, TriageBugRequest request, CancellationToken ct)
    {
        var report = await db.BugReports.SingleOrDefaultAsync(r => r.ProjectId == scope.ProjectId && r.Id == reportId, ct);
        if (report is null) return Result<BugDetail>.Failure(Missing);
        if (report.Revision != request.Revision) return Result<BugDetail>.Failure(Conflict);
        if (request.CategoryId is { } category && !await db.BugCategories.AnyAsync(c => c.ProjectId == scope.ProjectId && c.Id == category && (!c.Archived || report.CategoryId == category), ct)) return Result<BugDetail>.Failure(Invalid("Choose an active category from this project."));
        var previousStatus = report.Status;
        var previousPriority = report.Priority;
        var previousCategory = report.CategoryId;
        var notesChanged = report.InternalNotes != request.InternalNotes.Trim();
        var changed = previousStatus != request.Status || previousPriority != request.Priority || previousCategory != request.CategoryId || notesChanged;
        report.Triage(request.Status, request.Priority, request.CategoryId, request.InternalNotes, DateTimeOffset.UtcNow);
        if (changed) await activity.Queue(new(scope.OrganizationId, scope.UserId, "bug-updated", report.Title, report.Id, report.Id, scope.ProjectId), ct);
        if (previousStatus != report.Status) await QueueReport(scope.OrganizationId, scope.UserId, report, "report-status-changed", ct, previousStatus);
        if (previousPriority != report.Priority) await QueueReport(scope.OrganizationId, scope.UserId, report, "report-priority-changed", ct);
        if (previousCategory != report.CategoryId)
        {
            await QueueReport(scope.OrganizationId, scope.UserId, report, "report-category-changed", ct);
            if (previousCategory is { } oldCategory)
                await events.Enqueue(scope.OrganizationId, scope.ProjectId, scope.UserId, new(new("bug-category", oldCategory.ToString()),
                    "report-uncategorized", new Dictionary<string, string> { ["reference"] = report.Reference }, [BugsTool]), ct);
            if (report.CategoryId is { } newCategory)
                await events.Enqueue(scope.OrganizationId, scope.ProjectId, scope.UserId, new(new("bug-category", newCategory.ToString()),
                    "report-categorized", new Dictionary<string, string> { ["reference"] = report.Reference }, [BugsTool]), ct);
        }
        if (notesChanged) await QueueReport(scope.OrganizationId, scope.UserId, report, "report-notes-changed", ct);
        try {await db.SaveChangesAsync(ct);} catch (PersistenceConcurrencyException) {return Result<BugDetail>.Failure(Conflict);}
        return await Get(scope, reportId, ct);
    }
    public async Task<Result<BugDetail>> Archive(BugScope scope, Guid reportId, ArchiveBugRequest request, CancellationToken ct)
    {
        if (await Access(scope, ct, OrganizationPermissions.ManageBugReports) is { } error) return Result<BugDetail>.Failure(error);
        var report = await db.BugReports.SingleOrDefaultAsync(r => r.ProjectId == scope.ProjectId && r.Id == reportId, ct);
        if (report is null) return Result<BugDetail>.Failure(Missing);
        if (report.Revision != request.Revision || request.Revision == int.MaxValue) return Result<BugDetail>.Failure(Conflict);
        if (report.Archived == request.Archived) return await Get(scope, reportId, ct);
        report.SetArchived(request.Archived, DateTimeOffset.UtcNow);
        await activity.Queue(new(scope.OrganizationId, scope.UserId, "bug-updated", report.Title, report.Id, report.Id, scope.ProjectId), ct);
        try {await db.SaveChangesAsync(ct);} catch (PersistenceConcurrencyException) {return Result<BugDetail>.Failure(Conflict);}
        return await Get(scope, reportId, ct);
    }
    public async Task<Result<BugAttachmentDownload>> Download(BugScope scope, Guid reportId, Guid attachmentId, CancellationToken ct)
    {
        if (await Access(scope, ct) is { } error) return Result<BugAttachmentDownload>.Failure(error);
        if (!await db.BugReports.AnyAsync(r => r.ProjectId == scope.ProjectId && r.Id == reportId, ct)) return Result<BugAttachmentDownload>.Failure(Missing);
        var attachment = await db.BugReportAttachments.AsNoTracking().Where(a => a.Id == attachmentId && a.BugReportId == reportId).Select(a => new BugAttachmentDownload(a.FileName, a.ContentType, a.Content)).SingleOrDefaultAsync(ct);
        return attachment is null ? Result<BugAttachmentDownload>.Failure(Missing) : Result<BugAttachmentDownload>.Success(attachment);
    }
    public async Task<Result<BugCategoryResponse>> SaveCategory(BugScope scope, Guid? id, string name, bool archived, CancellationToken ct)
    {
        if (await Access(scope, ct, OrganizationPermissions.ManageBugReports) is { } error) return Result<BugCategoryResponse>.Failure(error);
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 50) return Result<BugCategoryResponse>.Failure(Invalid("Category names must be 1–50 characters."));
        var category = id is null ? null : await db.BugCategories.SingleOrDefaultAsync(c => c.ProjectId == scope.ProjectId && c.Id == id, ct);
        if (id is not null && category is null) return Result<BugCategoryResponse>.Failure(Missing);
        if (id is null && await db.BugCategories.CountAsync(c => c.ProjectId == scope.ProjectId, ct) >= 100) return Result<BugCategoryResponse>.Failure(Invalid("This project has reached its 100-category limit. Rename or restore an existing category."));
        var normalized = name.Trim().ToUpperInvariant();
        if (await db.BugCategories.AnyAsync(c => c.ProjectId == scope.ProjectId && c.Id != id && c.NormalizedName == normalized, ct)) return Result<BugCategoryResponse>.Failure(Invalid("A category with this name already exists, including archived categories."));
        var previousName = category?.Name;
        var previousArchived = category?.Archived;
        var changed = category is null || previousName != name.Trim() || previousArchived != archived;
        if (category is null) {category = BugCategory.Create(scope.ProjectId, name); db.BugCategories.Add(category);}
        category.Update(name, archived);
        if (changed) await activity.Queue(new(scope.OrganizationId, scope.UserId, "bug-settings", "Bug report categories", scope.ProjectId, scope.ProjectId, scope.ProjectId), ct);
        if (changed)
        {
            var source = new ConnectionNodeRef("bug-category", category.Id.ToString());
            var fields = new Dictionary<string, string> { ["name"] = category.Name, ["archived"] = category.Archived ? "true" : "false" };
            if (previousName is null) await events.Enqueue(scope.OrganizationId, scope.ProjectId, scope.UserId, new(source, "category-created", fields, [BugsTool]), ct);
            else
            {
                if (previousName != category.Name) await events.Enqueue(scope.OrganizationId, scope.ProjectId, scope.UserId, new(source, "category-renamed", fields, [BugsTool]), ct);
                if (previousArchived != category.Archived) await events.Enqueue(scope.OrganizationId, scope.ProjectId, scope.UserId,
                    new(source, category.Archived ? "category-archived" : "category-restored", fields, [BugsTool]), ct);
            }
        }
        try {await db.SaveChangesAsync(ct);} catch (UniqueConstraintViolationException) {return Result<BugCategoryResponse>.Failure(Invalid("A category with this name already exists."));}
        return Result<BugCategoryResponse>.Success(new(category.Id, category.Name, category.Archived));
    }
    public async Task<Result<BugReceipt>> SubmitTeam(BugScope scope, SubmitBugRequest request, CancellationToken ct)
    {
        if (await Access(scope, ct, OrganizationPermissions.ReportIssues) is { } accessError) return Result<BugReceipt>.Failure(accessError);
        var email = (await db.Users.AsNoTracking().Where(user => user.Id == scope.UserId).Select(user => user.Email).SingleOrDefaultAsync(ct))?.Trim();
        if (email is null) return Result<BugReceipt>.Failure(Missing);
        if (string.IsNullOrWhiteSpace(email) || email.Length > 254 || !MailAddress.TryCreate(email, out var mail) || mail.Address != email)
            return Result<BugReceipt>.Failure(Invalid("A valid account email is required to report an issue."));
        if (request.SubmissionId == Guid.Empty || string.IsNullOrWhiteSpace(request.Title) || request.Title.Length > 200 ||
            string.IsNullOrWhiteSpace(request.Description) || request.Description.Length > 20000 || request.Steps is null || request.Steps.Length > 10000 ||
            request.Environment is null || request.Environment.Length > 1000 || !ValidPriority(request.Priority))
            return Result<BugReceipt>.Failure(Invalid("Enter a title, description, and priority within the supported lengths."));
        if (request.Attachments.Count > BugFileValidation.MaxFiles || request.Attachments.Sum(f => (long)f.Content.Length) > BugFileValidation.MaxTotalBytes) return Result<BugReceipt>.Failure(Invalid("Attach up to 5 files, 10 MB each and 25 MB total."));
        var files = request.Attachments.Select(f => (Name: BugFileValidation.SafeName(f.FileName), f.Content)).ToList();
        if (files.Any(f => BugFileValidation.ContentType(f.Name, f.Content) is null)) return Result<BugReceipt>.Failure(Invalid("An attachment is empty, too large, or its content does not match a supported file type. Use PNG, JPG, GIF, WebP, PDF, ZIP, MP4, WebM, or UTF-8 text, log, CSV, JSON files."));
        var (organizationId, projectId, userId) = scope;
        var attempts = 0;
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (attempts++ > 0) db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            if (files.Count > 0 && !await storage.Lock(ct))
                return Result<BugReceipt>.Failure(new("Workshop.StorageBusy", "Attachment storage is busy. Your selected files are preserved; please retry shortly.", ErrorType.Throttled, RetryAfterSeconds: 5));
            var previous = await db.BugReports.AsNoTracking().Where(r => r.ProjectId == projectId && r.SubmissionId == request.SubmissionId).Select(r => new {r.Reference, r.Email}).SingleOrDefaultAsync(ct);
            if (previous is not null) return previous.Email.Equals(email, StringComparison.OrdinalIgnoreCase) ? Result<BugReceipt>.Success(new(previous.Reference)) : Result<BugReceipt>.Failure(Conflict);
            if (request.CategoryId is { } categoryId && !await db.BugCategories.AnyAsync(c => c.ProjectId == projectId && c.Id == categoryId && !c.Archived, ct)) return Result<BugReceipt>.Failure(Invalid("This category is no longer available. Refresh the form and choose an active category."));
            if (await storage.Check(organizationId, files.Sum(file => (long)file.Content.Length), ct) is { } storageError)
                return Result<BugReceipt>.Failure(storageError);
            var report = BugReport.Create(projectId, request.SubmissionId, email, request.Title, request.Description, request.Steps, request.Environment, request.CategoryId, request.Priority, "team", DateTimeOffset.UtcNow);
            foreach (var file in files) report.Attachments.Add(BugReportAttachment.Create(report.Id, file.Name, BugFileValidation.ContentType(file.Name, file.Content)!, file.Content));
            db.BugReports.Add(report);
            await activity.Queue(new(organizationId, userId, "bug-created", report.Title, report.Id, report.Id, projectId), ct);
            await QueueReport(organizationId, userId, report, "report-submitted", ct);
            if (report.CategoryId is { } submittedCategory)
                await events.Enqueue(organizationId, projectId, userId, new(new("bug-category", submittedCategory.ToString()),
                    "report-categorized", new Dictionary<string, string> { ["reference"] = report.Reference }, [BugsTool]), ct);
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            return Result<BugReceipt>.Success(new(report.Reference));
        });
    }
}
