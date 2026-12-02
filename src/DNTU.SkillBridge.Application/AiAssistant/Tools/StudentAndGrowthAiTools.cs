using System.Text.Json;
using DNTU.SkillBridge.Application.Academics;
using DNTU.SkillBridge.Application.Applications;
using DNTU.SkillBridge.Application.Common;
using DNTU.SkillBridge.Application.Common.Security;
using DNTU.SkillBridge.Application.Meetings;
using DNTU.SkillBridge.Application.Milestones;
using DNTU.SkillBridge.Application.Projects;
using DNTU.SkillBridge.Application.Students;
using DNTU.SkillBridge.Application.Submissions;
using DNTU.SkillBridge.Application.Teams;
using DNTU.SkillBridge.Application.Workspaces;
using DNTU.SkillBridge.Domain.Identity;
using DNTU.SkillBridge.Domain.Workspaces;

namespace DNTU.SkillBridge.Application.AiAssistant.Tools;

public sealed class GetStudentDashboardInsightsTool(
    IDashboardService dashboardService,
    ITaskCollaborationService taskCollaborationService,
    IApplicationService applicationService,
    ITeamService teamService,
    IMeetingService meetingService) : IAiTool
{
    public string Name => "get_student_dashboard_insights";
    public string Description => "Phân tích toàn diện tình hình học tập và dự án của Sinh viên: dự án đang tham gia, phần trăm tiến độ, rủi ro, các thẻ Kanban được giao, đơn ứng tuyển, đội nhóm và lịch họp sắp tới.";
    public bool RequiresConfirmation => false;
    public bool IsDeepReasoningPreferred => false;

    public JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""{ "type": "object", "properties": {} }""");

    public bool IsAuthorized(ICurrentUser currentUser) =>
        currentUser.IsAuthenticated && currentUser.UserId.HasValue && currentUser.Roles.Contains(RoleNames.Student);

    public async Task<AiToolExecutionResult> ExecuteAsync(JsonElement args, ICurrentUser currentUser, AiToolRuntimeContext context, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId!.Value;
        var dashboard = await dashboardService.GetStudentDashboardAsync(userId, cancellationToken);
        var tasks = await taskCollaborationService.GetMyStudentTasksAsync(currentUser, new TaskListQuery { Page = 1, PageSize = 20 }, cancellationToken);
        var apps = await applicationService.ListMyApplicationsAsync(userId, new ApplicationListQuery { Page = 1, PageSize = 15 }, cancellationToken);
        var teams = await teamService.ListMineAsync(userId, cancellationToken);
        var invitations = await teamService.ListMyInvitationsAsync(userId, cancellationToken);
        var meetings = await meetingService.ListStudentMeetingsAsync(userId, cancellationToken);

        return new AiToolExecutionResult(true, AiToolSchemaHelper.Serialize(new
        {
            dashboard,
            assignedTasks = tasks?.Data ?? [],
            applications = apps.Data,
            teams,
            pendingTeamInvitations = invitations,
            upcomingMeetings = meetings.Where(m => m.StartAt >= DateTimeOffset.UtcNow && !m.IsCancelled).Take(8),
        }));
    }
}

/// <summary>G1: Skill-Gap and Project/Teammate Matchmaker (Handshake Coco inspired).</summary>
public sealed class AnalyzeSkillMatchAndTeammatesTool(
    ISavedProjectService savedProjectService,
    IProjectSearchService projectSearchService,
    IStudentService studentService) : IAiTool
{
    public string Name => "analyze_skill_match_and_teammates";
    public string Description => "[G1] Phân tích độ khớp kỹ năng của sinh viên với một đề tài (hoặc top đề tài đang tuyển), chỉ ra các kỹ năng còn thiếu và gợi ý tìm bạn học có kỹ năng bù khuyết để lập nhóm.";
    public bool RequiresConfirmation => false;
    public bool IsDeepReasoningPreferred => true;

    public JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "projectId": { "type": "string", "description": "GUID đề tài cần soi độ khớp (bỏ trống để tự quét top đề tài đang tuyển)" },
            "findTeammatesForMissingSkills": { "type": "boolean" }
          }
        }
        """);

    public bool IsAuthorized(ICurrentUser currentUser) =>
        currentUser.IsAuthenticated && currentUser.UserId.HasValue && currentUser.Roles.Contains(RoleNames.Student);

    public async Task<AiToolExecutionResult> ExecuteAsync(JsonElement args, ICurrentUser currentUser, AiToolRuntimeContext context, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId!.Value;
        var projectId = AiToolSchemaHelper.GetGuid(args, "projectId");
        var mySkills = await studentService.GetMySkillsAsync(userId, cancellationToken);

        if (projectId.HasValue)
        {
            var match = await savedProjectService.MatchSkillsWithProjectAsync(userId, projectId.Value, cancellationToken);
            if (match is null) return new AiToolExecutionResult(false, "{\"error\":\"Không tìm thấy đề tài hoặc hồ sơ sinh viên.\"}");

            var suggestedPeers = new List<object>();
            if ((AiToolSchemaHelper.GetBool(args, "findTeammatesForMissingSkills") ?? true) && match.Missing.Count > 0)
            {
                foreach (var missing in match.Missing.Take(2))
                {
                    var peers = await studentService.SearchStudentsAsync(missing.SkillName, 4, cancellationToken);
                    suggestedPeers.AddRange(peers.Select(p => new { missingSkill = missing.SkillName, p.StudentId, p.UserId, p.DisplayName, p.StudentCode, p.MajorName }));
                }
            }

            var cardData = AiToolSchemaHelper.SerializeElement(new { match, suggestedPeers = suggestedPeers.Take(6) });
            return new AiToolExecutionResult(
                true,
                AiToolSchemaHelper.Serialize(new { mySkills, match, suggestedPeers }),
                Cards: [new AiInteractiveCardPayload("SKILL_MATCH", $"Độ khớp kỹ năng: {match.MatchPercent}%", $"Khớp {match.MatchedCount}/{match.RequiredCount} kỹ năng yêu cầu", cardData)]);
        }

        // Quét top đề tài đang mở để xếp hạng độ phù hợp
        var openProjects = await projectSearchService.SearchPublicProjectsAsync(new PublicProjectFilterQuery
        {
            ApplicationStatus = "RECRUITING",
            Page = 1,
            PageSize = 8,
            Sort = "newest",
        }, cancellationToken);

        var ranked = new List<object>();
        foreach (var p in openProjects.Data)
        {
            var m = await savedProjectService.MatchSkillsWithProjectAsync(userId, p.Id, cancellationToken);
            if (m is not null)
            {
                ranked.Add(new
                {
                    p.Id,
                    p.Title,
                    p.Slug,
                    p.CompanyName,
                    m.MatchPercent,
                    m.MatchedCount,
                    m.RequiredCount,
                    missingSkills = m.Missing.Select(x => x.SkillName),
                });
            }
        }

        return new AiToolExecutionResult(true, AiToolSchemaHelper.Serialize(new { mySkills, topMatchedProjects = ranked }));
    }
}

