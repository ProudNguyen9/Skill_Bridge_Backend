using System.Text.Json;
using DNTU.SkillBridge.Application.Academics;
using DNTU.SkillBridge.Application.Applications;
using DNTU.SkillBridge.Application.Catalog;
using DNTU.SkillBridge.Application.Common;
using DNTU.SkillBridge.Application.Common.Security;
using DNTU.SkillBridge.Application.Meetings;
using DNTU.SkillBridge.Application.Projects;
using DNTU.SkillBridge.Application.Submissions;
using DNTU.SkillBridge.Application.Workspaces;
using DNTU.SkillBridge.Domain.Applications;
using DNTU.SkillBridge.Domain.Catalog;
using DNTU.SkillBridge.Domain.Identity;
using DNTU.SkillBridge.Domain.Projects;
using DNTU.SkillBridge.Domain.Workspaces;

namespace DNTU.SkillBridge.Application.AiAssistant.Tools;

public sealed class GetCompanyInsightsTool(
    IDashboardService dashboardService,
    IProjectService projectService,
    IApplicationService applicationService) : IAiTool
{
    public string Name => "get_company_dashboard_and_applicants";
    public string Description => "Phân tích Dashboard doanh nghiệp: đề tài đang chạy/chờ duyệt/tuyển sinh, số đơn ứng tuyển chờ lọc, bài nộp chờ Business Review và lịch họp sắp tới.";
    public bool RequiresConfirmation => false;
    public bool IsDeepReasoningPreferred => false;

    public JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "projectId": { "type": "string", "description": "Tùy chọn: lọc hồ sơ ứng tuyển của 1 đề tài" }
          }
        }
        """);

    public bool IsAuthorized(ICurrentUser currentUser) =>
        currentUser.IsAuthenticated && currentUser.UserId.HasValue && currentUser.CompanyId.HasValue && currentUser.Roles.Contains(RoleNames.Company);

    public async Task<AiToolExecutionResult> ExecuteAsync(JsonElement args, ICurrentUser currentUser, AiToolRuntimeContext context, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId!.Value;
        var companyId = currentUser.CompanyId!.Value;
        var dashboard = await dashboardService.GetCompanyDashboardAsync(userId, cancellationToken);
        var projects = await projectService.ListCompanyProjectsAsync(companyId, new PageQuery { Page = 1, PageSize = 15 }, "newest", cancellationToken);
        var applications = await applicationService.ListCompanyApplicationsAsync(companyId, new CompanyApplicationListQuery
        {
            ProjectId = AiToolSchemaHelper.GetGuid(args, "projectId"),
            Page = 1,
            PageSize = 15,
        }, cancellationToken);

        return new AiToolExecutionResult(true, AiToolSchemaHelper.Serialize(new
        {
            dashboard,
            projects = projects.Data,
            applications = applications.Data,
        }));
    }
}

/// <summary>G4: AI Project Brief and Milestone Architect cho Doanh nghiệp.</summary>
public sealed class ArchitectProjectDraftTool(
    ICatalogService catalogService,
    IProjectService projectService) : IAiTool
{
    public string Name => "architect_project_draft";
    public string Description => "[G4] Thiết kế đề tài hoàn chỉnh từ ý tưởng của Doanh nghiệp (ánh xạ kỹ năng Catalog, đề xuất mô tả bài toán, yêu cầu kỹ thuật, phụ cấp, cột mốc) và tạo bản nháp DRAFT trong hệ thống.";
    public bool RequiresConfirmation => true;
    public bool IsDeepReasoningPreferred => true;

    public JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "title": { "type": "string" },
            "summary": { "type": "string" },
            "problemStatement": { "type": "string" },
            "businessRequirements": { "type": "string" },
            "technicalConstraints": { "type": "string" },
            "difficulty": { "type": "string", "enum": ["BEGINNER", "INTERMEDIATE", "ADVANCED"] },
            "workType": { "type": "string", "enum": ["ONSITE", "HYBRID", "REMOTE"] },
            "durationWeeks": { "type": "integer", "minimum": 4, "maximum": 52 },
            "expectedStudentCount": { "type": "integer", "minimum": 2, "maximum": 8 },
            "allowanceAmount": { "type": "integer", "minimum": 0 },
            "skillCodes": { "type": "array", "items": { "type": "string" } },
            "deliverables": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "name": { "type": "string" },
                  "description": { "type": "string" }
                }
              }
            }
          },
          "required": ["title", "summary", "problemStatement"]
        }
        """);

    public bool IsAuthorized(ICurrentUser currentUser) =>
        currentUser.IsAuthenticated && currentUser.CompanyId.HasValue && currentUser.HasPermission(PermissionNames.ProjectsCreate);

    public Task<AiPendingActionPreview?> BuildPendingPreviewAsync(JsonElement args, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        var title = AiToolSchemaHelper.GetString(args, "title") ?? "Đề tài mới";
        return Task.FromResult<AiPendingActionPreview?>(new AiPendingActionPreview(
            $"Tạo bản nháp đề tài: {title}",
            "Khởi tạo bản nháp (DRAFT) để doanh nghiệp rà soát và gửi Khoa/Admin thẩm định.",
            "MEDIUM",
            args.Clone()));
    }

    public async Task<AiToolExecutionResult> ExecuteAsync(JsonElement args, ICurrentUser currentUser, AiToolRuntimeContext context, CancellationToken cancellationToken)
    {
        var companyId = currentUser.CompanyId!.Value;
        var allSkills = await catalogService.GetSkillsAsync(false, cancellationToken);
        var requestedCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (args.TryGetProperty("skillCodes", out var codesEl) && codesEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in codesEl.EnumerateArray())
            {
                if (!string.IsNullOrWhiteSpace(item.GetString())) requestedCodes.Add(item.GetString()!.Trim());
            }
        }

        var matchedSkills = allSkills
            .Where(s => requestedCodes.Contains(s.Code) || requestedCodes.Contains(s.Name))
            .Take(5)
            .Select(s => new ProjectSkillItem { SkillId = s.Id, RequirementLevel = RequirementLevel.INTERMEDIATE, IsRequired = true })
            .ToList();

        var deliverables = new List<ProjectDeliverableItem>();
        if (args.TryGetProperty("deliverables", out var delEl) && delEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var d in delEl.EnumerateArray().Take(6))
            {
                var dName = AiToolSchemaHelper.GetString(d, "name");
                if (!string.IsNullOrWhiteSpace(dName))
                {
                    deliverables.Add(new ProjectDeliverableItem { Name = dName, Description = AiToolSchemaHelper.GetString(d, "description") });
                }
            }
        }

        Enum.TryParse<ProjectDifficulty>(AiToolSchemaHelper.GetString(args, "difficulty"), true, out var difficulty);
        if (!Enum.IsDefined(difficulty)) difficulty = ProjectDifficulty.INTERMEDIATE;
        Enum.TryParse<ProjectWorkType>(AiToolSchemaHelper.GetString(args, "workType"), true, out var workType);
        if (!Enum.IsDefined(workType)) workType = ProjectWorkType.HYBRID;

        var expected = Math.Clamp(AiToolSchemaHelper.GetInt(args, "expectedStudentCount") ?? 4, 2, 8);
        var (outcome, created) = await projectService.CreateProjectAsync(companyId, new CreateProjectRequest
        {
            Title = AiToolSchemaHelper.GetString(args, "title") ?? "Đề tài R&D mới",
            Summary = AiToolSchemaHelper.GetString(args, "summary"),
            ProblemStatement = AiToolSchemaHelper.GetString(args, "problemStatement"),
            BusinessRequirements = AiToolSchemaHelper.GetString(args, "businessRequirements"),
            TechnicalConstraints = AiToolSchemaHelper.GetString(args, "technicalConstraints"),
            Difficulty = difficulty,
            WorkType = workType,
            DurationWeeks = Math.Clamp(AiToolSchemaHelper.GetInt(args, "durationWeeks") ?? 12, 4, 52),
            ExpectedStudentCount = expected,
            MinTeamSize = Math.Max(2, expected - 1),
            MaxTeamSize = Math.Min(8, expected + 1),
            AllowanceAmount = AiToolSchemaHelper.GetInt(args, "allowanceAmount"),
            AllowanceCurrency = "VND",
            Skills = matchedSkills,
            Deliverables = deliverables,
        }, cancellationToken);

        if (outcome != ProjectCreateOutcome.Created || created is null)
        {
            return new AiToolExecutionResult(false, AiToolSchemaHelper.Serialize(new { error = "Không thể tạo đề tài (kiểm tra trạng thái xác minh công ty).", outcome = outcome.ToString() }));
        }

        return new AiToolExecutionResult(
            true,
            AiToolSchemaHelper.Serialize(created),
            UiActions: [new AiUiActionCommand("NAVIGATE", "/company/projects", null, $"Mở danh sách đề tài xem bản nháp “{created.Title}”", QueryKeysToInvalidate: ["company-projects", "projects"])],
            MutatedDomain: true);
    }
}

