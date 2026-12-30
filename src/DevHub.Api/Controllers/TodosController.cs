using DevHub.Application.Todos;
using DevHub.Api.Realtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

namespace DevHub.Api.Controllers;

[Authorize]
[Tags("To-Do")]
[Route("api/organizations/{organizationId:guid}/projects/{projectId:guid}/todos")]
public sealed partial class TodosController(ITodoService todos, IHubContext<WorkshopHub> hub, WorkshopRealtime realtime) : ApiControllerBase
{
    private async Task Changed(Guid organizationId, Guid projectId)
    {
        await realtime.Revalidate(organizationId, projectId);
        await hub.Clients.Group(WorkshopHub.GetProjectToolsGroupName(organizationId, projectId)).SendAsync(
            "ProjectToolChanged", projectId.ToString(), "todo", 0);
    }
    [HttpGet("queue")]
    public async Task<IActionResult> GetQueue(Guid organizationId, Guid projectId, CancellationToken ct)
    {
        if (!TryGetAuthenticatedUserId(out var userId)) return InvalidAuthenticatedUser();
        var result = await todos.GetQueue(organizationId, projectId, userId, ct);
        return result.IsSuccess ? Ok(result.Value) : Failure(result.Error!);
    }
    [HttpPatch("queue/{todoId:guid}")]
    public async Task<IActionResult> MoveInQueue(Guid organizationId, Guid projectId, Guid todoId, MoveTodoInQueueRequest request, CancellationToken ct)
    {
        if (!TryGetAuthenticatedUserId(out var userId)) return InvalidAuthenticatedUser();
        var result = await todos.MoveInQueue(organizationId, projectId, todoId, userId, request, ct);
        if (!result.IsSuccess) return Failure(result.Error!);
        await Changed(organizationId, projectId);
        return Ok(result.Value);
    }
    [HttpPatch("{todoId:guid}/columns")]
    public async Task<IActionResult> ConfigureColumns(Guid organizationId, Guid projectId, Guid todoId, ConfigureTodoColumnsRequest request, CancellationToken ct)
    {
        if (!TryGetAuthenticatedUserId(out var userId)) return InvalidAuthenticatedUser();
        var result = await todos.ConfigureColumns(organizationId, projectId, todoId, userId, request, ct);
        if (result.IsSuccess) await Changed(organizationId, projectId);
        return result.IsSuccess ? Ok(result.Value) : Failure(result.Error!);
    }
    [HttpPatch("{todoId:guid}/dates")]
    public async Task<IActionResult> UpdateDates(Guid organizationId, Guid projectId, Guid todoId, UpdateTodoDatesRequest request, CancellationToken ct)
    {
        if (!TryGetAuthenticatedUserId(out var userId)) return InvalidAuthenticatedUser();
        var result = await todos.UpdateDates(organizationId, projectId, todoId, userId, request, ct);
        if (result.IsSuccess) await Changed(organizationId, projectId);
        return result.IsSuccess ? Ok(result.Value) : Failure(result.Error!);
    }
    [HttpPatch("{todoId:guid}/tasks/{taskId:guid}/assignees")]
    public async Task<IActionResult> ChangeAssignee(Guid organizationId, Guid projectId, Guid todoId, Guid taskId, ChangeTodoTaskAssigneeRequest request, CancellationToken ct)
    {
        if (!TryGetAuthenticatedUserId(out var userId)) return InvalidAuthenticatedUser();
        var result = await todos.ChangeAssignee(organizationId, projectId, todoId, taskId, userId, request, ct);
        if (result.IsSuccess) await Changed(organizationId, projectId);
        return result.IsSuccess ? Ok(result.Value) : Failure(result.Error!);
    }
    [HttpGet("pages")]
    public async Task<IActionResult> ListPage(Guid organizationId, Guid projectId, [FromQuery] int page, CancellationToken ct, [FromQuery] int pageSize = 12)
    {
        if (!TryGetAuthenticatedUserId(out var userId)) return InvalidAuthenticatedUser();
        var result = await todos.ListPage(organizationId, projectId, userId, page, ct, pageSize);
        return result.IsSuccess ? Ok(result.Value) : Failure(result.Error!);
    }
    [HttpGet("{todoId:guid}")]
    public async Task<IActionResult> Get(Guid organizationId, Guid projectId, Guid todoId, CancellationToken ct)
    {
        if (!TryGetAuthenticatedUserId(out var userId)) return InvalidAuthenticatedUser();
        var result = await todos.Get(organizationId, projectId, todoId, userId, ct);
        return result.IsSuccess ? Ok(result.Value) : Failure(result.Error!);
    }
    [HttpGet]
    public async Task<IActionResult> List(Guid organizationId, Guid projectId, CancellationToken ct, [FromQuery] int page = 0, [FromQuery] int take = 50)
    {
        if (!TryGetAuthenticatedUserId(out var userId)) return InvalidAuthenticatedUser();
        var result = await todos.ListPage(organizationId, projectId, userId, page, ct, take);
        if (!result.IsSuccess) return Failure(result.Error!);
        Response.Headers["X-Has-More"] = result.Value!.HasMore ? "true" : "false";
        return Ok(result.Value.Items);
    }
    [HttpPost]
    public async Task<IActionResult> Create(Guid organizationId, Guid projectId, CreateTodoRequest request, CancellationToken ct)
    {
        if (!TryGetAuthenticatedUserId(out var userId)) return InvalidAuthenticatedUser();
        var result = await todos.Create(organizationId, projectId, userId, request, ct);
        if (result.IsSuccess) await Changed(organizationId, projectId);
        return result.IsSuccess ? StatusCode(201, result.Value) : Failure(result.Error!);
    }
    [HttpPost("{todoId:guid}/tasks")]
    public async Task<IActionResult> AddTask(Guid organizationId, Guid projectId, Guid todoId, CreateTodoTaskRequest request, CancellationToken ct)
    {
        if (!TryGetAuthenticatedUserId(out var userId)) return InvalidAuthenticatedUser();
        var result = await todos.AddTask(organizationId, projectId, todoId, userId, request, ct);
        if (result.IsSuccess) await Changed(organizationId, projectId);
        return result.IsSuccess ? StatusCode(201, result.Value) : Failure(result.Error!);
    }
    [HttpPatch("{todoId:guid}/tasks/{taskId:guid}")]
    public async Task<IActionResult> MoveTask(Guid organizationId, Guid projectId, Guid todoId, Guid taskId, MoveTodoTaskRequest request, CancellationToken ct)
    {
        if (!TryGetAuthenticatedUserId(out var userId)) return InvalidAuthenticatedUser();
        var result = await todos.MoveTask(organizationId, projectId, todoId, taskId, userId, request, ct);
        if (result.IsSuccess) await Changed(organizationId, projectId);
        return result.IsSuccess ? Ok(result.Value) : Failure(result.Error!);
    }
    [HttpPut("{todoId:guid}/tasks/{taskId:guid}")]
    public async Task<IActionResult> UpdateTask(Guid organizationId, Guid projectId, Guid todoId, Guid taskId, UpdateTodoTaskRequest request, CancellationToken ct)
    {
        if (!TryGetAuthenticatedUserId(out var userId)) return InvalidAuthenticatedUser();
        var result = await todos.UpdateTask(organizationId, projectId, todoId, taskId, userId, request, ct);
        if (result.IsSuccess) await Changed(organizationId, projectId);
        return result.IsSuccess ? Ok(result.Value) : Failure(result.Error!);
    }
    [HttpDelete("{todoId:guid}/tasks/{taskId:guid}")]
    public async Task<IActionResult> DeleteTask(Guid organizationId, Guid projectId, Guid todoId, Guid taskId, [FromBody] DeleteTodoTaskRequest request, CancellationToken ct)
    {
        if (!TryGetAuthenticatedUserId(out var userId)) return InvalidAuthenticatedUser();
        var result = await todos.DeleteTask(organizationId, projectId, todoId, taskId, userId, request, ct);
        if (result.IsSuccess) await Changed(organizationId, projectId);
        return result.IsSuccess ? NoContent() : Failure(result.Error!);
    }
    [HttpPatch("{todoId:guid}/tasks/{taskId:guid}/assignee")]
    public async Task<IActionResult> AssignTask(Guid organizationId, Guid projectId, Guid todoId, Guid taskId, AssignTodoTaskRequest request, CancellationToken ct)
    {
        if (!TryGetAuthenticatedUserId(out var userId)) return InvalidAuthenticatedUser();
        var result = await todos.AssignTask(organizationId, projectId, todoId, taskId, userId, request, ct);
        if (result.IsSuccess) await Changed(organizationId, projectId);
        return result.IsSuccess ? Ok(result.Value) : Failure(result.Error!);
    }
}