/// <summary>G2: AI Mock Interviewer and Application Coach.</summary>
public sealed class MockInterviewAndApplicationCoachTool(
    IProjectSearchService projectSearchService,
    IStudentService studentService) : IAiTool
{
    public string Name => "prepare_mock_interview_and_application";
    public string Description => "[G2] Chuẩn bị dữ liệu phỏng vấn thử chuyên môn cho sinh viên theo đúng đề tài doanh nghiệp hoặc hỗ trợ viết/đánh giá Cover Letter ứng tuyển.";
    public bool RequiresConfirmation => false;
    public bool IsDeepReasoningPreferred => true;

    public JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "projectSlug": { "type": "string", "description": "Slug đề tài muốn phỏng vấn thử hoặc ứng tuyển" },
            "mode": { "type": "string", "enum": ["START_INTERVIEW", "COACH_COVER_LETTER"] }
          },
          "required": ["projectSlug"]
        }
        """);

    public bool IsAuthorized(ICurrentUser currentUser) =>
        currentUser.IsAuthenticated && currentUser.UserId.HasValue && currentUser.Roles.Contains(RoleNames.Student);

    public async Task<AiToolExecutionResult> ExecuteAsync(JsonElement args, ICurrentUser currentUser, AiToolRuntimeContext context, CancellationToken cancellationToken)
    {
        var slug = AiToolSchemaHelper.GetString(args, "projectSlug");
        if (string.IsNullOrWhiteSpace(slug)) return new AiToolExecutionResult(false, "{\"error\":\"Thiếu slug đề tài.\"}");

        var project = await projectSearchService.GetPublicProjectBySlugAsync(slug, cancellationToken);
        if (project is null) return new AiToolExecutionResult(false, "{\"error\":\"Không tìm thấy đề tài.\"}");

        var userId = currentUser.UserId!.Value;
        var profile = await studentService.GetMyProfileAsync(userId, cancellationToken);
        var skills = await studentService.GetMySkillsAsync(userId, cancellationToken);

        var mode = AiToolSchemaHelper.GetString(args, "mode")?.ToUpperInvariant() ?? "START_INTERVIEW";
        var cardData = AiToolSchemaHelper.SerializeElement(new
        {
            mode,
            projectTitle = project.Title,
            companyName = project.CompanyName,
            skillsRequired = project.Skills.Select(s => s.SkillName),
            studentName = profile?.FullName ?? "Sinh viên DNTU",
        });

        return new AiToolExecutionResult(
            true,
            AiToolSchemaHelper.Serialize(new { project, profile, skills, mode }),
            Cards: [new AiInteractiveCardPayload("MOCK_INTERVIEW", mode == "START_INTERVIEW" ? $"Phỏng vấn thử: {project.Title}" : $"Cố vấn đơn ứng tuyển: {project.Title}", project.CompanyName, cardData)]);
    }
}

/// <summary>G5 (Student): Pre-Submission and Rubric Readiness Check.</summary>
public sealed class CheckSubmissionRubricReadinessTool(
    IWorkspaceService workspaceService,
    IMilestoneService milestoneService,
    ISubmissionService submissionService,
    IAcademicEvaluationService evaluationService) : IAiTool
{
    public string Name => "check_submission_rubric_readiness";
    public string Description => "[G5] Rà soát mức độ sẵn sàng trước khi nộp bài của sinh viên: đối chiếu Milestone Deliverables, các lần nộp bài trước, góp ý Technical/Business review và bảng tiêu chí Rubric.";
    public bool RequiresConfirmation => false;
    public bool IsDeepReasoningPreferred => true;

    public JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "projectId": { "type": "string", "description": "GUID dự án cần rà soát" }
          },
          "required": ["projectId"]
        }
        """);

    public bool IsAuthorized(ICurrentUser currentUser) =>
        currentUser.IsAuthenticated && currentUser.UserId.HasValue && currentUser.Roles.Contains(RoleNames.Student);

    public async Task<AiToolExecutionResult> ExecuteAsync(JsonElement args, ICurrentUser currentUser, AiToolRuntimeContext context, CancellationToken cancellationToken)
    {
        var projectId = AiToolSchemaHelper.GetGuid(args, "projectId");
        if (!projectId.HasValue) return new AiToolExecutionResult(false, "{\"error\":\"Thiếu projectId.\"}");

        var userId = currentUser.UserId!.Value;
        var overview = await workspaceService.GetOverviewAsync(currentUser, projectId.Value, cancellationToken);
        if (overview is null) return new AiToolExecutionResult(false, "{\"error\":\"Bạn không thuộc Workspace dự án này.\"}");

        var milestones = await milestoneService.ListAsync(userId, projectId.Value, cancellationToken);
        var submissions = await submissionService.ListByProjectAsync(projectId.Value, cancellationToken);
        var rubric = await evaluationService.GetProjectRubricAsync(projectId.Value, cancellationToken);

        var cardData = AiToolSchemaHelper.SerializeElement(new
        {
            projectId,
            projectTitle = overview.Title,
            milestoneCount = milestones?.Count ?? 0,
            submissionCount = submissions.Count,
            criteriaCount = rubric?.Criteria.Count ?? 0,
            criteria = rubric?.Criteria.Select(c => new { c.Name, c.Weight }) ?? [],
        });

        return new AiToolExecutionResult(
            true,
            AiToolSchemaHelper.Serialize(new { overview, milestones, submissions, rubric }),
            Cards: [new AiInteractiveCardPayload("RUBRIC_READINESS", $"Kiểm tra tiêu chí nộp bài: {overview.Title}", $"{rubric?.Criteria.Count ?? 0} tiêu chí Rubric · {milestones?.Count ?? 0} cột mốc", cardData)]);
    }
}