/// <summary>G3: Meeting Minutes -> Batch Kanban Tasks.</summary>
public sealed class MeetingMinutesToKanbanTool(
    IMeetingService meetingService,
    IProjectTaskService taskService) : IAiTool
{
    public string Name => "convert_meeting_minutes_to_kanban";
    public string Description => "[G3] Đọc biên bản họp của dự án và tạo hàng loạt thẻ công việc Kanban từ các đầu việc đã thống nhất trong cuộc họp.";
    public bool RequiresConfirmation => true;
    public bool IsDeepReasoningPreferred => true;

    public JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "projectId": { "type": "string" },
            "meetingId": { "type": "string", "description": "GUID cuộc họp để đọc biên bản (tùy chọn)" },
            "tasks": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "title": { "type": "string" },
                  "description": { "type": "string" },
                  "priority": { "type": "string", "enum": ["LOW", "MEDIUM", "HIGH", "CRITICAL"] }
                },
                "required": ["title"]
              }
            }
          },
          "required": ["projectId", "tasks"]
        }
        """);

    public bool IsAuthorized(ICurrentUser currentUser) => currentUser.IsAuthenticated && currentUser.UserId.HasValue;

    public async Task<AiPendingActionPreview?> BuildPendingPreviewAsync(JsonElement args, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        var count = args.TryGetProperty("tasks", out var t) && t.ValueKind == JsonValueKind.Array ? t.GetArrayLength() : 0;
        var meetingId = AiToolSchemaHelper.GetGuid(args, "meetingId");
        var minutes = meetingId.HasValue
            ? await meetingService.GetMinutesAsync(currentUser.UserId!.Value, meetingId.Value, cancellationToken)
            : default;

        return new AiPendingActionPreview(
            $"Tạo hàng loạt {count} thẻ Kanban từ biên bản họp",
            minutes.Minutes is not null ? $"Nguồn biên bản cuộc họp cập nhật gần nhất." : "Tạo danh sách thẻ công việc vào bảng Kanban của dự án.",
            "LOW",
            args.Clone());
    }

    public async Task<AiToolExecutionResult> ExecuteAsync(JsonElement args, ICurrentUser currentUser, AiToolRuntimeContext context, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId!.Value;
        var projectId = AiToolSchemaHelper.GetGuid(args, "projectId");
        if (!projectId.HasValue) return new AiToolExecutionResult(false, "{\"error\":\"Thiếu projectId.\"}");

        var created = new List<ProjectTaskResponse>();
        if (args.TryGetProperty("tasks", out var tasksEl) && tasksEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in tasksEl.EnumerateArray().Take(15))
            {
                var title = AiToolSchemaHelper.GetString(item, "title");
                if (string.IsNullOrWhiteSpace(title)) continue;
                Enum.TryParse<Domain.Workspaces.ProjectTaskPriority>(AiToolSchemaHelper.GetString(item, "priority"), true, out var priority);
                if (!Enum.IsDefined(priority)) priority = Domain.Workspaces.ProjectTaskPriority.MEDIUM;

                var (outcome, task) = await taskService.CreateAsync(userId, projectId.Value, new CreateProjectTaskRequest
                {
                    Title = title,
                    Description = AiToolSchemaHelper.GetString(item, "description"),
                    Priority = priority,
                }, cancellationToken);

                if (outcome == ProjectTaskOutcome.Success && task is not null) created.Add(task);
            }
        }

        if (created.Count == 0)
        {
            return new AiToolExecutionResult(false, "{\"error\":\"Không tạo được thẻ nào (kiểm tra quyền thành viên dự án).\"}");
        }

        var route = currentUser.Roles.Contains(RoleNames.Company) ? $"/company/workspace/{projectId}"
            : currentUser.Roles.Contains(RoleNames.Lecturer) ? $"/lecturer/workspace/{projectId}"
            : $"/student/workspace/{projectId}";

        var cardData = AiToolSchemaHelper.SerializeElement(new { count = created.Count, tasks = created });
        return new AiToolExecutionResult(
            true,
            AiToolSchemaHelper.Serialize(new { createdCount = created.Count, tasks = created }),
            UiActions: [new AiUiActionCommand("NAVIGATE", route, null, $"Đã tạo {created.Count} thẻ Kanban từ biên bản họp", QueryKeysToInvalidate: ["workspace", "tasks"])],
            Cards: [new AiInteractiveCardPayload("KANBAN_BATCH", $"Đã tạo {created.Count} thẻ Kanban", "Đồng bộ trực tiếp vào cột Backlog/Todo", cardData)],
            MutatedDomain: true);
    }
}

public sealed class ScheduleProjectMeetingTool(IMeetingService meetingService) : IAiTool
{
    public string Name => "schedule_project_meeting";
    public string Description => "Đặt lịch họp Sprint hoặc họp hướng dẫn cho dự án (Doanh nghiệp, Giảng viên, Admin hoặc Sinh viên thành viên khi cài đặt dự án cho phép).";
    public bool RequiresConfirmation => true;
    public bool IsDeepReasoningPreferred => false;

    public JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "projectId": { "type": "string" },
            "title": { "type": "string" },
            "description": { "type": "string" },
            "startAtIso": { "type": "string", "description": "Thời gian bắt đầu ISO-8601 UTC" },
            "durationMinutes": { "type": "integer", "minimum": 15, "maximum": 240 },
            "meetingUrl": { "type": "string" }
          },
          "required": ["projectId", "title", "startAtIso"]
        }
        """);

    public bool IsAuthorized(ICurrentUser currentUser) =>
        currentUser.IsAuthenticated && (
            currentUser.Roles.Contains(RoleNames.Company)
            || currentUser.Roles.Contains(RoleNames.Lecturer)
            || currentUser.Roles.Contains(RoleNames.Student)
            || currentUser.Roles.Contains(RoleNames.Admin)
            || currentUser.Roles.Contains(RoleNames.SuperAdmin));

    public Task<AiPendingActionPreview?> BuildPendingPreviewAsync(JsonElement args, ICurrentUser currentUser, CancellationToken cancellationToken) =>
        Task.FromResult<AiPendingActionPreview?>(new AiPendingActionPreview(
            $"Đặt lịch họp: {AiToolSchemaHelper.GetString(args, "title") ?? "Họp dự án"}",
            $"Thời gian dự kiến: {AiToolSchemaHelper.GetString(args, "startAtIso")}",
            "LOW",
            args.Clone()));

    public async Task<AiToolExecutionResult> ExecuteAsync(JsonElement args, ICurrentUser currentUser, AiToolRuntimeContext context, CancellationToken cancellationToken)
    {
        var projectId = AiToolSchemaHelper.GetGuid(args, "projectId");
        var title = AiToolSchemaHelper.GetString(args, "title");
        if (!projectId.HasValue || string.IsNullOrWhiteSpace(title)) return new AiToolExecutionResult(false, "{\"error\":\"Thiếu projectId hoặc tiêu đề cuộc họp.\"}");

        var startAt = DateTimeOffset.TryParse(AiToolSchemaHelper.GetString(args, "startAtIso"), out var parsed)
            ? parsed.ToUniversalTime()
            : DateTimeOffset.UtcNow.AddDays(1);
        var duration = Math.Clamp(AiToolSchemaHelper.GetInt(args, "durationMinutes") ?? 60, 15, 240);

        var meeting = await meetingService.CreateAsync(currentUser.UserId!.Value, projectId.Value, new CreateMeetingRequest
        {
            Title = title,
            Description = AiToolSchemaHelper.GetString(args, "description"),
            StartAt = startAt,
            EndAt = startAt.AddMinutes(duration),
            ExternalUrl = AiToolSchemaHelper.GetString(args, "meetingUrl"),
        }, cancellationToken);

        if (meeting is null) return new AiToolExecutionResult(false, "{\"error\":\"Không thể tạo cuộc họp (kiểm tra quyền dự án).\"}");

        var route = currentUser.Roles.Contains(RoleNames.Company)
            ? "/company/meetings"
            : currentUser.Roles.Contains(RoleNames.Lecturer)
                ? "/lecturer/schedule"
                : "/student/meetings";
        return new AiToolExecutionResult(
            true,
            AiToolSchemaHelper.Serialize(meeting),
            UiActions: [new AiUiActionCommand("NAVIGATE", route, null, $"Đã tạo lịch họp “{meeting.Title}”", QueryKeysToInvalidate: ["meetings"])],
            MutatedDomain: true);
    }
}

