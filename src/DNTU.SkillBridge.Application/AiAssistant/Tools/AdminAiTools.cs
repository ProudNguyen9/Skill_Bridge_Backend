using System.Text.Json;
using DNTU.SkillBridge.Application.Administration;
using DNTU.SkillBridge.Application.Analytics;
using DNTU.SkillBridge.Application.Chat;
using DNTU.SkillBridge.Application.Common.Security;
using DNTU.SkillBridge.Domain.Identity;

namespace DNTU.SkillBridge.Application.AiAssistant.Tools;

public sealed class GetAdminPlatformInsightsTool(
    IAdminGovernanceService governanceService,
    IAdminVerificationService verificationService,
    IAnalyticsService analyticsService,
    IChatModerationService chatModerationService) : IAiTool
{
    public string Name => "get_admin_platform_insights";
    public string Description => "Phân tích toàn bộ hệ thống cho Quản trị viên: KPI tổng hợp, phân tích cung-cầu kỹ năng (Skill Gap), danh sách Doanh nghiệp và Giảng viên chờ duyệt, thống kê kiểm duyệt chat và Audit Logs gần nhất.";
    public bool RequiresConfirmation => false;
    public bool IsDeepReasoningPreferred => true;

    public JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""{ "type": "object", "properties": {} }""");

    public bool IsAuthorized(ICurrentUser currentUser) =>
        currentUser.IsAuthenticated && (currentUser.Roles.Contains(RoleNames.Admin) || currentUser.Roles.Contains(RoleNames.SuperAdmin));

    public async Task<AiToolExecutionResult> ExecuteAsync(JsonElement args, ICurrentUser currentUser, AiToolRuntimeContext context, CancellationToken cancellationToken)
    {
        var dashboard = await governanceService.GetDashboardAsync(cancellationToken);
        var overview = await analyticsService.GetOverviewAsync(cancellationToken);
        var skillGap = await analyticsService.GetSkillsAsync(cancellationToken);
        var pendingCompanies = await verificationService.ListCompaniesAsync("PENDING", cancellationToken);
        var pendingLecturers = await verificationService.ListLecturersAsync("PENDING", cancellationToken);
        var chatStats = await chatModerationService.GetModerationStatsAsync(cancellationToken);
        var recentLogs = await governanceService.ListAuditLogsAsync(new AdminAuditLogListQuery { Page = 1, PageSize = 10 }, cancellationToken);

        return new AiToolExecutionResult(true, AiToolSchemaHelper.Serialize(new
        {
            dashboard,
            analyticsOverview = overview,
            topSkillGaps = skillGap.Take(12),
            pendingCompanies = pendingCompanies.Take(10),
            pendingLecturers = pendingLecturers.Take(10),
            chatStats,
            recentAuditLogs = recentLogs.Data,
        }));
    }
}

public sealed class AdminVerifyPartnerOrLecturerTool(IAdminVerificationService verificationService) : IAiTool
{
    public string Name => "admin_verify_company_or_lecturer";
    public string Description => "Xác minh/từ chối Doanh nghiệp hoặc phê duyệt/từ chối Giảng viên đang chờ duyệt (yêu cầu quyền Admin).";
    public bool RequiresConfirmation => true;
    public bool IsDeepReasoningPreferred => false;

    public JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "targetType": { "type": "string", "enum": ["COMPANY", "LECTURER"] },
            "targetId": { "type": "string" },
            "approve": { "type": "boolean" },
            "note": { "type": "string" }
          },
          "required": ["targetType", "targetId", "approve"]
        }
        """);

    public bool IsAuthorized(ICurrentUser currentUser) =>
        currentUser.IsAuthenticated
        && (currentUser.HasPermission(PermissionNames.CompaniesVerify) || currentUser.HasPermission(PermissionNames.LecturersApprove));

    public Task<AiPendingActionPreview?> BuildPendingPreviewAsync(JsonElement args, ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        var type = AiToolSchemaHelper.GetString(args, "targetType") ?? "COMPANY";
        var approve = AiToolSchemaHelper.GetBool(args, "approve") ?? true;
        return Task.FromResult<AiPendingActionPreview?>(new AiPendingActionPreview(
            $"{(approve ? "Phê duyệt" : "Từ chối")} {(type == "LECTURER" ? "Giảng viên" : "Doanh nghiệp")}",
            AiToolSchemaHelper.GetString(args, "note") ?? "Thực hiện duyệt hồ sơ hệ thống.",
            "HIGH",
            args.Clone()));
    }

    public async Task<AiToolExecutionResult> ExecuteAsync(JsonElement args, ICurrentUser currentUser, AiToolRuntimeContext context, CancellationToken cancellationToken)
    {
        var targetType = AiToolSchemaHelper.GetString(args, "targetType")?.ToUpperInvariant() ?? "COMPANY";
        var targetId = AiToolSchemaHelper.GetGuid(args, "targetId");
        var approve = AiToolSchemaHelper.GetBool(args, "approve") ?? true;
        var note = AiToolSchemaHelper.GetString(args, "note");
        if (!targetId.HasValue) return new AiToolExecutionResult(false, "{\"error\":\"Thiếu targetId.\"}");

        if (targetType == "LECTURER")
        {
            if (!currentUser.HasPermission(PermissionNames.LecturersApprove))
                return new AiToolExecutionResult(false, "{\"error\":\"Thiếu quyền lecturers.approve.\"}");
            var outcome = await verificationService.DecideLecturerAsync(currentUser.UserId!.Value, targetId.Value, approve, note, cancellationToken);
            return new AiToolExecutionResult(
                outcome is LecturerReviewOutcome.Approved or LecturerReviewOutcome.Rejected,
                AiToolSchemaHelper.Serialize(new { outcome = outcome.ToString() }),
                UiActions: [new AiUiActionCommand("NAVIGATE", "/admin/approvals/lecturers", null, "Cập nhật danh sách duyệt Giảng viên", QueryKeysToInvalidate: ["admin-lecturers"])],
                MutatedDomain: true);
        }

        if (!currentUser.HasPermission(PermissionNames.CompaniesVerify))
            return new AiToolExecutionResult(false, "{\"error\":\"Thiếu quyền companies.verify.\"}");
        var compOutcome = await verificationService.DecideCompanyAsync(currentUser.UserId!.Value, targetId.Value, approve, note, cancellationToken);
        return new AiToolExecutionResult(
            compOutcome is CompanyReviewOutcome.Verified or CompanyReviewOutcome.Rejected,
            AiToolSchemaHelper.Serialize(new { outcome = compOutcome.ToString() }),
            UiActions: [new AiUiActionCommand("NAVIGATE", "/admin/companies", null, "Cập nhật danh sách Doanh nghiệp", QueryKeysToInvalidate: ["admin-companies"])],
            MutatedDomain: true);
    }
}