/// <summary>G8: Skill Passport Storyteller.</summary>
public sealed class DraftSkillPassportStoryTool(
    IPortfolioService portfolioService,
    IWorkspaceService workspaceService) : IAiTool
{
    public string Name => "draft_skill_passport_story";
    public string Description => "[G8] Tổng hợp dự án đã tham gia, các task hoàn thành, chứng nhận Skill Passport và lưu bản tóm tắt Case Study chuyên nghiệp vào Portfolio của sinh viên.";
    public bool RequiresConfirmation => true;
    public bool IsDeepReasoningPreferred => true;

    public JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "projectId": { "type": "string", "description": "GUID dự án muốn viết hoặc cập nhật Portfolio" },
            "summary": { "type": "string", "description": "Nội dung Case Study chuẩn STAR đề xuất lưu vào Portfolio" }
          },
          "required": ["projectId", "summary"]
        }
        """);

    public bool IsAuthorized(ICurrentUser currentUser) =>
        currentUser.IsAuthenticated && currentUser.UserId.HasValue && currentUser.StudentId.HasValue && currentUser.Roles.Contains(RoleNames.Student);

    public async Task<AiPendingActionPreview?> BuildPendingPreviewAsync(JsonElement args, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        var projectId = AiToolSchemaHelper.GetGuid(args, "projectId");
        var summary = AiToolSchemaHelper.GetString(args, "summary") ?? "";
        var overview = projectId.HasValue ? await workspaceService.GetOverviewAsync(currentUser, projectId.Value, cancellationToken) : null;
        return new AiPendingActionPreview(
            $"Cập nhật Case Study Portfolio ({overview?.Title ?? "Dự án"})",
            "Lưu bài giới thiệu năng lực vào Skill Passport để doanh nghiệp và giảng viên xem.",
            "LOW",
            AiToolSchemaHelper.SerializeElement(new { projectId, projectTitle = overview?.Title, summaryPreview = summary }));
    }

    public async Task<AiToolExecutionResult> ExecuteAsync(JsonElement args, ICurrentUser currentUser, AiToolRuntimeContext context, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId!.Value;
        var projectId = AiToolSchemaHelper.GetGuid(args, "projectId");
        var summary = AiToolSchemaHelper.GetString(args, "summary");
        if (!projectId.HasValue || string.IsNullOrWhiteSpace(summary))
        {
            return new AiToolExecutionResult(false, "{\"error\":\"Cần cung cấp projectId và nội dung summary.\"}");
        }

        var entry = await portfolioService.UpsertPortfolioEntryAsync(userId, projectId.Value, new UpsertPortfolioEntryRequest { Summary = summary }, cancellationToken);
        if (entry is null)
        {
            return new AiToolExecutionResult(false, "{\"error\":\"Không thể cập nhật Portfolio cho dự án này (chỉ áp dụng cho dự án bạn đã tham gia).\"}");
        }

        var uiAction = new AiUiActionCommand("NAVIGATE", "/student/portfolio", null, "Mở Skill Passport & Portfolio của bạn", QueryKeysToInvalidate: ["portfolio", "passport"]);
        var cardData = AiToolSchemaHelper.SerializeElement(entry);
        return new AiToolExecutionResult(
            true,
            AiToolSchemaHelper.Serialize(entry),
            UiActions: [uiAction],
            Cards: [new AiInteractiveCardPayload("PORTFOLIO_DRAFT", "Đã lưu bài viết Portfolio", entry.ProjectTitle, cardData)],
            MutatedDomain: true);
    }
}

public sealed class ToggleSaveProjectTool(ISavedProjectService savedProjectService) : IAiTool
{
    public string Name => "toggle_save_project";
    public string Description => "Lưu hoặc bỏ lưu một đề tài vào danh sách Yêu thích của sinh viên.";
    public bool RequiresConfirmation => false;
    public bool IsDeepReasoningPreferred => false;

    public JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "projectId": { "type": "string" },
            "save": { "type": "boolean" }
          },
          "required": ["projectId", "save"]
        }
        """);

    public bool IsAuthorized(ICurrentUser currentUser) =>
        currentUser.IsAuthenticated && currentUser.UserId.HasValue && currentUser.Roles.Contains(RoleNames.Student);

    public async Task<AiToolExecutionResult> ExecuteAsync(JsonElement args, ICurrentUser currentUser, AiToolRuntimeContext context, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId!.Value;
        var projectId = AiToolSchemaHelper.GetGuid(args, "projectId");
        var save = AiToolSchemaHelper.GetBool(args, "save") ?? true;
        if (!projectId.HasValue) return new AiToolExecutionResult(false, "{\"error\":\"Thiếu projectId.\"}");

        if (save)
        {
            var outcome = await savedProjectService.SaveProjectAsync(userId, projectId.Value, cancellationToken);
            return new AiToolExecutionResult(true, AiToolSchemaHelper.Serialize(new { saved = true, outcome = outcome.ToString() }), MutatedDomain: true);
        }

        var removed = await savedProjectService.UnsaveProjectAsync(userId, projectId.Value, cancellationToken);
        return new AiToolExecutionResult(true, AiToolSchemaHelper.Serialize(new { saved = false, removed }), MutatedDomain: true);
    }
}