public sealed class GetLecturerInsightsAndGradingTool(
    IDashboardService dashboardService,
    IProjectApprovalService approvalService,
    ISubmissionService submissionService,
    IAcademicEvaluationService evaluationService,
    IWorkspaceService workspaceService) : IAiTool
{
    public string Name => "get_lecturer_risk_and_grading_insights";
    public string Description => "[G5-GV] Phân tích Dashboard Giảng viên: các dự án có nguy cơ trễ, cột mốc quá hạn, đề tài chờ Khoa/GV phê duyệt, bài nộp chờ Technical Review, và tổng hợp đóng góp/Rubric của dự án đang hướng dẫn.";
    public bool RequiresConfirmation => false;
    public bool IsDeepReasoningPreferred => true;

    public JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "projectId": { "type": "string", "description": "Tùy chọn: GUID dự án để soi chi tiết Rubric & đóng góp" }
          }
        }
        """);

    public bool IsAuthorized(ICurrentUser currentUser) =>
        currentUser.IsAuthenticated && currentUser.UserId.HasValue && currentUser.Roles.Contains(RoleNames.Lecturer);

    public async Task<AiToolExecutionResult> ExecuteAsync(JsonElement args, ICurrentUser currentUser, AiToolRuntimeContext context, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId!.Value;
        var dashboard = await dashboardService.GetLecturerDashboardAsync(userId, cancellationToken);
        var approvals = currentUser.HasPermission(PermissionNames.ProjectsApprove)
            ? await approvalService.ListApprovalsAsync("PENDING", new AdminApprovalQuery { Page = 1, PageSize = 10 }, cancellationToken)
            : null;
        var submissions = await submissionService.ListLecturerAsync(userId, cancellationToken);

        object? projectGradingDetail = null;
        var projectId = AiToolSchemaHelper.GetGuid(args, "projectId");
        if (projectId.HasValue)
        {
            var overview = await workspaceService.GetOverviewAsync(currentUser, projectId.Value, cancellationToken);
            var team = await workspaceService.GetTeamAsync(currentUser, projectId.Value, cancellationToken);
            var rubric = await evaluationService.GetProjectRubricAsync(projectId.Value, cancellationToken);
            projectGradingDetail = new { overview, team, rubric };
        }

        return new AiToolExecutionResult(true, AiToolSchemaHelper.Serialize(new
        {
            dashboard,
            pendingApprovals = approvals?.Data ?? [],
            submissionsToReview = submissions.Take(12),
            projectGradingDetail,
        }));
    }
}

public sealed class DecideProjectApprovalTool(IProjectApprovalService approvalService) : IAiTool
{
    public string Name => "decide_project_approval";
    public string Description => "Phê duyệt, yêu cầu chỉnh sửa hoặc từ chối một đề tài đang chờ thẩm định (yêu cầu quyền projects.approve).";
    public bool RequiresConfirmation => true;
    public bool IsDeepReasoningPreferred => false;

    public JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "projectId": { "type": "string" },
            "decision": { "type": "string", "enum": ["APPROVED", "CHANGES_REQUESTED", "REJECTED"] },
            "note": { "type": "string" }
          },
          "required": ["projectId", "decision"]
        }
        """);

    public bool IsAuthorized(ICurrentUser currentUser) =>
        currentUser.IsAuthenticated && currentUser.HasPermission(PermissionNames.ProjectsApprove);

    public async Task<AiPendingActionPreview?> BuildPendingPreviewAsync(JsonElement args, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        var projectId = AiToolSchemaHelper.GetGuid(args, "projectId");
        var detail = projectId.HasValue ? await approvalService.GetApprovalDetailAsync(projectId.Value, cancellationToken) : null;
        var decision = AiToolSchemaHelper.GetString(args, "decision") ?? "APPROVED";

        return new AiPendingActionPreview(
            $"Thẩm định đề tài ({decision}): {detail?.Title ?? projectId?.ToString()}",
            AiToolSchemaHelper.GetString(args, "note") ?? "Thực hiện quyết định thẩm định đề tài.",
            "HIGH",
            args.Clone());
    }

    public async Task<AiToolExecutionResult> ExecuteAsync(JsonElement args, ICurrentUser currentUser, AiToolRuntimeContext context, CancellationToken cancellationToken)
    {
        var projectId = AiToolSchemaHelper.GetGuid(args, "projectId");
        if (!projectId.HasValue || !Enum.TryParse<ProjectDecision>(AiToolSchemaHelper.GetString(args, "decision"), true, out var decision))
        {
            return new AiToolExecutionResult(false, "{\"error\":\"Thông tin projectId hoặc quyết định không hợp lệ.\"}");
        }

        var (outcome, detail) = await approvalService.DecideAsync(
            projectId.Value,
            currentUser.UserId!.Value,
            decision,
            AiToolSchemaHelper.GetString(args, "note"),
            cancellationToken);

        return outcome == AdminDecisionOutcome.Applied
            ? new AiToolExecutionResult(
                true,
                AiToolSchemaHelper.Serialize(detail!),
                UiActions: [new AiUiActionCommand("REFRESH_QUERY", null, null, "Cập nhật danh sách duyệt đề tài", QueryKeysToInvalidate: ["approvals", "projects"])],
                MutatedDomain: true)
            : new AiToolExecutionResult(false, AiToolSchemaHelper.Serialize(new { error = "Không thể thẩm định đề tài này.", outcome = outcome.ToString() }));
    }
}

