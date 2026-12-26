using System.Net;
using System.Net.Http.Json;
using DNTU.SkillBridge.Application.Workspaces;
using DNTU.SkillBridge.Domain.Workspaces;
using DNTU.SkillBridge.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DNTU.SkillBridge.Infrastructure.Workspaces;

public sealed class TeamWorkspaceForwarder(
    AppDbContext dbContext,
    IHttpClientFactory httpClientFactory,
    IConfiguration configuration,
    ILogger<TeamWorkspaceForwarder> logger) : ITeamWorkspaceForwarder
{
    public const string HttpClientName = "TeamWorkspaceInternal";

    private string BaseUrl => (configuration["Integration:TeamWorkspaceBaseUrl"] ?? "http://localhost:5215").TrimEnd('/');
    private string ServiceKey => configuration["Integration:ServiceKey"] ?? "";

    public async Task<WorkspaceLink?> GetActiveLinkAsync(Guid projectId, CancellationToken ct)
    {
        return await dbContext.WorkspaceLinks.AsNoTracking()
            .FirstOrDefaultAsync(l => l.ProjectId == projectId && l.Status == "ACTIVE", ct);
    }

    public async Task<IReadOnlyDictionary<Guid, WorkspaceLink>> GetActiveLinksAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct)
    {
        if (projectIds.Count == 0) return new Dictionary<Guid, WorkspaceLink>();
        var links = await dbContext.WorkspaceLinks.AsNoTracking()
            .Where(l => projectIds.Contains(l.ProjectId) && l.Status == "ACTIVE")
            .ToListAsync(ct);
        return links.ToDictionary(l => l.ProjectId);
    }

    public Task<ForwardResult> CreateTaskAsync(
        Guid projectId, Guid actorUserId, CreateProjectTaskRequest request, CancellationToken ct,
        ProjectTaskStatus status = ProjectTaskStatus.BACKLOG, Guid? assigneeStudentId = null, IReadOnlyList<Guid>? assigneeStudentIds = null) =>
        SendAsync(HttpMethod.Post, $"/internal/v1/skillbridge/projects/{projectId}/tasks",
            new
            {
                actorUserId,
                title = request.Title,
                description = request.Description,
                priority = request.Priority.ToString(),
                dueAt = request.DueAt,
                status = status.ToString(),
                assigneeStudentId,
                assigneeStudentIds,
            }, ct);

    public Task<ForwardResult> UpdateTaskAsync(Guid projectId, Guid taskId, Guid actorUserId, UpdateProjectTaskRequest request, CancellationToken ct) =>
        SendAsync(HttpMethod.Patch, $"/internal/v1/skillbridge/projects/{projectId}/tasks/{taskId}",
            new
            {
                actorUserId,
                title = request.Title,
                description = request.Description,
                priority = request.Priority.ToString(),
                dueAt = request.DueAt,
                expectedVersion = request.Version,
            }, ct);

    public Task<ForwardResult> MoveTaskAsync(Guid projectId, Guid taskId, Guid actorUserId, MoveProjectTaskRequest request, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"/internal/v1/skillbridge/projects/{projectId}/tasks/{taskId}/move",
            new
            {
                actorUserId,
                status = request.Status.ToString(),
                sortOrder = request.SortOrder,
                expectedVersion = request.Version,
            }, ct);

    public Task<ForwardResult> AssignTaskAsync(Guid projectId, Guid taskId, Guid actorUserId, AssignProjectTaskRequest request, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"/internal/v1/skillbridge/projects/{projectId}/tasks/{taskId}/assign",
            new
            {
                actorUserId,
                studentId = request.StudentId,
                studentIds = request.StudentIds,
                expectedVersion = request.Version,
            }, ct);

    public Task<ForwardResult> DeleteTaskAsync(Guid projectId, Guid taskId, Guid actorUserId, Guid expectedVersion, CancellationToken ct) =>
        SendAsync(HttpMethod.Delete, $"/internal/v1/skillbridge/projects/{projectId}/tasks/{taskId}?actorUserId={actorUserId}&expectedVersion={expectedVersion}", null, ct);

    public Task<ForwardResult> AddCommentAsync(Guid projectId, Guid taskId, Guid actorUserId, string content, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"/internal/v1/skillbridge/projects/{projectId}/tasks/{taskId}/comments",
            new { actorUserId, content }, ct);

    public Task<ForwardResult> DeleteCommentAsync(Guid projectId, Guid taskId, Guid commentId, Guid actorUserId, CancellationToken ct) =>
        SendAsync(HttpMethod.Delete, $"/internal/v1/skillbridge/projects/{projectId}/tasks/{taskId}/comments/{commentId}?actorUserId={actorUserId}", null, ct);

    public Task<ForwardResult> AddChecklistItemAsync(Guid projectId, Guid taskId, Guid actorUserId, string title, Guid expectedVersion, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"/internal/v1/skillbridge/projects/{projectId}/tasks/{taskId}/checklist",
            new { actorUserId, title, expectedVersion }, ct);

    public Task<ForwardResult> UpdateChecklistItemAsync(Guid projectId, Guid taskId, Guid itemId, Guid actorUserId, string title, bool isCompleted, Guid expectedVersion, CancellationToken ct) =>
        SendAsync(HttpMethod.Patch, $"/internal/v1/skillbridge/projects/{projectId}/tasks/{taskId}/checklist/{itemId}",
            new { actorUserId, title, isCompleted, expectedVersion }, ct);

    public Task<ForwardResult> DeleteChecklistItemAsync(Guid projectId, Guid taskId, Guid itemId, Guid actorUserId, Guid expectedVersion, CancellationToken ct) =>
        SendAsync(HttpMethod.Delete, $"/internal/v1/skillbridge/projects/{projectId}/tasks/{taskId}/checklist/{itemId}?actorUserId={actorUserId}&expectedVersion={expectedVersion}", null, ct);

    private sealed record TaskIdDto(Guid? TaskId, Guid? Id, Guid? Version);
    private sealed record IotShareDto(string? ShareToken, bool Has3DModel);

    public async Task<IotShareToggleResult> ToggleIotShareAsync(Guid projectId, bool enable, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(ServiceKey))
        {
            logger.LogError("Integration:ServiceKey is missing; cannot toggle IoT share in TeamWorkspace.");
            return new IotShareToggleResult(false, ErrorMessage: "Không gian làm việc tạm thời không khả dụng.");
        }

        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/internal/v1/skillbridge/projects/{projectId}/iot-share");
            req.Headers.TryAddWithoutValidation("X-Service-Key", ServiceKey);
            req.Content = JsonContent.Create(new { enable });

            using var resp = await client.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                logger.LogWarning("TeamWorkspace iot-share failed for {ProjectId} with {Status}", projectId, resp.StatusCode);
                return new IotShareToggleResult(false, ErrorMessage: "Không thể cập nhật trạng thái chia sẻ IoT Lab lúc này.");
            }

            var dto = await resp.Content.ReadFromJsonAsync<IotShareDto>(cancellationToken: ct);
            return new IotShareToggleResult(true, dto?.ShareToken, dto?.Has3DModel ?? false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "TeamWorkspace unreachable while toggling IoT share for {ProjectId}", projectId);
            return new IotShareToggleResult(false, ErrorMessage: "Không kết nối được tới TeamWorkspace.");
        }
    }

    private async Task<ForwardResult> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(ServiceKey))
        {
            logger.LogError("Integration:ServiceKey is missing; cannot forward write to TeamWorkspace.");
            return new ForwardResult(ForwardStatus.Unavailable, ErrorMessage: "Không gian làm việc tạm thời không khả dụng.");
        }

        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            using var req = new HttpRequestMessage(method, BaseUrl + path);
            req.Headers.TryAddWithoutValidation("X-Service-Key", ServiceKey);
            if (body is not null)
                req.Content = JsonContent.Create(body);

            using var resp = await client.SendAsync(req, ct);
            if (resp.StatusCode == HttpStatusCode.NoContent)
                return new ForwardResult(ForwardStatus.Success);
            if (resp.IsSuccessStatusCode)
            {
                var dto = await resp.Content.ReadFromJsonAsync<TaskIdDto>(cancellationToken: ct);
                return new ForwardResult(ForwardStatus.Success, dto?.TaskId ?? dto?.Id, dto?.Version);
            }
            if (resp.StatusCode == HttpStatusCode.Conflict)
                return new ForwardResult(ForwardStatus.Conflict, ErrorMessage: "Công việc đã được cập nhật bởi người khác.");
            if (resp.StatusCode == HttpStatusCode.Forbidden)
                return new ForwardResult(ForwardStatus.Forbidden);
            if (resp.StatusCode == HttpStatusCode.NotFound)
                return new ForwardResult(ForwardStatus.NotFound);

            logger.LogWarning("TeamWorkspace forward {Method} {Path} failed with {Status}", method, path, resp.StatusCode);
            return new ForwardResult(ForwardStatus.Unavailable, ErrorMessage: "Không gian làm việc tạm thời không khả dụng.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "TeamWorkspace unreachable for {Method} {Path}", method, path);
            return new ForwardResult(ForwardStatus.Unavailable, ErrorMessage: "Không gian làm việc tạm thời không khả dụng.");
        }
    }
}
