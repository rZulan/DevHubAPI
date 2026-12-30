using DevHub.Application.Todos;
using DevHub.Infrastructure.BugReports;
using Microsoft.AspNetCore.Mvc;

namespace DevHub.Api.Controllers;

public sealed partial class TodosController
{
    private const string AttachmentsRoute = "{todoId:guid}/tasks/{taskId:guid}/attachments";
    private const string AttachmentRoute = AttachmentsRoute + "/{attachmentId:guid}";

    [HttpGet(AttachmentsRoute)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> ListAttachments(Guid organizationId, Guid projectId, Guid todoId, Guid taskId, CancellationToken ct)
    {
        if (!TryGetAuthenticatedUserId(out var userId)) return InvalidAuthenticatedUser();
        var result = await todos.ListAttachments(new(organizationId, projectId, todoId, taskId, userId), ct);
        return result.IsSuccess ? Ok(result.Value) : Failure(result.Error!);
    }

    [HttpPut(AttachmentRoute)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(11 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 11 * 1024 * 1024)]
    public async Task<IActionResult> UploadAttachment(Guid organizationId, Guid projectId, Guid todoId, Guid taskId, Guid attachmentId,
        IFormFile? file, CancellationToken ct)
    {
        if (!TryGetAuthenticatedUserId(out var userId)) return InvalidAuthenticatedUser();
        if (file is null || file.Length is <= 0 or > BugFileValidation.MaxFileBytes)
            return Failure(new("Todos.InvalidAttachment", "Choose a nonempty file up to 10 MB.", DevHub.Application.Common.ErrorType.Validation));
        await using var buffer = new MemoryStream((int)file.Length);
        await file.CopyToAsync(buffer, ct);
        var result = await todos.UploadAttachment(new(organizationId, projectId, todoId, taskId, userId), attachmentId, file.FileName, buffer.ToArray(), ct);
        return result.IsSuccess ? Ok(result.Value) : Failure(result.Error!);
    }

    [HttpGet(AttachmentRoute)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> DownloadAttachment(Guid organizationId, Guid projectId, Guid todoId, Guid taskId, Guid attachmentId, CancellationToken ct)
    {
        if (!TryGetAuthenticatedUserId(out var userId)) return InvalidAuthenticatedUser();
        var result = await todos.DownloadAttachment(new(organizationId, projectId, todoId, taskId, userId), attachmentId, ct);
        if (!result.IsSuccess) return Failure(result.Error!);
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(result.Value!.Content, "application/octet-stream", result.Value.FileName);
    }

    [HttpDelete(AttachmentRoute)]
    public async Task<IActionResult> RemoveAttachment(Guid organizationId, Guid projectId, Guid todoId, Guid taskId, Guid attachmentId, CancellationToken ct)
    {
        if (!TryGetAuthenticatedUserId(out var userId)) return InvalidAuthenticatedUser();
        var result = await todos.RemoveAttachment(new(organizationId, projectId, todoId, taskId, userId), attachmentId, ct);
        return result.IsSuccess ? NoContent() : Failure(result.Error!);
    }
}
