using DevHub.Application.Abstractions.Persistence;
using DevHub.Application.Common;
using DevHub.Application.Todos;
using DevHub.Domain.Organizations;
using DevHub.Domain.Todos;
using DevHub.Domain.Notifications;
using DevHub.Application.Notifications;
using DevHub.Infrastructure.Persistence;
using DevHub.Infrastructure.Persistence.Repositories;
using DevHub.Infrastructure.ProjectTools;
using DevHub.Infrastructure.Workshops;
using Microsoft.EntityFrameworkCore;

namespace DevHub.Infrastructure.Todos;

internal sealed partial class TodoService(ApplicationDbContext db, IOrganizationRepository organizations, TimeProvider clock, IWorkshopActivity activity,
    DevHub.Application.Workshops.IWorkshopUsage usage, DevHub.Application.Workshops.WorkshopLimits limits, TodoConnectionEvents events,
    ProjectDocumentStore documents, WorkshopStorage storage) : ITodoService
{
    private static readonly Error QueueChanged = new("Todos.QueueChanged", "The queue changed. Try moving the TODO again.", ErrorType.Conflict);
    private static readonly Error InvalidQueueMove = new("Todos.InvalidQueueMove", "Choose a valid queue destination.", ErrorType.Validation);

    public async Task<Result<TodoQueueResponse>> GetQueue(Guid organizationId, Guid projectId, Guid userId, CancellationToken ct)
    {
        if (await CheckAccess(organizationId, projectId, userId, false, ct) is { } error) return Result<TodoQueueResponse>.Failure(error);
        return Result<TodoQueueResponse>.Success(await documents.GetTodoQueue(organizationId, projectId, ct));
    }

    public async Task<Result<TodoQueueResponse>> MoveInQueue(Guid organizationId, Guid projectId, Guid todoId, Guid userId,
        MoveTodoInQueueRequest request, CancellationToken ct)
    {
        if (await CheckAccess(organizationId, projectId, userId, true, ct) is { } error) return Result<TodoQueueResponse>.Failure(error);
        if (request.Section is not ("queued" or "unqueued" or "finished") || request.Section != "queued" && request.BeforeId.HasValue)
            return Result<TodoQueueResponse>.Failure(InvalidQueueMove);

        var current = await documents.GetTodoQueue(organizationId, projectId, ct);
        if (current.Revision != request.Revision) return Result<TodoQueueResponse>.Failure(QueueChanged);
        var todo = await db.Set<Todo>().AsNoTracking().Include(board => board.Tasks)
            .SingleOrDefaultAsync(board => board.ProjectId == projectId && board.Id == todoId, ct);
        if (todo is null) return Result<TodoQueueResponse>.Failure(Missing);
        if (todo.IsFinished()) return Result<TodoQueueResponse>.Failure(new("Todos.AlreadyFinished",
            "Reopen a task on this board before moving the TODO out of Finished.", ErrorType.Conflict));

        var queued = current.Order.QueuedIds.Where(id => id != todoId).ToList();
        var finished = current.Order.FinishedIds.Where(id => id != todoId).ToList();
        if (request.Section == "queued")
        {
            var position = request.BeforeId is { } beforeId ? queued.IndexOf(beforeId) : queued.Count;
            if (position < 0) return Result<TodoQueueResponse>.Failure(InvalidQueueMove);
            queued.Insert(position, todoId);
        }
        else if (request.Section == "finished") finished.Insert(0, todoId);

        var order = new TodoQueueOrder(queued, finished);
        if (!await documents.SaveTodoQueue(organizationId, projectId, userId, current.Revision, order, ct))
            return Result<TodoQueueResponse>.Failure(QueueChanged);
        return Result<TodoQueueResponse>.Success(new(current.Revision + 1, order));
    }

    private async Task QueueAssignmentChanges(Guid orgId, Guid actor, Todo todo, TodoTask task, IReadOnlySet<Guid> previous, CancellationToken ct)
    {
        var current = task.Assignees.Select(a => a.UserId).ToHashSet();
        foreach (var added in current.Except(previous)) await events.TaskEvent(orgId, actor, todo, task, "assignee-added", ct, person: added.ToString());
        foreach (var removed in previous.Except(current)) await events.TaskEvent(orgId, actor, todo, task, "assignee-removed", ct, person: removed.ToString());
    }
    private Task<Error?> ReserveCreation(Guid userId, CancellationToken ct) => usage.Reserve(
        [new($"create-user:{userId:N}", limits.CreatesPerMinute, 1, TimeSpan.FromMinutes(1))], ct);
    private static readonly Error Missing = new("Todos.NotFound", "The TODO or project was not found.", ErrorType.NotFound);
    private static readonly Error Forbidden = new("Todos.Forbidden", "You need Manage tasks permission to make this change.", ErrorType.Forbidden);
    private async Task<Error?> CheckAccess(Guid organizationId, Guid projectId, Guid userId, bool write, CancellationToken ct)
    {
        var organization = await organizations.GetAccessForUserAsync(organizationId, userId, ct);
        if (organization is null || !await ProjectRepository.VisibleTo(db, organizationId, userId,
            organization.HasPermission(userId, OrganizationPermissions.ViewAllProjects)).AnyAsync(project => project.Id == projectId, ct))
            return Missing;
        return write && !organization.HasPermission(userId, OrganizationPermissions.ManageTasks) ? Forbidden : null;
    }
    private static Error? Validate(object request)
    {
        var errors = new Dictionary<string, string[]>();
        void Text(string key, string? value, int max, bool required = false)
        {
            if ((required && string.IsNullOrWhiteSpace(value)) || value?.Length > max)
                errors[key] = [$"Enter {(required ? "a non-empty value of " : "")}at most {max} characters."];
        }
        void Status(string? value)
        {
            Text("Status", value, 20, true);
        }
        void Dates(DateOnly? start, DateOnly? target)
        {
            if (!TodoSchedule.IsValid(start, target)) errors["TargetDate"] = ["Choose a target date on or after the From date."];
        }
        switch (request)
        {
            case CreateTodoRequest todo:
                Dates(todo.StartDate, todo.TargetDate);
                Text("Name", todo.Name, 150, true);
                Text("Description", todo.Description, 2000);
                break;
            case CreateTodoTaskRequest task:
                Dates(task.StartDate, task.TargetDate);
                Text("Title", task.Title, 150, true);
                Text("Description", task.Description, 2000);
                Status(task.Status);
                break;
            case MoveTodoTaskRequest move:
                Status(move.Status);
                if (move.Position is < 0) errors["Position"] = ["Choose a valid position in the column."];
                if (move.Position.HasValue && !move.BoardRevision.HasValue) errors["BoardRevision"] = ["Include the current board revision."];
                break;
            case UpdateTodoTaskRequest edit:
                Dates(edit.StartDate, edit.TargetDate);
                Text("Title", edit.Title, 150, true);
                Text("Description", edit.Description, 2000);
                Status(edit.Status);
                if (edit.AssigneeIds is null) errors["AssigneeIds"] = ["Choose assignees or leave the list empty."];
                break;
            case UpdateTodoDatesRequest dates:
                Dates(dates.StartDate, dates.TargetDate);
                break;
        }
        return errors.Count == 0 ? null : new Error("Todos.Invalid", "Check the TODO fields.", ErrorType.Validation, errors);
    }
    private async Task<Error?> ValidateAssignee(Guid organizationId, Guid? assigneeId, CancellationToken ct)
    {
        if (assigneeId is null) return null;
        var organization = await organizations.GetByIdAsync(organizationId, ct);
        return organization?.HasMember(assigneeId.Value) == true ? null :
            new Error("Todos.InvalidAssignee", "Choose a current organization member.", ErrorType.Validation);
    }
    private static TodoTaskResponse Map(TodoTask task, Guid projectId) => new(task.Id, task.TodoId, projectId, task.Title, task.Description, task.Status, task.AssigneeId, task.Assignees.Select(a => a.UserId).Order().ToArray(), task.TargetDate, task.StartDate, task.FinishedAtUtc);
    private bool QueueAssignments(Guid organizationId, Guid projectId, Guid actorId, TodoTask task, IEnumerable<Guid> assignees)
    {
        var ids = assignees.ToHashSet();
        foreach (var userId in ids.Except(task.Assignees.Select(a => a.UserId)).Where(id => id != actorId))
            db.UserNotifications.Add(new UserNotification(organizationId, userId, actorId, UserNotification.TaskAssigned,
                task.Title, task.TodoId, task.Id, clock.GetUtcNow(), projectId));
        return !ids.SetEquals(task.Assignees.Select(a => a.UserId));
    }
    private static IOrderedEnumerable<TodoTask> OrderedTasks(Todo todo) =>
        todo.Tasks.OrderBy(t => t.SortOrder ?? int.MaxValue).ThenBy(t => t.CreatedAtUtc).ThenBy(t => t.Id);

    private static TodoResponse Map(Todo todo) => new(todo.Id, todo.ProjectId, todo.Name, todo.Description, todo.TargetDate,
        todo.CreatedAtUtc, OrderedTasks(todo).Select(t => Map(t, todo.ProjectId)).ToArray(), todo.Columns, todo.BoardRevision, todo.StartDate, todo.FinishedAtUtc);
    public async Task<Result<IReadOnlyList<TodoResponse>>> List(Guid organizationId, Guid projectId, Guid userId, CancellationToken ct)
    {
        if (await CheckAccess(organizationId, projectId, userId, false, ct) is { } error) return Result<IReadOnlyList<TodoResponse>>.Failure(error);
        var todos = await db.Set<Todo>().AsNoTracking().Include(t => t.Tasks).ThenInclude(t => t.Assignees).Where(t => t.ProjectId == projectId).OrderByDescending(t => t.CreatedAtUtc).ToListAsync(ct);
        return Result<IReadOnlyList<TodoResponse>>.Success(todos.Select(Map).ToArray());
    }
    public async Task<Result<TodoPageResponse>> ListPage(Guid organizationId, Guid projectId, Guid userId, int page, CancellationToken ct, int pageSize = 12)
    {
        if (await CheckAccess(organizationId, projectId, userId, false, ct) is { } error) return Result<TodoPageResponse>.Failure(error);
        if (pageSize < 1 || pageSize > 100 || page < 0 || page > int.MaxValue / pageSize)
            return Result<TodoPageResponse>.Failure(new Error("Todos.InvalidPage", "Choose a valid page.", ErrorType.Validation));
        var items = await db.Set<Todo>().AsNoTracking().Include(t => t.Tasks).ThenInclude(t => t.Assignees)
            .Where(t => t.ProjectId == projectId).OrderByDescending(t => t.CreatedAtUtc).ThenByDescending(t => t.Id)
            .Skip(page * pageSize).Take(pageSize + 1).ToListAsync(ct);
        return Result<TodoPageResponse>.Success(new(items.Take(pageSize).Select(Map).ToArray(), items.Count > pageSize));
    }
    public async Task<Result<TodoResponse>> Get(Guid organizationId, Guid projectId, Guid todoId, Guid userId, CancellationToken ct)
    {
        if (await CheckAccess(organizationId, projectId, userId, false, ct) is { } error) return Result<TodoResponse>.Failure(error);
        var todo = await db.Set<Todo>().AsNoTracking().Include(t => t.Tasks).ThenInclude(t => t.Assignees)
            .SingleOrDefaultAsync(t => t.Id == todoId && t.ProjectId == projectId, ct);
        return todo is null ? Result<TodoResponse>.Failure(Missing) : Result<TodoResponse>.Success(Map(todo));
    }
    public async Task<Result<TodoResponse>> Create(Guid organizationId, Guid projectId, Guid userId, CreateTodoRequest request, CancellationToken ct)
    {
        if ((Validate(request) ?? await CheckAccess(organizationId, projectId, userId, true, ct)) is { } error) return Result<TodoResponse>.Failure(error);
        if (await ReserveCreation(userId, ct) is { } quotaError) return Result<TodoResponse>.Failure(quotaError);
        var todo = new Todo(projectId, request.Name, request.Description ?? "", request.TargetDate, clock.GetUtcNow(), request.StartDate);
        db.Add(todo);
        await activity.Queue(new(organizationId, userId, "todo-created", todo.Name, todo.Id, todo.Id, projectId), ct);
        await events.Board(organizationId, userId, todo, "board-created", ct);
        await db.SaveChangesAsync(ct);
        return Result<TodoResponse>.Success(Map(todo));
    }
    private static readonly Error InvalidStatus = new("Todos.InvalidStatus", "Choose a column on this TODO board.", ErrorType.Validation);
    private static readonly Error InvalidPosition = new("Todos.InvalidPosition", "Choose a valid position in the column.", ErrorType.Validation);
    private static readonly Error BoardChanged = new("Todos.BoardChanged", "This board changed. Reload it and try again.", ErrorType.Conflict);

    private async Task<bool> SaveBoard(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); return true; }
        catch (PersistenceConcurrencyException) { db.ChangeTracker.Clear(); return false; }
    }

    public async Task<Result<TodoResponse>> UpdateDates(Guid organizationId, Guid projectId, Guid todoId, Guid userId, UpdateTodoDatesRequest request, CancellationToken ct)
    {
        if ((Validate(request) ?? await CheckAccess(organizationId, projectId, userId, true, ct)) is { } error) return Result<TodoResponse>.Failure(error);
        var todo = await db.Set<Todo>().Include(t => t.Tasks).ThenInclude(t => t.Assignees).SingleOrDefaultAsync(t => t.Id == todoId && t.ProjectId == projectId, ct);
        if (todo is null) return Result<TodoResponse>.Failure(Missing);
        if (todo.BoardRevision != request.BoardRevision) return Result<TodoResponse>.Failure(BoardChanged);
        var changed = todo.StartDate != request.StartDate || todo.TargetDate != request.TargetDate;
        todo.SetDates(request.StartDate, request.TargetDate, clock.GetUtcNow());
        todo.TouchBoard(clock.GetUtcNow());
        if (changed)
        {
            await activity.Queue(new(organizationId, userId, "todo-updated", todo.Name, todo.Id, todo.Id, projectId), ct);
            await events.Board(organizationId, userId, todo, "board-dates-changed", ct);
        }
        return await SaveBoard(ct) ? Result<TodoResponse>.Success(Map(todo)) : Result<TodoResponse>.Failure(BoardChanged);
    }

    public async Task<Result<TodoResponse>> ConfigureColumns(Guid organizationId, Guid projectId, Guid todoId, Guid userId, ConfigureTodoColumnsRequest request, CancellationToken ct)
    {
        if (await CheckAccess(organizationId, projectId, userId, true, ct) is { } error) return Result<TodoResponse>.Failure(error);
        if (request.Columns is null || request.Columns.Count == 0 || request.Columns.Any(c => c is null || string.IsNullOrWhiteSpace(c.Id) || c.Id.Length > 20 || !System.Text.RegularExpressions.Regex.IsMatch(c.Id, "^[a-zA-Z0-9_-]+$") || string.IsNullOrWhiteSpace(c.Name) || c.Name.Length > 50)
            || request.Columns.Select(c => c.Id).Distinct().Count() != request.Columns.Count)
            return Result<TodoResponse>.Failure(new Error("Todos.InvalidColumns", "Use at least one column. IDs must be unique and contain 1–20 letters, numbers, underscores, or hyphens. Names must be 1–50 characters.", ErrorType.Validation));
        var todo = await db.Set<Todo>().Include(t => t.Tasks).ThenInclude(t => t.Assignees).SingleOrDefaultAsync(t => t.Id == todoId && t.ProjectId == projectId, ct);
        if (todo is null) return Result<TodoResponse>.Failure(Missing);
        if (todo.BoardRevision != request.BoardRevision) return Result<TodoResponse>.Failure(BoardChanged);
        var previousColumns = todo.Columns;
        var now = clock.GetUtcNow();
        var wasFinished = todo.IsFinished();
        var previousStatuses = todo.Tasks.ToDictionary(task => task.Id, task => task.Status);
        var finishedTasks = todo.Tasks.Where(task => task.Status == previousColumns[^1].Id).Select(task => task.Id).ToHashSet();
        todo.ConfigureColumns(request.Columns, now);
        foreach (var task in todo.Tasks) task.RecordCompletion(finishedTasks.Contains(task.Id), request.Columns[^1].Id, now);
        todo.RecordCompletion(wasFinished, now);
        var updatedColumns = todo.Columns;
        if (!previousColumns.SequenceEqual(updatedColumns))
        {
            await activity.Queue(new(organizationId, userId, "todo-updated", todo.Name, todo.Id, todo.Id, projectId), ct);
            await events.Board(organizationId, userId, todo, "columns-changed", ct);
            var oldColumns = previousColumns.Select((column, index) => (column, index)).ToDictionary(entry => entry.column.Id);
            for (var index = 0; index < updatedColumns.Count; index++)
            {
                var column = updatedColumns[index];
                if (!oldColumns.Remove(column.Id, out var previous)) await events.Column(organizationId, userId, todo, column, "column-added", ct);
                else
                {
                    if (previous.column.Name != column.Name) await events.Column(organizationId, userId, todo, column, "column-renamed", ct);
                    if (previous.index != index) await events.Column(organizationId, userId, todo, column, "column-reordered", ct);
                }
            }
            foreach (var (column, _) in oldColumns.Values) await events.Column(organizationId, userId, todo, column, "column-removed", ct);
            if (previousColumns[^1].Id != updatedColumns[^1].Id)
            {
                await events.Column(organizationId, userId, todo, previousColumns[^1], "column-stopped-being-final", ct);
                await events.Column(organizationId, userId, todo, updatedColumns[^1], "column-became-final", ct);
            }
            foreach (var task in todo.Tasks)
                await events.TaskTransition(organizationId, userId, todo, task, previousStatuses[task.Id], finishedTasks.Contains(task.Id), ct);
            await events.BoardCompletion(organizationId, userId, todo, wasFinished, ct);
        }
        return await SaveBoard(ct) ? Result<TodoResponse>.Success(Map(todo)) : Result<TodoResponse>.Failure(BoardChanged);
    }

    public async Task<Result<TodoTaskResponse>> AddTask(Guid organizationId, Guid projectId, Guid todoId, Guid userId, CreateTodoTaskRequest request, CancellationToken ct)
    {
        if ((Validate(request) ?? await CheckAccess(organizationId, projectId, userId, true, ct)) is { } error) return Result<TodoTaskResponse>.Failure(error);
        var todo = await db.Set<Todo>().Include(t => t.Tasks).SingleOrDefaultAsync(t => t.Id == todoId && t.ProjectId == projectId, ct);
        if (todo is null) return Result<TodoTaskResponse>.Failure(Missing);
        if (!todo.Columns.Any(c => c.Id == request.Status)) return Result<TodoTaskResponse>.Failure(InvalidStatus);
        var ids = request.AssigneeIds ?? (request.AssigneeId is { } id ? new[] { id } : Array.Empty<Guid>());
        foreach (var assigneeId in ids.Distinct())
            if (await ValidateAssignee(organizationId, assigneeId, ct) is { } assigneeError) return Result<TodoTaskResponse>.Failure(assigneeError);
        if (await ReserveCreation(userId, ct) is { } quotaError) return Result<TodoTaskResponse>.Failure(quotaError);
        var now = clock.GetUtcNow();
        var wasFinished = todo.IsFinished();
        var task = new TodoTask(todoId, request.Title, request.Description ?? "", request.Status, now);
        task.RecordCompletion(false, todo.Columns[^1].Id, now);
        task.SetDates(request.StartDate, request.TargetDate, now);
        QueueAssignments(organizationId, projectId, userId, task, ids);
        task.AssignMany(ids, now);
        todo.Tasks.Add(task);
        todo.RecordCompletion(wasFinished, now);
        todo.TouchBoard(now);
        db.Add(task);
        await activity.Queue(new(organizationId, userId, "task-created", task.Title, todoId, task.Id, projectId), ct);
        await events.TaskEvent(organizationId, userId, todo, task, "task-created", ct);
        await events.BoardCompletion(organizationId, userId, todo, wasFinished, ct);
        return await SaveBoard(ct) ? Result<TodoTaskResponse>.Success(Map(task, projectId)) : Result<TodoTaskResponse>.Failure(BoardChanged);
    }

    public async Task<Result<TodoTaskResponse>> AssignTask(Guid organizationId, Guid projectId, Guid todoId, Guid taskId, Guid userId, AssignTodoTaskRequest request, CancellationToken ct)
    {
        if (await CheckAccess(organizationId, projectId, userId, true, ct) is { } error) return Result<TodoTaskResponse>.Failure(error);
        var todo = await db.Set<Todo>().SingleOrDefaultAsync(t => t.Id == todoId && t.ProjectId == projectId, ct);
        if (todo is null) return Result<TodoTaskResponse>.Failure(Missing);
        var task = await db.Set<TodoTask>().Include(t => t.Assignees).SingleOrDefaultAsync(t => t.Id == taskId && t.TodoId == todoId, ct);
        if (task is null) return Result<TodoTaskResponse>.Failure(Missing);
        if (await ValidateAssignee(organizationId, request.AssigneeId, ct) is { } assigneeError) return Result<TodoTaskResponse>.Failure(assigneeError);
        var previous = task.Assignees.Select(a => a.UserId).ToHashSet();
        var changed = QueueAssignments(organizationId, projectId, userId, task, request.AssigneeId is { } assignedId ? [assignedId] : []);
        task.Assign(request.AssigneeId, clock.GetUtcNow());
        if (changed) await activity.Queue(new(organizationId, userId, "task-updated", task.Title, todoId, task.Id, projectId), ct);
        await QueueAssignmentChanges(organizationId, userId, todo, task, previous, ct);
        todo.TouchBoard(clock.GetUtcNow());
        return await SaveBoard(ct) ? Result<TodoTaskResponse>.Success(Map(task, projectId)) : Result<TodoTaskResponse>.Failure(BoardChanged);
    }

    public async Task<Result<TodoTaskResponse>> ChangeAssignee(Guid organizationId, Guid projectId, Guid todoId, Guid taskId, Guid userId, ChangeTodoTaskAssigneeRequest request, CancellationToken ct)
    {
        if (await CheckAccess(organizationId, projectId, userId, true, ct) is { } error) return Result<TodoTaskResponse>.Failure(error);
        var todo = await db.Set<Todo>().SingleOrDefaultAsync(t => t.Id == todoId && t.ProjectId == projectId, ct);
        if (todo is null) return Result<TodoTaskResponse>.Failure(Missing);
        var task = await db.Set<TodoTask>().Include(t => t.Assignees).SingleOrDefaultAsync(t => t.Id == taskId && t.TodoId == todoId, ct);
        if (task is null) return Result<TodoTaskResponse>.Failure(Missing);
        // Former members can be removed, but cannot be newly assigned.
        if (!request.Remove && await ValidateAssignee(organizationId, request.UserId, ct) is { } assigneeError) return Result<TodoTaskResponse>.Failure(assigneeError);
        var previous = task.Assignees.Select(a => a.UserId).ToHashSet();
        var ids = previous.ToHashSet();
        if (request.Remove) ids.Remove(request.UserId); else ids.Add(request.UserId);
        var changed = QueueAssignments(organizationId, projectId, userId, task, ids);
        task.AssignMany(ids, clock.GetUtcNow());
        todo.TouchBoard(clock.GetUtcNow());
        if (changed) await activity.Queue(new(organizationId, userId, "task-updated", task.Title, todoId, task.Id, projectId), ct);
        await QueueAssignmentChanges(organizationId, userId, todo, task, previous, ct);
        return await SaveBoard(ct) ? Result<TodoTaskResponse>.Success(Map(task, projectId)) : Result<TodoTaskResponse>.Failure(BoardChanged);
    }

    public async Task<Result<TodoTaskResponse>> UpdateTask(Guid organizationId, Guid projectId, Guid todoId, Guid taskId, Guid userId, UpdateTodoTaskRequest request, CancellationToken ct)
    {
        if ((Validate(request) ?? await CheckAccess(organizationId, projectId, userId, true, ct)) is { } error) return Result<TodoTaskResponse>.Failure(error);
        var todo = await db.Set<Todo>().Include(t => t.Tasks).SingleOrDefaultAsync(t => t.Id == todoId && t.ProjectId == projectId, ct);
        if (todo is null) return Result<TodoTaskResponse>.Failure(Missing);
        var task = await db.Set<TodoTask>().Include(t => t.Assignees).SingleOrDefaultAsync(t => t.Id == taskId && t.TodoId == todoId, ct);
        if (task is null) return Result<TodoTaskResponse>.Failure(Missing);
        if (todo.BoardRevision != request.BoardRevision) return Result<TodoTaskResponse>.Failure(BoardChanged);
        if (!todo.Columns.Any(c => c.Id == request.Status)) return Result<TodoTaskResponse>.Failure(InvalidStatus);
        // Preserve existing assignments to former members; only new assignments need membership validation.
        foreach (var id in request.AssigneeIds.Distinct().Where(id => !task.Assignees.Any(a => a.UserId == id)))
            if (await ValidateAssignee(organizationId, id, ct) is { } assigneeError) return Result<TodoTaskResponse>.Failure(assigneeError);
        var now = clock.GetUtcNow();
        var finishedColumn = todo.Columns[^1].Id;
        var wasFinished = todo.IsFinished();
        var taskWasFinished = task.Status == finishedColumn;
        var previousStatus = task.Status;
        var previousAssignees = task.Assignees.Select(a => a.UserId).ToHashSet();
        var changed = task.Title != request.Title.Trim() || task.Description != (request.Description ?? "").Trim() ||
            task.Status != request.Status || task.StartDate != request.StartDate || task.TargetDate != request.TargetDate || !task.Assignees.Select(a => a.UserId).ToHashSet().SetEquals(request.AssigneeIds);
        task.UpdateDetails(request.Title, request.Description ?? "", request.Status, now);
        task.RecordCompletion(taskWasFinished, finishedColumn, now);
        todo.RecordCompletion(wasFinished, now);
        task.SetDates(request.StartDate, request.TargetDate, now);
        QueueAssignments(organizationId, projectId, userId, task, request.AssigneeIds);
        task.AssignMany(request.AssigneeIds, now);
        if (changed) await activity.Queue(new(organizationId, userId, "task-updated", task.Title, todoId, task.Id, projectId), ct);
        if (changed) await events.TaskEvent(organizationId, userId, todo, task, "task-updated", ct);
        await events.TaskTransition(organizationId, userId, todo, task, previousStatus, taskWasFinished, ct);
        await QueueAssignmentChanges(organizationId, userId, todo, task, previousAssignees, ct);
        await events.BoardCompletion(organizationId, userId, todo, wasFinished, ct);
        todo.TouchBoard(now);
        return await SaveBoard(ct) ? Result<TodoTaskResponse>.Success(Map(task, projectId)) : Result<TodoTaskResponse>.Failure(BoardChanged);
    }

    public async Task<Result<bool>> DeleteTask(Guid organizationId, Guid projectId, Guid todoId, Guid taskId, Guid userId, DeleteTodoTaskRequest request, CancellationToken ct)
    {
        if (await CheckAccess(organizationId, projectId, userId, true, ct) is { } error) return Result<bool>.Failure(error);
        var todo = await db.Set<Todo>().Include(t => t.Tasks).SingleOrDefaultAsync(t => t.Id == todoId && t.ProjectId == projectId, ct);
        if (todo is null) return Result<bool>.Failure(Missing);
        var task = await db.Set<TodoTask>().SingleOrDefaultAsync(t => t.Id == taskId && t.TodoId == todoId, ct);
        if (task is null) return Result<bool>.Failure(Missing);
        if (todo.BoardRevision != request.BoardRevision) return Result<bool>.Failure(BoardChanged);
        var now = clock.GetUtcNow();
        var wasFinished = todo.IsFinished();
        todo.Tasks.Remove(task);
        db.Remove(task);
        todo.RecordCompletion(wasFinished, now);
        await activity.Queue(new(organizationId, userId, "task-deleted", task.Title, todoId, task.Id, projectId), ct);
        await events.TaskEvent(organizationId, userId, todo, task, "task-deleted", ct);
        await events.BoardCompletion(organizationId, userId, todo, wasFinished, ct);
        todo.TouchBoard(now);
        return await SaveBoard(ct) ? Result<bool>.Success(true) : Result<bool>.Failure(BoardChanged);
    }

    public async Task<Result<TodoTaskResponse>> MoveTask(Guid organizationId, Guid projectId, Guid todoId, Guid taskId, Guid userId, MoveTodoTaskRequest request, CancellationToken ct)
    {
        if ((Validate(request) ?? await CheckAccess(organizationId, projectId, userId, true, ct)) is { } error) return Result<TodoTaskResponse>.Failure(error);
        var todo = await db.Set<Todo>().Include(t => t.Tasks).SingleOrDefaultAsync(t => t.Id == todoId && t.ProjectId == projectId, ct);
        if (todo is null) return Result<TodoTaskResponse>.Failure(Missing);
        if (request.BoardRevision is { } revision && todo.BoardRevision != revision) return Result<TodoTaskResponse>.Failure(BoardChanged);
        if (!todo.Columns.Any(c => c.Id == request.Status)) return Result<TodoTaskResponse>.Failure(InvalidStatus);
        var task = await db.Set<TodoTask>().Include(t => t.Assignees).SingleOrDefaultAsync(t => t.Id == taskId && t.TodoId == todoId, ct);
        if (task is null) return Result<TodoTaskResponse>.Failure(Missing);
        List<TodoTask>? ordered = null;
        if (request.Position is { } position)
        {
            ordered = OrderedTasks(todo).Where(t => t.Status == request.Status).ToList();
            if (ordered.IndexOf(task) == position) return Result<TodoTaskResponse>.Success(Map(task, projectId));
            ordered.Remove(task);
            if (position > ordered.Count) return Result<TodoTaskResponse>.Failure(InvalidPosition);
            ordered.Insert(position, task);
        }
        var now = clock.GetUtcNow();
        var finishedColumn = todo.Columns[^1].Id;
        var wasFinished = todo.IsFinished();
        var taskWasFinished = task.Status == finishedColumn;
        var previousStatus = task.Status;
        var changed = task.Status != request.Status;
        task.Move(request.Status, now);
        if (ordered is not null)
        {
            for (var index = 0; index < ordered.Count; index++) ordered[index].SetSortOrder(index);
        }
        task.RecordCompletion(taskWasFinished, finishedColumn, now);
        todo.RecordCompletion(wasFinished, now);
        if (changed) await activity.Queue(new(organizationId, userId, "task-updated", task.Title, todoId, task.Id, projectId), ct);
        await events.TaskTransition(organizationId, userId, todo, task, previousStatus, taskWasFinished, ct);
        await events.BoardCompletion(organizationId, userId, todo, wasFinished, ct);
        todo.TouchBoard(now);
        return await SaveBoard(ct) ? Result<TodoTaskResponse>.Success(Map(task, projectId)) : Result<TodoTaskResponse>.Failure(BoardChanged);
    }
}