public sealed class ManageKanbanTaskTool(IProjectTaskService taskService, IWorkspaceService workspaceService) : IAiTool
{
    public string Name => "manage_kanban_task";
    public string Description => "Tạo thẻ công việc mới hoặc di chuyển trạng thái thẻ Kanban (BACKLOG/TODO/IN_PROGRESS/REVIEW/DONE) trong Workspace dự án mà người dùng là thành viên.";
    public bool RequiresConfirmation => true;
    public bool IsDeepReasoningPreferred => false;

    public JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "operation": { "type": "string", "enum": ["CREATE", "MOVE"] },
            "projectId": { "type": "string", "description": "GUID dự án" },
            "taskId": { "type": "string", "description": "GUID task (nếu MOVE)" },
            "title": { "type": "string", "description": "Tiêu đề task (nếu CREATE)" },
            "description": { "type": "string" },
            "priority": { "type": "string", "enum": ["LOW", "MEDIUM", "HIGH", "CRITICAL"] },
            "targetStatus": { "type": "string", "enum": ["BACKLOG", "TODO", "IN_PROGRESS", "REVIEW", "DONE"] }
          },
          "required": ["operation", "projectId"]
        }
        """);

    public bool IsAuthorized(ICurrentUser currentUser) => currentUser.IsAuthenticated && currentUser.UserId.HasValue;

    public async Task<AiPendingActionPreview?> BuildPendingPreviewAsync(JsonElement args, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        var op = AiToolSchemaHelper.GetString(args, "operation")?.ToUpperInvariant() ?? "CREATE";
        var projectId = AiToolSchemaHelper.GetGuid(args, "projectId");
        var title = AiToolSchemaHelper.GetString(args, "title") ?? "Thẻ công việc";
        var status = AiToolSchemaHelper.GetString(args, "targetStatus") ?? "TODO";
        var overview = projectId.HasValue ? await workspaceService.GetOverviewAsync(currentUser, projectId.Value, cancellationToken) : null;

        return new AiPendingActionPreview(
            op == "CREATE" ? $"Tạo thẻ Kanban: {title}" : $"Chuyển thẻ Kanban sang {status}",
            $"Dự án: {overview?.Title ?? projectId?.ToString()}",
            "LOW",
            args.Clone());
    }

    public async Task<AiToolExecutionResult> ExecuteAsync(JsonElement args, ICurrentUser currentUser, AiToolRuntimeContext context, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId!.Value;
        var op = AiToolSchemaHelper.GetString(args, "operation")?.ToUpperInvariant() ?? "CREATE";
        var projectId = AiToolSchemaHelper.GetGuid(args, "projectId");
        if (!projectId.HasValue) return new AiToolExecutionResult(false, "{\"error\":\"Thiếu projectId.\"}");

        var workspaceRoute = ResolveWorkspaceRoute(currentUser, projectId.Value);

        if (op == "CREATE")
        {
            var title = AiToolSchemaHelper.GetString(args, "title");
            if (string.IsNullOrWhiteSpace(title)) return new AiToolExecutionResult(false, "{\"error\":\"Thiếu tiêu đề công việc.\"}");
            Enum.TryParse<ProjectTaskPriority>(AiToolSchemaHelper.GetString(args, "priority"), true, out var priority);
            if (!Enum.IsDefined(priority)) priority = ProjectTaskPriority.MEDIUM;

            var (outcome, task) = await taskService.CreateAsync(userId, projectId.Value, new CreateProjectTaskRequest
            {
                Title = title,
                Description = AiToolSchemaHelper.GetString(args, "description"),
                Priority = priority,
            }, cancellationToken);

            if (outcome != ProjectTaskOutcome.Success || task is null)
            {
                return new AiToolExecutionResult(false, AiToolSchemaHelper.Serialize(new { error = "Không thể tạo thẻ công việc.", outcome = outcome.ToString() }));
            }

            return new AiToolExecutionResult(
                true,
                AiToolSchemaHelper.Serialize(task),
                UiActions: [new AiUiActionCommand("NAVIGATE", workspaceRoute, null, $"Mở bảng Kanban & xem thẻ “{task.Title}”", QueryKeysToInvalidate: ["workspace", "tasks"])],
                MutatedDomain: true);
        }

        var taskId = AiToolSchemaHelper.GetGuid(args, "taskId");
        if (!taskId.HasValue) return new AiToolExecutionResult(false, "{\"error\":\"Thiếu taskId để di chuyển.\"}");
        if (!Enum.TryParse<ProjectTaskStatus>(AiToolSchemaHelper.GetString(args, "targetStatus"), true, out var targetStatus))
        {
            return new AiToolExecutionResult(false, "{\"error\":\"Trạng thái cột Kanban không hợp lệ.\"}");
        }

        var (getOutcome, currentTask) = await taskService.GetAsync(userId, taskId.Value, cancellationToken);
        if (getOutcome != ProjectTaskOutcome.Success || currentTask is null)
        {
            return new AiToolExecutionResult(false, "{\"error\":\"Không tìm thấy hoặc không có quyền truy cập thẻ này.\"}");
        }

        var (moveOutcome, movedTask) = await taskService.MoveAsync(userId, taskId.Value, new MoveProjectTaskRequest
        {
            Version = currentTask.Version,
            Status = targetStatus,
            SortOrder = 0,
        }, cancellationToken);

        return moveOutcome == ProjectTaskOutcome.Success
            ? new AiToolExecutionResult(
                true,
                AiToolSchemaHelper.Serialize(movedTask!),
                UiActions: [new AiUiActionCommand("NAVIGATE", workspaceRoute, null, $"Đã chuyển thẻ sang {targetStatus}", QueryKeysToInvalidate: ["workspace", "tasks"])],
                MutatedDomain: true)
            : new AiToolExecutionResult(false, AiToolSchemaHelper.Serialize(new { error = "Chuyển thẻ thất bại.", outcome = moveOutcome.ToString() }));
    }

    private static string ResolveWorkspaceRoute(ICurrentUser user, Guid projectId)
    {
        if (user.Roles.Contains(RoleNames.Company)) return $"/company/workspace/{projectId}";
        if (user.Roles.Contains(RoleNames.Lecturer)) return $"/lecturer/workspace/{projectId}";
        return $"/student/workspace/{projectId}";
    }
}

public sealed class RespondTeamInvitationTool(ITeamService teamService) : IAiTool
{
    public string Name => "respond_team_invitation";
    public string Description => "Chấp nhận hoặc từ chối lời mời tham gia Đội nhóm (Team) của sinh viên.";
    public bool RequiresConfirmation => true;
    public bool IsDeepReasoningPreferred => false;

    public JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "invitationId": { "type": "string" },
            "accept": { "type": "boolean" }
          },
          "required": ["invitationId", "accept"]
        }
        """);

    public bool IsAuthorized(ICurrentUser currentUser) =>
        currentUser.IsAuthenticated && currentUser.UserId.HasValue && currentUser.Roles.Contains(RoleNames.Student);

    public Task<AiPendingActionPreview?> BuildPendingPreviewAsync(JsonElement args, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        var accept = AiToolSchemaHelper.GetBool(args, "accept") ?? true;
        return Task.FromResult<AiPendingActionPreview?>(new AiPendingActionPreview(
            accept ? "Chấp nhận lời mời vào nhóm" : "Từ chối lời mời vào nhóm",
            "Phản hồi lời mời gia nhập nhóm đồ án của bạn.",
            "LOW",
            args.Clone()));
    }

    public async Task<AiToolExecutionResult> ExecuteAsync(JsonElement args, ICurrentUser currentUser, AiToolRuntimeContext context, CancellationToken cancellationToken)
    {
        var invId = AiToolSchemaHelper.GetGuid(args, "invitationId");
        var accept = AiToolSchemaHelper.GetBool(args, "accept") ?? true;
        if (!invId.HasValue) return new AiToolExecutionResult(false, "{\"error\":\"Thiếu invitationId.\"}");

        var outcome = await teamService.RespondAsync(currentUser.UserId!.Value, invId.Value, accept, cancellationToken);
        return new AiToolExecutionResult(
            outcome == TeamOperationOutcome.Success,
            AiToolSchemaHelper.Serialize(new { outcome = outcome.ToString() }),
            UiActions: [new AiUiActionCommand("NAVIGATE", "/student/teams", null, "Cập nhật danh sách đội nhóm", QueryKeysToInvalidate: ["teams"])],
            MutatedDomain: outcome == TeamOperationOutcome.Success);
    }
}
