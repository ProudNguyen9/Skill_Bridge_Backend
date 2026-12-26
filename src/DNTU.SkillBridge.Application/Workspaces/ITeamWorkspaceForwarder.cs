using DNTU.SkillBridge.Domain.Workspaces;

namespace DNTU.SkillBridge.Application.Workspaces;

public enum ForwardStatus
{
    Success,
    NotFound,
    Forbidden,
    Conflict,
    Unavailable,
}

public sealed record ForwardResult(ForwardStatus Status, Guid? Id = null, Guid? Version = null, string? ErrorMessage = null);

public sealed record IotShareToggleResult(bool Success, string? ShareToken = null, bool Has3DModel = false, string? ErrorMessage = null);

/// <summary>
/// Forwards task, comment, and checklist mutations to TeamWorkspace Internal API
/// when a project has an ACTIVE row in dbo.workspace_links.
/// </summary>
public interface ITeamWorkspaceForwarder
{
    Task<WorkspaceLink?> GetActiveLinkAsync(Guid projectId, CancellationToken ct);
    Task<IReadOnlyDictionary<Guid, WorkspaceLink>> GetActiveLinksAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct);
    Task<IotShareToggleResult> ToggleIotShareAsync(Guid projectId, bool enable, CancellationToken ct);
    Task<ForwardResult> CreateTaskAsync(Guid projectId, Guid actorUserId, CreateProjectTaskRequest request, CancellationToken ct, ProjectTaskStatus status = ProjectTaskStatus.BACKLOG, Guid? assigneeStudentId = null, IReadOnlyList<Guid>? assigneeStudentIds = null);
    Task<ForwardResult> UpdateTaskAsync(Guid projectId, Guid taskId, Guid actorUserId, UpdateProjectTaskRequest request, CancellationToken ct);
    Task<ForwardResult> MoveTaskAsync(Guid projectId, Guid taskId, Guid actorUserId, MoveProjectTaskRequest request, CancellationToken ct);
    Task<ForwardResult> AssignTaskAsync(Guid projectId, Guid taskId, Guid actorUserId, AssignProjectTaskRequest request, CancellationToken ct);
    Task<ForwardResult> DeleteTaskAsync(Guid projectId, Guid taskId, Guid actorUserId, Guid expectedVersion, CancellationToken ct);
    Task<ForwardResult> AddCommentAsync(Guid projectId, Guid taskId, Guid actorUserId, string content, CancellationToken ct);
    Task<ForwardResult> DeleteCommentAsync(Guid projectId, Guid taskId, Guid commentId, Guid actorUserId, CancellationToken ct);
    Task<ForwardResult> AddChecklistItemAsync(Guid projectId, Guid taskId, Guid actorUserId, string title, Guid expectedVersion, CancellationToken ct);
    Task<ForwardResult> UpdateChecklistItemAsync(Guid projectId, Guid taskId, Guid itemId, Guid actorUserId, string title, bool isCompleted, Guid expectedVersion, CancellationToken ct);
    Task<ForwardResult> DeleteChecklistItemAsync(Guid projectId, Guid taskId, Guid itemId, Guid actorUserId, Guid expectedVersion, CancellationToken ct);
}
