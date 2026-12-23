using DNTU.SkillBridge.Application.Abstractions;
using DNTU.SkillBridge.Application.Common;
using DNTU.SkillBridge.Application.Common.Security;
using DNTU.SkillBridge.Domain.Workspaces;

namespace DNTU.SkillBridge.Application.Workspaces;

public sealed class WorkspaceService(
    IWorkspaceRepository workspaceRepository,
    IProjectAccessService projectAccessService,
    IUnitOfWork unitOfWork,
    ITeamWorkspaceForwarder? forwarder = null) : IWorkspaceService
{
    public async Task<WorkspaceOverviewResponse?> GetOverviewAsync(ICurrentUser currentUser, Guid projectId, CancellationToken cancellationToken)
    {
        var access = await projectAccessService.GetAsync(currentUser, projectId, cancellationToken);
        if (!access.CanRead) return null;

        var project = await workspaceRepository.FindProjectAsync(projectId, cancellationToken);
        if (project is null) return null;

        var memberCount = await workspaceRepository.CountActiveMembersAsync(projectId, cancellationToken);
        var openTaskCount = await workspaceRepository.CountOpenTasksAsync(projectId, cancellationToken);
        var totalTaskCount = await workspaceRepository.CountTotalTasksAsync(projectId, cancellationToken);
        var doneTaskCount = await workspaceRepository.CountDoneTasksAsync(projectId, cancellationToken);
        var progressPercent = ComputeProgressPercent(project.Status, totalTaskCount, doneTaskCount);
        var now = DateTimeOffset.UtcNow;
        var overdueTaskCount = await workspaceRepository.CountOverdueTasksAsync(projectId, now, cancellationToken);
        var supervisor = await workspaceRepository.FindProjectSupervisorAsync(projectId, cancellationToken);
        var team = await workspaceRepository.FindProjectTeamAsync(projectId, cancellationToken);
        var link = forwarder is not null ? await forwarder.GetActiveLinkAsync(projectId, cancellationToken) : null;

        return new WorkspaceOverviewResponse(
            project.Id,
            project.Title,
            project.Slug,
            project.Status.ToString(),
            memberCount,
            openTaskCount,
            overdueTaskCount,
            access.Capabilities,
            supervisor?.Name,
            supervisor?.Email,
            supervisor?.Department,
            supervisor?.Title,
            supervisor?.AvatarUrl,
            team?.TeamId,
            team?.TeamName,
            team?.TeamAvatarUrl,
            project.CompanyName,
            project.CompanyLogoUrl,
            project.IllustrationUrls,
            supervisor?.Status,
            link?.TwWorkspaceSlug,
            link?.TwProjectId,
            link?.Status,
            totalTaskCount,
            doneTaskCount,
            progressPercent);
    }

    public async Task<IReadOnlyCollection<WorkspaceMemberResponse>?> GetTeamAsync(ICurrentUser currentUser, Guid projectId, CancellationToken cancellationToken)
    {
        if (!(await projectAccessService.GetAsync(currentUser, projectId, cancellationToken)).CanRead) return null;
        return await workspaceRepository.ListTeamAsync(projectId, cancellationToken);
    }

    public async Task<bool> AssignLeaderAsync(ICurrentUser currentUser, Guid projectId, Guid newLeaderStudentId, CancellationToken cancellationToken)
    {
        var access = await projectAccessService.GetAsync(currentUser, projectId, cancellationToken);
        if (!access.CanManage) return false;

        var success = await workspaceRepository.AssignProjectLeaderAsync(projectId, newLeaderStudentId, cancellationToken);
        if (success)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        return success;
    }

    public async Task<PagedResponse<WorkspaceActivityResponse>?> GetActivityAsync(ICurrentUser currentUser, Guid projectId, WorkspaceActivityQuery query, CancellationToken cancellationToken)
    {
        if (!(await projectAccessService.GetAsync(currentUser, projectId, cancellationToken)).CanRead) return null;
        string? eventType = null;
        if (!string.IsNullOrWhiteSpace(query.EventType))
        {
            eventType = query.EventType.Trim().ToUpperInvariant();
        }

        var (total, items) = await workspaceRepository.ListActivityAsync(projectId, eventType, query, cancellationToken);
        return new PagedResponse<WorkspaceActivityResponse>(items, PageMetadata.Create(query.Page, query.PageSize, total));
    }

    public async Task<IReadOnlyCollection<WorkspaceOverviewResponse>> ListMyProjectsAsync(ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not Guid userId) return [];

        var rows = await workspaceRepository.ListMyProjectsAsync(userId, cancellationToken);
        var links = forwarder is not null && rows.Count > 0
            ? await forwarder.GetActiveLinksAsync(rows.Select(r => r.Id).ToList(), cancellationToken)
            : new Dictionary<Guid, WorkspaceLink>();

        return rows.Select(project =>
        {
            links.TryGetValue(project.Id, out var link);
            return new WorkspaceOverviewResponse(
                project.Id,
                project.Title,
                project.Slug,
                project.Status.ToString(),
                project.MemberCount,
                project.OpenTaskCount,
                project.OverdueTaskCount,
                new HashSet<string>(["workspace.read"]),
                project.SupervisorName,
                project.SupervisorEmail,
                project.SupervisorDepartment,
                project.SupervisorTitle,
                project.SupervisorAvatarUrl,
                project.TeamId,
                project.TeamName,
                project.TeamAvatarUrl,
                project.CompanyName,
                project.CompanyLogoUrl,
                project.IllustrationUrls,
                project.SupervisorStatus,
                link?.TwWorkspaceSlug,
                link?.TwProjectId,
                link?.Status,
                project.TotalTaskCount,
                project.DoneTaskCount,
                ComputeProgressPercent(project.Status, project.TotalTaskCount, project.DoneTaskCount));
        })
            .ToList();
    }

    public async Task<WorkspaceSettingsResponse?> GetSettingsAsync(ICurrentUser currentUser, Guid projectId, CancellationToken cancellationToken)
    {
        if (!(await projectAccessService.GetAsync(currentUser, projectId, cancellationToken)).CanRead) return null;
        var settings = await workspaceRepository.FindSettingsAsync(projectId, cancellationToken);
        return settings is null ? new WorkspaceSettingsResponse(projectId, true, true, null, null) : MapSettings(settings);
    }

    public async Task<WorkspaceSettingsResponse?> UpdateSettingsAsync(ICurrentUser currentUser, Guid projectId, UpdateWorkspaceSettingsRequest request, CancellationToken cancellationToken)
    {
        var access = await projectAccessService.GetAsync(currentUser, projectId, cancellationToken);
        if (!access.CanManage) return null;
        var settings = await workspaceRepository.FindSettingsForUpdateAsync(projectId, cancellationToken);
        if (settings is null)
        {
            settings = new WorkspaceSettings(projectId);
            workspaceRepository.AddSettings(settings);
        }
        settings.Update(request.MembersCanCreateTasks, request.MembersCanScheduleMeetings, request.WorkingAgreement);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return MapSettings(settings);
    }

    private static int ComputeProgressPercent(Domain.Projects.ProjectStatus status, int totalTasks, int doneTasks) =>
        totalTasks > 0
            ? (int)Math.Clamp(Math.Round(doneTasks * 100.0 / totalTasks), 0, 100)
            : status == Domain.Projects.ProjectStatus.COMPLETED ? 100 : 0;

    private static WorkspaceSettingsResponse MapSettings(WorkspaceSettings settings) => new(settings.ProjectId, settings.MembersCanCreateTasks, settings.MembersCanScheduleMeetings, settings.WorkingAgreement, settings.UpdatedAt);
}
