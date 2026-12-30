using System.Data;
using DevHub.Application.Common;
using DevHub.Application.Todos;
using DevHub.Domain.Todos;
using DevHub.Infrastructure.BugReports;
using Microsoft.EntityFrameworkCore;

namespace DevHub.Infrastructure.Todos;

internal sealed partial class TodoService
{
    private IQueryable<TodoTaskAttachment> TaskAttachments(TodoAttachmentScope scope) =>
        from file in db.Set<TodoTaskAttachment>()
        join task in db.Set<TodoTask>() on file.TaskId equals task.Id
        join board in db.Set<Todo>() on task.TodoId equals board.Id
        where task.Id == scope.TaskId && board.Id == scope.TodoId && board.ProjectId == scope.ProjectId
        select file;

    private Task<bool> TaskExists(TodoAttachmentScope scope, CancellationToken ct) => db.Set<TodoTask>()
        .AnyAsync(task => task.Id == scope.TaskId && task.TodoId == scope.TodoId &&
            db.Set<Todo>().Any(board => board.Id == task.TodoId && board.ProjectId == scope.ProjectId), ct);

    public async Task<Result<IReadOnlyList<TodoAttachmentResponse>>> ListAttachments(TodoAttachmentScope scope, CancellationToken ct)
    {
        if (await CheckAccess(scope.OrganizationId, scope.ProjectId, scope.UserId, false, ct) is { } denied)
            return Result<IReadOnlyList<TodoAttachmentResponse>>.Failure(denied);
        if (!await TaskExists(scope, ct)) return Result<IReadOnlyList<TodoAttachmentResponse>>.Failure(Missing);
        var files = await TaskAttachments(scope).OrderBy(file => file.FileName).ThenBy(file => file.Id)
            .Select(file => new TodoAttachmentResponse(file.Id, file.FileName, file.ContentType, file.Size)).ToListAsync(ct);
        return Result<IReadOnlyList<TodoAttachmentResponse>>.Success(files);
    }

    public async Task<Result<TodoAttachmentResponse>> UploadAttachment(TodoAttachmentScope scope, Guid attachmentId, string fileName, byte[] content, CancellationToken ct)
    {
        if (await CheckAccess(scope.OrganizationId, scope.ProjectId, scope.UserId, true, ct) is { } denied)
            return Result<TodoAttachmentResponse>.Failure(denied);
        var safeName = BugFileValidation.SafeName(fileName);
        var contentType = BugFileValidation.ContentType(safeName, content);
        if (attachmentId == Guid.Empty || contentType is null)
            return Result<TodoAttachmentResponse>.Failure(new("Todos.InvalidAttachment", "Choose a supported file up to 10 MB.", ErrorType.Validation));

        var attempts = 0;
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            if (attempts++ > 0) db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            if (!await storage.Lock(ct)) return Result<TodoAttachmentResponse>.Failure(new("Workshop.StorageBusy", "Attachment storage is busy. Try again shortly.", ErrorType.Throttled, RetryAfterSeconds: 5));
            if (!await TaskExists(scope, ct)) return Result<TodoAttachmentResponse>.Failure(Missing);
            var existing = await db.Set<TodoTaskAttachment>().Where(file => file.Id == attachmentId)
                .Select(file => new {file.TaskId, Metadata = new TodoAttachmentResponse(file.Id, file.FileName, file.ContentType, file.Size)}).SingleOrDefaultAsync(ct);
            if (existing is not null) return existing.TaskId == scope.TaskId
                ? Result<TodoAttachmentResponse>.Success(existing.Metadata)
                : Result<TodoAttachmentResponse>.Failure(new("Todos.AttachmentConflict", "Choose the file again to retry the upload.", ErrorType.Conflict));

            var sizes = await TaskAttachments(scope).Select(file => file.Size).ToListAsync(ct);
            if (sizes.Count >= BugFileValidation.MaxFiles || sizes.Sum() + content.Length > BugFileValidation.MaxTotalBytes)
                return Result<TodoAttachmentResponse>.Failure(new("Todos.AttachmentLimit", "A task can have up to 5 attachments and 25 MB total.", ErrorType.Validation));
            if (await storage.Check(scope.OrganizationId, content.Length, ct) is { } storageError)
                return Result<TodoAttachmentResponse>.Failure(storageError);

            db.Add(new TodoTaskAttachment(attachmentId, scope.TaskId, safeName, contentType, content));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Result<TodoAttachmentResponse>.Success(new(attachmentId, safeName, contentType, content.Length));
        });
    }

    public async Task<Result<TodoAttachmentDownload>> DownloadAttachment(TodoAttachmentScope scope, Guid attachmentId, CancellationToken ct)
    {
        if (await CheckAccess(scope.OrganizationId, scope.ProjectId, scope.UserId, false, ct) is { } denied)
            return Result<TodoAttachmentDownload>.Failure(denied);
        var file = await TaskAttachments(scope).Where(file => file.Id == attachmentId)
            .Select(file => new TodoAttachmentDownload(file.FileName, file.Content)).SingleOrDefaultAsync(ct);
        return file is null ? Result<TodoAttachmentDownload>.Failure(Missing) : Result<TodoAttachmentDownload>.Success(file);
    }

    public async Task<Result<bool>> RemoveAttachment(TodoAttachmentScope scope, Guid attachmentId, CancellationToken ct)
    {
        if (await CheckAccess(scope.OrganizationId, scope.ProjectId, scope.UserId, true, ct) is { } denied)
            return Result<bool>.Failure(denied);
        if (!await TaskExists(scope, ct)) return Result<bool>.Failure(Missing);
        await TaskAttachments(scope).Where(file => file.Id == attachmentId).ExecuteDeleteAsync(ct);
        return Result<bool>.Success(true);
    }
}