public sealed class DecideCompanyApplicationTool(IApplicationService applicationService) : IAiTool
{
    public string Name => "decide_company_application";
    public string Description => "Đưa ra quyết định cho hồ sơ ứng tuyển của sinh viên/nhóm (SHORTLISTED, ACCEPTED, REJECTED) thuộc doanh nghiệp hiện tại.";
    public bool RequiresConfirmation => true;
    public bool IsDeepReasoningPreferred => false;

    public JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "applicationId": { "type": "string" },
            "targetStatus": { "type": "string", "enum": ["SHORTLISTED", "ACCEPTED", "REJECTED"] },
            "reason": { "type": "string" }
          },
          "required": ["applicationId", "targetStatus"]
        }
        """);

    public bool IsAuthorized(ICurrentUser currentUser) =>
        currentUser.IsAuthenticated && currentUser.CompanyId.HasValue && currentUser.HasPermission(PermissionNames.ApplicationsReview);

    public Task<AiPendingActionPreview?> BuildPendingPreviewAsync(JsonElement args, ICurrentUser currentUser, CancellationToken cancellationToken) =>
        Task.FromResult<AiPendingActionPreview?>(new AiPendingActionPreview(
            $"Cập nhật hồ sơ ứng tuyển → {AiToolSchemaHelper.GetString(args, "targetStatus")}",
            AiToolSchemaHelper.GetString(args, "reason") ?? "Quyết định sàng lọc ứng viên.",
            "HIGH",
            args.Clone()));

    public async Task<AiToolExecutionResult> ExecuteAsync(JsonElement args, ICurrentUser currentUser, AiToolRuntimeContext context, CancellationToken cancellationToken)
    {
        var appId = AiToolSchemaHelper.GetGuid(args, "applicationId");
        if (!appId.HasValue || !Enum.TryParse<ApplicationStatus>(AiToolSchemaHelper.GetString(args, "targetStatus"), true, out var status))
        {
            return new AiToolExecutionResult(false, "{\"error\":\"Thông tin applicationId hoặc trạng thái không hợp lệ.\"}");
        }

        var (outcome, app) = await applicationService.DecideCompanyApplicationAsync(
            currentUser.CompanyId!.Value,
            currentUser.UserId!.Value,
            appId.Value,
            status,
            new ApplicationDecisionRequest { Reason = AiToolSchemaHelper.GetString(args, "reason") },
            cancellationToken);

        return outcome == ApplicationWithdrawOutcome.Withdrawn && app is not null
            ? new AiToolExecutionResult(
                true,
                AiToolSchemaHelper.Serialize(app!),
                UiActions: [new AiUiActionCommand("NAVIGATE", "/company/applications", null, "Cập nhật trạng thái hồ sơ ứng tuyển", QueryKeysToInvalidate: ["company-applications", "applications"])],
                MutatedDomain: true)
            : new AiToolExecutionResult(false, AiToolSchemaHelper.Serialize(new { error = "Không thể cập nhật đơn ứng tuyển.", outcome = outcome.ToString() }));
    }
}
