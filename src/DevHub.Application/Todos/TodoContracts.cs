using System.ComponentModel.DataAnnotations;
using DevHub.Application.Common;
using DevHub.Domain.Todos;

namespace DevHub.Application.Todos;

public sealed record CreateTodoRequest([Required, StringLength(150)] string Name,
    [StringLength(2000)] string? Description, DateOnly? TargetDate, DateOnly? StartDate = null);
public sealed record UpdateTodoDatesRequest(DateOnly? TargetDate, DateOnly? StartDate, int BoardRevision);
public sealed record CreateTodoTaskRequest([Required, StringLength(150)] string Title,
    [StringLength(2000)] string? Description, [Required, StringLength(20)] string Status, Guid? AssigneeId = null, IReadOnlyList<Guid>? AssigneeIds = null, DateOnly? TargetDate = null, DateOnly? StartDate = null);
public sealed record AssignTodoTaskRequest(Guid? AssigneeId);
public sealed record ChangeTodoTaskAssigneeRequest(Guid UserId, bool Remove = false);
public sealed record ConfigureTodoColumnsRequest([Required] IReadOnlyList<TodoColumn> Columns, int BoardRevision);
public sealed record MoveTodoTaskRequest([Required, StringLength(20)] string Status, int? Position = null, int? BoardRevision = null);
public sealed record UpdateTodoTaskRequest([Required, StringLength(150)] string Title,
    [StringLength(2000)] string? Description, [Required, StringLength(20)] string Status,
    [Required] IReadOnlyList<Guid> AssigneeIds, int BoardRevision, DateOnly? TargetDate = null, DateOnly? StartDate = null);
public sealed record DeleteTodoTaskRequest(int BoardRevision);
public sealed record MoveTodoInQueueRequest([Required] string Section, Guid? BeforeId, int Revision);
public sealed record TodoQueueOrder(IReadOnlyList<Guid> QueuedIds, IReadOnlyList<Guid> FinishedIds);
public sealed record TodoQueueResponse(int Revision, TodoQueueOrder Order);
public sealed record TodoAttachmentScope(Guid OrganizationId, Guid ProjectId, Guid TodoId, Guid TaskId, Guid UserId);
public sealed record TodoAttachmentResponse(Guid Id, string FileName, string ContentType, int Size);
public sealed record TodoAttachmentDownload(string FileName, byte[] Content);
public sealed record TodoTaskResponse(Guid Id, Guid TodoId, Guid ProjectId, string Title, string Description, string Status, Guid? AssigneeId, IReadOnlyList<Guid> AssigneeIds, DateOnly? TargetDate = null, DateOnly? StartDate = null, DateTimeOffset? FinishedAtUtc = null);
public sealed record TodoResponse(Guid Id, Guid ProjectId, string Name, string Description, DateOnly? TargetDate,
    DateTimeOffset CreatedAtUtc, IReadOnlyList<TodoTaskResponse> Tasks, IReadOnlyList<TodoColumn> Columns, int BoardRevision, DateOnly? StartDate = null, DateTimeOffset? FinishedAtUtc = null);

public interface ITodoService
{
    Task<Result<IReadOnlyList<TodoAttachmentResponse>>> ListAttachments(TodoAttachmentScope scope, CancellationToken ct);
    Task<Result<TodoAttachmentResponse>> UploadAttachment(TodoAttachmentScope scope, Guid attachmentId, string fileName, byte[] content, CancellationToken ct);
    Task<Result<TodoAttachmentDownload>> DownloadAttachment(TodoAttachmentScope scope, Guid attachmentId, CancellationToken ct);
    Task<Result<bool>> RemoveAttachment(TodoAttachmentScope scope, Guid attachmentId, CancellationToken ct);
    Task<Result<TodoQueueResponse>> GetQueue(Guid organizationId, Guid projectId, Guid userId, CancellationToken ct);
    Task<Result<TodoQueueResponse>> MoveInQueue(Guid organizationId, Guid projectId, Guid todoId, Guid userId, MoveTodoInQueueRequest request, CancellationToken ct);
    Task<Result<TodoResponse>> UpdateDates(Guid organizationId, Guid projectId, Guid todoId, Guid userId, UpdateTodoDatesRequest request, CancellationToken ct);
    Task<Result<TodoTaskResponse>> UpdateTask(Guid organizationId, Guid projectId, Guid todoId, Guid taskId, Guid userId, UpdateTodoTaskRequest request, CancellationToken ct);
    Task<Result<bool>> DeleteTask(Guid organizationId, Guid projectId, Guid todoId, Guid taskId, Guid userId, DeleteTodoTaskRequest request, CancellationToken ct);
    Task<Result<TodoResponse>> ConfigureColumns(Guid organizationId, Guid projectId, Guid todoId, Guid userId, ConfigureTodoColumnsRequest request, CancellationToken ct);
    Task<Result<TodoTaskResponse>> ChangeAssignee(Guid organizationId, Guid projectId, Guid todoId, Guid taskId, Guid userId, ChangeTodoTaskAssigneeRequest request, CancellationToken ct);
    Task<Result<TodoTaskResponse>> AssignTask(Guid organizationId, Guid projectId, Guid todoId, Guid taskId, Guid userId, AssignTodoTaskRequest request, CancellationToken ct);
    Task<Result<TodoPageResponse>> ListPage(Guid organizationId, Guid projectId, Guid userId, int page, CancellationToken ct, int pageSize = 12);
    Task<Result<TodoResponse>> Get(Guid organizationId, Guid projectId, Guid todoId, Guid userId, CancellationToken ct);
    Task<Result<IReadOnlyList<TodoResponse>>> List(Guid organizationId, Guid projectId, Guid userId, CancellationToken ct);
    Task<Result<TodoResponse>> Create(Guid organizationId, Guid projectId, Guid userId, CreateTodoRequest request, CancellationToken ct);
    Task<Result<TodoTaskResponse>> AddTask(Guid organizationId, Guid projectId, Guid todoId, Guid userId, CreateTodoTaskRequest request, CancellationToken ct);
    Task<Result<TodoTaskResponse>> MoveTask(Guid organizationId, Guid projectId, Guid todoId, Guid taskId, Guid userId, MoveTodoTaskRequest request, CancellationToken ct);
}

public sealed record TodoPageResponse(IReadOnlyList<TodoResponse> Items, bool HasMore);