public sealed class AdminBroadcastAnnouncementTool(IAdminGovernanceService governanceService) : IAiTool
{
    public string Name => "admin_broadcast_announcement";
    public string Description => "Phát thông báo hệ thống tới toàn bộ người dùng hoặc nhóm vai trò cụ thể (STUDENT, COMPANY, LECTURER).";
    public bool RequiresConfirmation => true;
    public bool IsDeepReasoningPreferred => false;

    public JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "title": { "type": "string", "description": "Nội dung thông báo tối đa 300 ký tự" },
            "targetRoles": { "type": "array", "items": { "type": "string", "enum": ["STUDENT", "COMPANY", "LECTURER"] } }
          },
          "required": ["title"]
        }
        """);

    public bool IsAuthorized(ICurrentUser currentUser) =>
        currentUser.IsAuthenticated && (currentUser.Roles.Contains(RoleNames.Admin) || currentUser.Roles.Contains(RoleNames.SuperAdmin));

    public Task<AiPendingActionPreview?> BuildPendingPreviewAsync(JsonElement args, ICurrentUser currentUser, CancellationToken cancellationToken) =>
        Task.FromResult<AiPendingActionPreview?>(new AiPendingActionPreview(
            "Phát thông báo hệ thống (Broadcast)",
            AiToolSchemaHelper.GetString(args, "title") ?? string.Empty,
            "HIGH",
            args.Clone()));

    public async Task<AiToolExecutionResult> ExecuteAsync(JsonElement args, ICurrentUser currentUser, AiToolRuntimeContext context, CancellationToken cancellationToken)
    {
        var title = AiToolSchemaHelper.GetString(args, "title");
        if (string.IsNullOrWhiteSpace(title)) return new AiToolExecutionResult(false, "{\"error\":\"Thiếu tiêu đề thông báo.\"}");

        var roles = new List<string>();
        if (args.TryGetProperty("targetRoles", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var r in arr.EnumerateArray())
            {
                if (!string.IsNullOrWhiteSpace(r.GetString())) roles.Add(r.GetString()!.Trim().ToUpperInvariant());
            }
        }

        var result = await governanceService.BroadcastAsync(
            currentUser.UserId!.Value,
            new AdminBroadcastRequest(title, "SYSTEM_ANNOUNCEMENT", roles),
            cancellationToken);

        return new AiToolExecutionResult(
            true,
            AiToolSchemaHelper.Serialize(result),
            UiActions: [new AiUiActionCommand("OPEN_BELL", null, null, $"Đã gửi thông báo tới {result.Recipients} tài khoản", QueryKeysToInvalidate: ["notifications"])],
            MutatedDomain: true);
    }
}
