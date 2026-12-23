using System.Security.Cryptography;
using System.Text;
using DNTU.SkillBridge.Application.Workspaces;
using DNTU.SkillBridge.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DNTU.SkillBridge.Api.Controllers;

public sealed record WorkspaceRealtimeRelayRequest(
    string EventType,
    Guid TaskId,
    Guid? CommentId = null,
    Guid? ChecklistItemId = null,
    Guid? ActorUserId = null);

[ApiController]
[AllowAnonymous]
[Route("internal/v1/projects/{projectId:guid}/workspace-events")]
public sealed class InternalWorkspaceEventsController(
    AppDbContext dbContext,
    IProjectRealtimeNotifier realtimeNotifier,
    IConfiguration configuration) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Relay(Guid projectId, [FromBody] WorkspaceRealtimeRelayRequest request, CancellationToken ct)
    {
        var expectedKey = configuration["Integration:ServiceKey"] ?? "";
        var providedKey = Request.Headers["X-Service-Key"].ToString();
        if (!FixedTimeEquals(providedKey, expectedKey))
            return Unauthorized();

        switch (request.EventType)
        {
            case "TaskCreated":
            case "TaskUpdated":
            case "TaskMoved":
            {
                var task = await dbContext.ProjectTasks.AsNoTracking()
                    .FirstOrDefaultAsync(t => t.Id == request.TaskId && t.ProjectId == projectId, ct);
                if (task is null) return NotFound();
                var dto = new ProjectTaskResponse(
                    task.Id, task.ProjectId, task.Title, task.Description,
                    task.Status, task.Priority, task.AssigneeStudentId,
                    task.DueAt, task.SortOrder, task.Version, task.CreatedAt);
                if (request.EventType == "TaskCreated")
                    await realtimeNotifier.NotifyTaskCreatedAsync(projectId, dto, ct);
                else if (request.EventType == "TaskMoved")
                    await realtimeNotifier.NotifyTaskMovedAsync(projectId, dto, ct);
                else
                    await realtimeNotifier.NotifyTaskUpdatedAsync(projectId, dto, ct);
                break;
            }
            case "TaskDeleted":
                await realtimeNotifier.NotifyTaskDeletedAsync(projectId, request.TaskId, ct);
                break;
            case "TaskCommentAdded":
            {
                if (request.CommentId is not { } cid) break;
                var c = await dbContext.TaskComments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == cid, ct);
                if (c is null) break;
                await realtimeNotifier.NotifyCommentAddedAsync(projectId,
                    new TaskCommentResponse(c.Id, c.ProjectTaskId, c.AuthorUserId, c.Content, c.CreatedAt), ct);
                break;
            }
            case "TaskCommentDeleted":
                if (request.CommentId is { } dcid)
                    await realtimeNotifier.NotifyCommentDeletedAsync(projectId, request.TaskId, dcid, ct);
                break;
            case "ChecklistItemUpdated":
            {
                if (request.ChecklistItemId is not { } iid) break;
                var item = await dbContext.TaskChecklistItems.AsNoTracking().FirstOrDefaultAsync(x => x.Id == iid, ct);
                // A deletion has no row to serialize. Refresh the parent and its checklist instead.
                if (item is null) goto case "TaskUpdated";
                await realtimeNotifier.NotifyChecklistUpdatedAsync(projectId,
                    new TaskChecklistItemResponse(item.Id, item.ProjectTaskId, item.Title, item.IsCompleted, item.SortOrder), ct);
                break;
            }
        }

        return Accepted();
    }

    private static bool FixedTimeEquals(string provided, string expected)
    {
        if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(provided)) return false;
        var a = Encoding.UTF8.GetBytes(provided);
        var b = Encoding.UTF8.GetBytes(expected);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }
}
