using System.Text.Json;
using DNTU.SkillBridge.Application.Abstractions;
using DNTU.SkillBridge.Application.Catalog;
using DNTU.SkillBridge.Application.Common;
using DNTU.SkillBridge.Application.Common.Security;
using DNTU.SkillBridge.Application.News;
using DNTU.SkillBridge.Application.Notifications;
using DNTU.SkillBridge.Application.Projects;
using DNTU.SkillBridge.Domain.Identity;

namespace DNTU.SkillBridge.Application.AiAssistant.Tools;

public sealed class SearchOpenProjectsPublicTool(IProjectSearchService projectSearchService) : IAiTool
{
    public string Name => "search_open_projects_public";
    public string Description => "Tìm kiếm danh sách các đề tài R&D đang mở công khai trên DNTU SkillBridge theo từ khóa, độ khó, hình thức làm việc (ONSITE/HYBRID/REMOTE). Dùng được cho cả Khách (Guest) và người dùng đã đăng nhập.";
    public bool RequiresConfirmation => false;
    public bool IsDeepReasoningPreferred => false;

    public JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "search": { "type": "string", "description": "Từ khóa tiêu đề, công nghệ hoặc mô tả" },
            "difficulty": { "type": "string", "enum": ["BEGINNER", "INTERMEDIATE", "ADVANCED"] },
            "workType": { "type": "string", "enum": ["ONSITE", "HYBRID", "REMOTE"] },
            "applicationStatus": { "type": "string", "enum": ["RECRUITING", "APPROVED", "IN_PROGRESS", "COMPLETED"] },
            "pageSize": { "type": "integer", "minimum": 1, "maximum": 12 }
          }
        }
        """);

    public bool IsAuthorized(ICurrentUser currentUser) => true;

    public async Task<AiToolExecutionResult> ExecuteAsync(JsonElement args, ICurrentUser currentUser, AiToolRuntimeContext context, CancellationToken cancellationToken)
    {
        var query = new PublicProjectFilterQuery
        {
            Search = AiToolSchemaHelper.GetString(args, "search"),
            Difficulty = AiToolSchemaHelper.GetString(args, "difficulty"),
            WorkType = AiToolSchemaHelper.GetString(args, "workType"),
            ApplicationStatus = AiToolSchemaHelper.GetString(args, "applicationStatus") ?? "RECRUITING",
            Page = 1,
            PageSize = Math.Clamp(AiToolSchemaHelper.GetInt(args, "pageSize") ?? 6, 1, 12),
            Sort = "newest",
        };

        var result = await projectSearchService.SearchPublicProjectsAsync(query, cancellationToken);
        var items = result.Data.Select(p => new
        {
            p.Id,
            p.Title,
            p.Slug,
            p.CompanyName,
            p.Difficulty,
            p.WorkType,
            p.DurationWeeks,
            p.AllowanceAmount,
            p.AllowanceCurrency,
            p.Status,
            p.SkillNames,
            p.ApplicationDeadline,
            detailUrl = currentUser.Roles.Contains(RoleNames.Student) ? $"/student/projects/{p.Slug}" : $"/projects/{p.Slug}",
        }).ToList();

        var cardData = AiToolSchemaHelper.SerializeElement(new { projects = items, total = result.Meta.TotalItems });
        var cards = items.Count > 0
            ? new[] { new AiInteractiveCardPayload("PROJECT_LIST", $"Tìm thấy {result.Meta.TotalItems} đề tài phù hợp", "Nhấn để mở chi tiết đề tài", cardData) }
            : [];

        return new AiToolExecutionResult(true, AiToolSchemaHelper.Serialize(new { total = result.Meta.TotalItems, items }), Cards: cards);
    }
}

public sealed class GetPublicProjectDetailsTool(IProjectSearchService projectSearchService) : IAiTool
{
    public string Name => "get_public_project_details";
    public string Description => "Xem chi tiết một đề tài công khai theo slug (mục tiêu, yêu cầu nghiệp vụ, kỹ năng cần thiết, phụ cấp, cột mốc mẫu).";
    public bool RequiresConfirmation => false;
    public bool IsDeepReasoningPreferred => false;

    public JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "slug": { "type": "string", "description": "Slug của đề tài trên URL" }
          },
          "required": ["slug"]
        }
        """);

    public bool IsAuthorized(ICurrentUser currentUser) => true;

    public async Task<AiToolExecutionResult> ExecuteAsync(JsonElement args, ICurrentUser currentUser, AiToolRuntimeContext context, CancellationToken cancellationToken)
    {
        var slug = AiToolSchemaHelper.GetString(args, "slug");
        if (string.IsNullOrWhiteSpace(slug)) return new AiToolExecutionResult(false, "{\"error\":\"Thiếu slug đề tài.\"}");

        var detail = await projectSearchService.GetPublicProjectBySlugAsync(slug, cancellationToken);
        if (detail is null) return new AiToolExecutionResult(false, "{\"error\":\"Không tìm thấy đề tài công khai này.\"}");

        var milestones = await projectSearchService.ListPublicProjectMilestonesAsync(detail.Id, cancellationToken);
        return new AiToolExecutionResult(true, AiToolSchemaHelper.Serialize(new { detail, milestones }));
    }
}

public sealed class ListCatalogTaxonomyTool(ICatalogService catalogService, INewsService newsService) : IAiTool
{
    public string Name => "list_catalog_and_news";
    public string Description => "Tra cứu danh mục kỹ năng chuẩn, ngành nghề, khoa/chuyên ngành DNTU hoặc tin tức công khai mới nhất trên nền tảng.";
    public bool RequiresConfirmation => false;
    public bool IsDeepReasoningPreferred => false;

    public JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "kind": { "type": "string", "enum": ["skills", "industries", "faculties", "majors", "news", "all"] },
            "searchNews": { "type": "string" }
          }
        }
        """);

    public bool IsAuthorized(ICurrentUser currentUser) => true;

    public async Task<AiToolExecutionResult> ExecuteAsync(JsonElement args, ICurrentUser currentUser, AiToolRuntimeContext context, CancellationToken cancellationToken)
    {
        var kind = AiToolSchemaHelper.GetString(args, "kind")?.ToLowerInvariant() ?? "all";
        var payload = new Dictionary<string, object?>();

        if (kind is "skills" or "all")
        {
            var skills = await catalogService.GetSkillsAsync(false, cancellationToken);
            payload["skills"] = skills.Take(40).Select(s => new { s.Id, s.Code, s.Name, s.Category });
        }
        if (kind is "industries" or "all")
        {
            payload["industries"] = await catalogService.GetIndustriesAsync(false, cancellationToken);
        }
        if (kind is "faculties" or "all")
        {
            payload["faculties"] = await catalogService.GetFacultiesAsync(false, cancellationToken);
        }
        if (kind is "majors" or "all")
        {
            payload["majors"] = await catalogService.GetMajorsAsync(null, false, cancellationToken);
        }
        if (kind is "news" or "all")
        {
            var news = await newsService.ListPublicAsync(new PublicNewsListQuery
            {
                Page = 1,
                PageSize = 5,
                Search = AiToolSchemaHelper.GetString(args, "searchNews"),
            }, cancellationToken);
            payload["news"] = news.Data;
        }

        return new AiToolExecutionResult(true, AiToolSchemaHelper.Serialize(payload));
    }
}

public sealed class NavigateAndSpotlightUiTool : IAiTool
{
    private static readonly HashSet<string> ExactValidRoutes = new(StringComparer.OrdinalIgnoreCase)
    {
        "/",
        "/about",
        "/projects",
        "/companies",
        "/products",
        "/news",
        "/login",
        "/register",
        "/forgot-password",
        "/reset-password",
        "/verify-email",
        "/notifications",
        "/settings",
        "/onboarding/company",
        "/student",
        "/student/dashboard",
        "/student/assistant",
        "/student/projects",
        "/student/my-projects",
        "/student/applications",
        "/student/teams",
        "/student/lecturer-invitations",
        "/student/meetings",
        "/student/portfolio",
        "/student/profile/edit",
        "/student/messages",
        "/student/notifications",
        "/student/settings",
        "/company",
        "/company/dashboard",
        "/company/assistant",
        "/company/projects",
        "/company/projects/create",
        "/company/applications",
        "/company/workspace",
        "/company/lecturer-invitations",
        "/company/meetings",
        "/company/allowance",
        "/company/profile",
        "/company/messages",
        "/company/notifications",
        "/company/settings",
        "/lecturer",
        "/lecturer/dashboard",
        "/lecturer/assistant",
        "/lecturer/pending",
        "/lecturer/projects",
        "/lecturer/evaluation",
        "/lecturer/skills/verification",
        "/lecturer/recommendations",
        "/lecturer/schedule",
        "/lecturer/profile",
        "/lecturer/messages",
        "/lecturer/notifications",
        "/lecturer/help",
        "/lecturer/settings",
        "/admin",
        "/admin/dashboard",
        "/admin/assistant",
        "/admin/ai-assistant",
        "/admin/approvals/projects",
        "/admin/approvals/lecturers",
        "/admin/companies",
        "/admin/projects/monitor",
        "/admin/users",
        "/admin/catalog",
        "/admin/reports",
        "/admin/chat-reports",
        "/admin/finance",
        "/admin/policies/commitments",
        "/admin/cms/home",
        "/admin/cms/about",
        "/admin/news",
        "/admin/news/new",
        "/admin/audit-logs",
        "/admin/messages",
        "/admin/notifications",
        "/admin/settings",
    };

    private static readonly string[] ValidDynamicPrefixes =
    [
        "/projects/",
        "/companies/",
        "/products/",
        "/news/",
        "/student/projects/",
        "/student/teams/",
        "/student/workspace/",
        "/company/projects/",
        "/company/workspace/",
        "/lecturer/projects/",
        "/lecturer/workspace/",
        "/admin/approvals/projects/",
        "/admin/news/",
        "/admin/projects/",
    ];

    public string Name => "navigate_and_spotlight_ui";
    public string Description => "Chuẩn bị chuỗi các bước dẫn đường giao diện (1–6 bước đồng bộ 1-1 với từng bước bạn giải thích trong chat: bấm gì / chỉ vào vùng nào và để làm gì) để chiếu hoặc thao tác hộ sau khi người dùng đồng ý.";
    public bool RequiresConfirmation => false;
    public bool IsDeepReasoningPreferred => false;

    public JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "steps": {
              "type": "array",
              "description": "Khuyến khích dùng 2–6 bước đồng bộ 1-1 với các bước bạn hướng dẫn trong chat (VD: Bước 1 mở trang nếu chưa ở trang đó, Bước 2 chỉ/chọn vai trò, Bước 3 chỉ vào ô nhập thông tin, Bước 4 chỉ nút xác nhận).",
              "items": {
                "type": "object",
                "properties": {
                  "actionType": { "type": "string", "enum": ["NAVIGATE", "CLICK", "OPEN_BELL", "HIGHLIGHT", "SCROLL_TO"] },
                  "targetRoute": { "type": "string", "description": "Đường dẫn nội bộ hợp lệ bắt đầu bằng / (BẮT BUỘC bỏ trống nếu người dùng đã ở sẵn trang đó hoặc thao tác ngay trên trang hiện tại)" },
                  "selector": { "type": "string", "description": "CSS selector chuẩn hoặc text:<tên nút>. KHÔNG dùng :has-text." },
                  "label": { "type": "string", "description": "Giải thích rõ ràng bằng tiếng Việt: đang bấm/chỉ vào nút hoặc mục nào, và bấm/chỉ vào đó để làm gì." }
                },
                "required": ["actionType", "label"]
              }
            },
            "actionType": { "type": "string", "enum": ["NAVIGATE", "CLICK", "OPEN_BELL", "HIGHLIGHT", "SCROLL_TO"] },
            "targetRoute": { "type": "string", "description": "Đường dẫn nội bộ hợp lệ bắt đầu bằng / (dùng khi chỉ có 1 bước)" },
            "selector": { "type": "string", "description": "CSS selector chuẩn hoặc text:<tên nút>. KHÔNG dùng :has-text." },
            "label": { "type": "string", "description": "Câu giải thích rõ ràng bằng tiếng Việt: bấm/chỉ vào đâu và để làm gì." }
          }
        }
        """);

    public bool IsAuthorized(ICurrentUser currentUser) => true;

    public Task<AiToolExecutionResult> ExecuteAsync(JsonElement args, ICurrentUser currentUser, AiToolRuntimeContext context, CancellationToken cancellationToken)
    {
        var actions = new List<AiUiActionCommand>();
        var anyRequiresLogin = false;

        if (args.TryGetProperty("steps", out var stepsProp) && stepsProp.ValueKind == JsonValueKind.Array && stepsProp.GetArrayLength() > 0)
        {
            foreach (var stepEl in stepsProp.EnumerateArray().Take(6))
            {
                if (stepEl.ValueKind != JsonValueKind.Object) continue;
                var built = ValidateAndBuildAction(stepEl, currentUser, out var errorJson, out var reqLogin);
                if (built is null)
                {
                    return Task.FromResult(new AiToolExecutionResult(false, errorJson!));
                }
                actions.Add(built);
                if (reqLogin)
                {
                    anyRequiresLogin = true;
                    break;
                }
            }
        }
        else
        {
            var built = ValidateAndBuildAction(args, currentUser, out var errorJson, out var reqLogin);
            if (built is null)
            {
                return Task.FromResult(new AiToolExecutionResult(false, errorJson!));
            }
            actions.Add(built);
            anyRequiresLogin = reqLogin;
        }

        if (actions.Count == 0)
        {
            return Task.FromResult(new AiToolExecutionResult(false, "{\"error\":\"Thiếu thông tin bước điều hướng hợp lệ.\"}"));
        }

        return Task.FromResult(new AiToolExecutionResult(
            true,
            AiToolSchemaHelper.Serialize(new
            {
                queued = true,
                stepCount = actions.Count,
                steps = actions.Select(a => new { a.ActionType, a.TargetRoute, a.Selector, a.Label }),
                requiresLogin = anyRequiresLogin,
            }),
            UiActions: actions));
    }

    private static AiUiActionCommand? ValidateAndBuildAction(
        JsonElement args,
        ICurrentUser currentUser,
        out string? errorJson,
        out bool requiresLogin)
    {
        errorJson = null;
        requiresLogin = false;

        var actionType = AiToolSchemaHelper.GetString(args, "actionType")?.ToUpperInvariant() ?? "NAVIGATE";
        var rawRoute = AiToolSchemaHelper.GetString(args, "targetRoute");
        var selector = AiToolSchemaHelper.GetString(args, "selector")?.Trim();
        var label = AiToolSchemaHelper.GetString(args, "label") ?? "Dẫn đường tới vị trí thao tác phù hợp.";

        string? route = null;
        if (!string.IsNullOrWhiteSpace(rawRoute))
        {
            var trimmedRoute = rawRoute.Trim();
            if (trimmedRoute.Contains("://", StringComparison.Ordinal)
                || trimmedRoute.StartsWith("//", StringComparison.Ordinal)
                || trimmedRoute.Contains('\\', StringComparison.Ordinal)
                || trimmedRoute.Contains("..", StringComparison.Ordinal)
                || trimmedRoute.Contains(':', StringComparison.Ordinal))
            {
                errorJson = "{\"error\":\"Đường dẫn điều hướng không hợp lệ hoặc không thuộc nội bộ hệ thống.\"}";
                return null;
            }

            route = NormalizeAliasRoute(trimmedRoute, currentUser);
            if (!IsValidAppRoute(route))
            {
                errorJson = AiToolSchemaHelper.Serialize(new
                {
                    error = $"Đường dẫn '{rawRoute}' không tồn tại trên hệ thống. Hãy chọn đúng route trong Bản đồ Điều hướng (VD: /projects, /companies, /products, /news, /about, /register, /login, /forgot-password hoặc portal theo vai trò).",
                });
                return null;
            }

            var isAdmin = currentUser.Roles.Contains(RoleNames.Admin) || currentUser.Roles.Contains(RoleNames.SuperAdmin);
            var isPortalRoute =
                route.StartsWith("/admin", StringComparison.OrdinalIgnoreCase)
                || route.StartsWith("/company", StringComparison.OrdinalIgnoreCase)
                || route.StartsWith("/lecturer", StringComparison.OrdinalIgnoreCase)
                || route.StartsWith("/student", StringComparison.OrdinalIgnoreCase)
                || route.StartsWith("/onboarding", StringComparison.OrdinalIgnoreCase);

            if (!currentUser.IsAuthenticated && isPortalRoute)
            {
                route = "/login";
                requiresLogin = true;
                label = "Mở trang Đăng nhập (bạn cần đăng nhập tài khoản trước để sử dụng tính năng nội bộ này).";
            }
            else if (currentUser.IsAuthenticated && !isAdmin)
            {
                if ((route.StartsWith("/admin", StringComparison.OrdinalIgnoreCase))
                    || (route.StartsWith("/company", StringComparison.OrdinalIgnoreCase) && !currentUser.Roles.Contains(RoleNames.Company))
                    || (route.StartsWith("/lecturer", StringComparison.OrdinalIgnoreCase) && !currentUser.Roles.Contains(RoleNames.Lecturer))
                    || (route.StartsWith("/student", StringComparison.OrdinalIgnoreCase) && !currentUser.Roles.Contains(RoleNames.Student)))
                {
                    errorJson = "{\"error\":\"Đường dẫn không nằm trong phân quyền vai trò hiện tại của bạn.\"}";
                    return null;
                }
            }
        }

        if (actionType == "OPEN_BELL" && string.IsNullOrWhiteSpace(selector))
        {
            selector = "[aria-label='Thông báo và việc cần làm']";
        }

        return new AiUiActionCommand(actionType, route, string.IsNullOrWhiteSpace(selector) ? null : selector, label);
    }

    private static string NormalizeAliasRoute(string raw, ICurrentUser currentUser)
    {
        var pathOnly = raw.Split('?')[0].Trim();
        if (pathOnly.Length > 1)
        {
            pathOnly = pathOnly.TrimEnd('/');
        }

        var lower = pathOnly.ToLowerInvariant();
        var mapped = lower switch
        {
            "/signup" or "/sign-up" or "/auth/register" or "/dang-ky" => "/register",
            "/signin" or "/sign-in" or "/auth/login" or "/dang-nhap" => "/login",
            "/forgot" or "/auth/forgot-password" or "/quen-mat-khau" or "/reset" => "/forgot-password",
            "/project" => "/projects",
            "/company-list" => "/companies",
            "/product" => "/products",
            "/dashboard" => ResolveRoleRoute(currentUser, "/student/dashboard", "/company/dashboard", "/lecturer/dashboard", "/admin/dashboard"),
            "/assistant" or "/ai" or "/ai-chat" or "/cu-tri-tue" => ResolveRoleRoute(currentUser, "/student/assistant", "/company/assistant", "/lecturer/assistant", "/admin/assistant"),
            "/profile" => ResolveRoleRoute(currentUser, "/student/profile/edit", "/company/profile", "/lecturer/profile", "/admin/settings"),
            "/messages" => ResolveRoleRoute(currentUser, "/student/messages", "/company/messages", "/lecturer/messages", "/admin/messages"),
            "/notifications" => ResolveRoleRoute(currentUser, "/student/notifications", "/company/notifications", "/lecturer/notifications", "/admin/notifications"),
            "/settings" => ResolveRoleRoute(currentUser, "/student/settings", "/company/settings", "/lecturer/settings", "/admin/settings"),
            _ => pathOnly,
        };

        return mapped;
    }

    private static string ResolveRoleRoute(ICurrentUser user, string student, string company, string lecturer, string admin)
    {
        if (!user.IsAuthenticated) return "/login";
        if (user.Roles.Contains(RoleNames.Admin) || user.Roles.Contains(RoleNames.SuperAdmin)) return admin;
        if (user.Roles.Contains(RoleNames.Lecturer)) return lecturer;
        if (user.Roles.Contains(RoleNames.Company)) return company;
        return student;
    }

    private static bool IsValidAppRoute(string route)
    {
        if (!route.StartsWith('/') || route.StartsWith("//") || route.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        var pathOnly = route.Split('?')[0];
        if (pathOnly.Length > 1)
        {
            pathOnly = pathOnly.TrimEnd('/');
        }

        if (ExactValidRoutes.Contains(pathOnly))
        {
            return true;
        }

        return ValidDynamicPrefixes.Any(prefix =>
            pathOnly.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && pathOnly.Length > prefix.Length);
    }
}

public sealed class PrefillUiFormTool : IAiTool
{
    public string Name => "prefill_ui_form";
    public string Description => "Điền sẵn dữ liệu nháp (hiệu ứng gõ từng chữ trước mắt người dùng) vào biểu mẫu trên giao diện để người dùng kiểm tra lại trước khi bấm Lưu/Nộp.";
    public bool RequiresConfirmation => false;
    public bool IsDeepReasoningPreferred => false;

    public JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "targetRoute": { "type": "string", "description": "Route chứa form nếu cần chuyển tới trước" },
            "label": { "type": "string", "description": "Mô tả thao tác điền form" },
            "fields": { "type": "object", "description": "Cặp key-value tên trường / selector và giá trị cần điền" }
          },
          "required": ["label", "fields"]
        }
        """);

    public bool IsAuthorized(ICurrentUser currentUser) => currentUser.IsAuthenticated;

    public Task<AiToolExecutionResult> ExecuteAsync(JsonElement args, ICurrentUser currentUser, AiToolRuntimeContext context, CancellationToken cancellationToken)
    {
        var rawTargetRoute = AiToolSchemaHelper.GetString(args, "targetRoute");
        string? targetRoute = null;
        if (!string.IsNullOrWhiteSpace(rawTargetRoute))
        {
            var trimmed = rawTargetRoute.Trim();
            if (!trimmed.StartsWith('/')
                || trimmed.StartsWith("//", StringComparison.Ordinal)
                || trimmed.Contains("://", StringComparison.Ordinal)
                || trimmed.Contains('\\', StringComparison.Ordinal)
                || trimmed.Contains("..", StringComparison.Ordinal)
                || trimmed.Contains(':', StringComparison.Ordinal)
                || AiAgentSafetyRules.IsForbiddenUiRoute(trimmed))
            {
                return Task.FromResult(new AiToolExecutionResult(false, "{\"error\":\"Không thể điền sẵn biểu mẫu ở đường dẫn nhạy cảm hoặc không hợp lệ.\"}"));
            }

            targetRoute = trimmed;
        }

        var label = AiToolSchemaHelper.GetString(args, "label") ?? "Đang điền sẵn thông tin biểu mẫu giúp bạn...";
        args.TryGetProperty("fields", out var fields);

        var uiAction = new AiUiActionCommand("PREFILL_FORM", targetRoute, null, label, fields.Clone());
        return Task.FromResult(new AiToolExecutionResult(
            true,
            AiToolSchemaHelper.Serialize(new { prefilled = true, label }),
            UiActions: [uiAction]));
    }
}

public sealed class SummarizeNotificationsTool(INotificationService notificationService) : IAiTool
{
    public string Name => "summarize_and_prioritize_notifications";
    public string Description => "Đọc danh sách thông báo của người dùng hiện tại, phân nhóm việc khẩn cấp và tóm tắt chi tiết kèm đường dẫn xử lý.";
    public bool RequiresConfirmation => false;
    public bool IsDeepReasoningPreferred => false;

    public JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "unreadOnly": { "type": "boolean" },
            "excludeChatMessages": { "type": "boolean" },
            "limit": { "type": "integer", "minimum": 1, "maximum": 40 }
          }
        }
        """);

    public bool IsAuthorized(ICurrentUser currentUser) => currentUser.IsAuthenticated && currentUser.UserId.HasValue;

    public async Task<AiToolExecutionResult> ExecuteAsync(JsonElement args, ICurrentUser currentUser, AiToolRuntimeContext context, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId!.Value;
        var unreadOnly = AiToolSchemaHelper.GetBool(args, "unreadOnly") ?? false;
        var excludeChat = AiToolSchemaHelper.GetBool(args, "excludeChatMessages") ?? true;
        var limit = Math.Clamp(AiToolSchemaHelper.GetInt(args, "limit") ?? 25, 1, 40);

        var unreadCount = await notificationService.UnreadCountAsync(userId, excludeChat, cancellationToken);
        var items = await notificationService.ListAsync(userId, 1, limit, excludeChat, unreadOnly, cancellationToken);

        var cardData = AiToolSchemaHelper.SerializeElement(new { unreadCount, notifications = items.Take(8) });
        var cards = new[]
        {
            new AiInteractiveCardPayload("NOTIFICATION_DIGEST", $"Tổng hợp {unreadCount} thông báo chưa đọc", "Cập nhật trực tiếp từ hộp chuông của bạn", cardData),
        };

        return new AiToolExecutionResult(true, AiToolSchemaHelper.Serialize(new { unreadCount, items }), Cards: cards);
    }
}

public sealed class ManageNotificationsAndRemindersTool(
    INotificationService notificationService,
    IOutboxEnqueuer outboxEnqueuer,
    IUnitOfWork unitOfWork) : IAiTool
{
    public string Name => "manage_notifications_and_reminders";
    public string Description => "Tác động trực tiếp lên hệ thống thông báo của người dùng: đánh dấu đã đọc (1 tin hoặc tất cả), xóa 1 thông báo, tạm hoãn (Snooze) thông báo để nhắc lại sau X phút, hoặc tạo lời nhắc việc cá nhân mới vào chuông thông báo.";
    public bool RequiresConfirmation => false;
    public bool IsDeepReasoningPreferred => false;

    public JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "operation": { "type": "string", "enum": ["MARK_READ", "MARK_ALL_READ", "DELETE", "SNOOZE", "CREATE_REMINDER"] },
            "notificationId": { "type": "string", "description": "GUID thông báo (bắt buộc cho MARK_READ, DELETE, SNOOZE)" },
            "delayMinutes": { "type": "integer", "minimum": 1, "maximum": 10080, "description": "Số phút chờ nhắc lại (cho SNOOZE hoặc CREATE_REMINDER)" },
            "reminderTitle": { "type": "string", "description": "Nội dung tiêu đề lời nhắc" },
            "reminderNote": { "type": "string" },
            "targetUrl": { "type": "string" }
          },
          "required": ["operation"]
        }
        """);

    public bool IsAuthorized(ICurrentUser currentUser) => currentUser.IsAuthenticated && currentUser.UserId.HasValue;

    public async Task<AiToolExecutionResult> ExecuteAsync(JsonElement args, ICurrentUser currentUser, AiToolRuntimeContext context, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId!.Value;
        var op = AiToolSchemaHelper.GetString(args, "operation")?.ToUpperInvariant() ?? "MARK_ALL_READ";
        var notifId = AiToolSchemaHelper.GetGuid(args, "notificationId");
        var delayMinutes = Math.Clamp(AiToolSchemaHelper.GetInt(args, "delayMinutes") ?? 30, 1, 10080);

        var uiActions = new List<AiUiActionCommand>();
        object outcome;

        switch (op)
        {
            case "MARK_ALL_READ":
                await notificationService.MarkAllReadAsync(userId, excludeChatMessages: false, cancellationToken);
                uiActions.Add(new AiUiActionCommand("HIGHLIGHT", null, "[aria-label='Thông báo và việc cần làm']", "Đã đồng bộ đánh dấu tất cả thông báo đã đọc", QueryKeysToInvalidate: ["notifications"]));
                outcome = new { status = "marked_all_read" };
                break;

            case "MARK_READ":
                if (!notifId.HasValue) return new AiToolExecutionResult(false, "{\"error\":\"Thiếu notificationId.\"}");
                var readOk = await notificationService.MarkReadAsync(userId, notifId.Value, cancellationToken);
                uiActions.Add(new AiUiActionCommand("REFRESH_QUERY", null, null, "Làm mới chuông thông báo", QueryKeysToInvalidate: ["notifications"]));
                outcome = new { status = readOk ? "marked_read" : "not_found", notificationId = notifId };
                break;

            case "DELETE":
                if (!notifId.HasValue) return new AiToolExecutionResult(false, "{\"error\":\"Thiếu notificationId.\"}");
                var delOk = await notificationService.DeleteAsync(userId, notifId.Value, cancellationToken);
                uiActions.Add(new AiUiActionCommand("REFRESH_QUERY", null, null, "Đã xóa thông báo", QueryKeysToInvalidate: ["notifications"]));
                outcome = new { status = delOk ? "deleted" : "not_found", notificationId = notifId };
                break;

            case "SNOOZE":
                if (!notifId.HasValue) return new AiToolExecutionResult(false, "{\"error\":\"Thiếu notificationId để tạm hoãn.\"}");
                var existing = await notificationService.GetAsync(userId, notifId.Value, cancellationToken);
                if (existing is null) return new AiToolExecutionResult(false, "{\"error\":\"Không tìm thấy thông báo cần hoãn.\"}");
                await notificationService.MarkReadAsync(userId, notifId.Value, cancellationToken);

                var snoozePayload = JsonSerializer.Serialize(new
                {
                    UserId = userId,
                    Title = $"[Nhắc lại] {existing.Title}",
                    Note = AiToolSchemaHelper.GetString(args, "reminderNote") ?? "Thông báo bạn nhờ Trợ lý AI tạm hoãn trước đó.",
                    Url = SanitizeSafeRoute(AiToolSchemaHelper.GetString(args, "targetUrl"), context.ClientRoute),
                    SourceNotificationId = notifId.Value,
                });
                outboxEnqueuer.Enqueue("ai.notification.snooze", snoozePayload, DateTimeOffset.UtcNow.AddMinutes(delayMinutes));
                await unitOfWork.SaveChangesAsync(cancellationToken);
                uiActions.Add(new AiUiActionCommand("HIGHLIGHT", null, "[aria-label='Thông báo và việc cần làm']", $"Đã hoãn thông báo & hẹn nhắc sau {delayMinutes} phút", QueryKeysToInvalidate: ["notifications"]));
                outcome = new { status = "snoozed", snoozeMinutes = delayMinutes, note = "Lưu ý: thông báo sẽ phát lại qua chuông Outbox theo lịch hẹn." };
                break;

            case "CREATE_REMINDER":
                var title = AiToolSchemaHelper.GetString(args, "reminderTitle");
                if (string.IsNullOrWhiteSpace(title)) return new AiToolExecutionResult(false, "{\"error\":\"Thiếu tiêu đề lời nhắc.\"}");
                var reminderPayload = JsonSerializer.Serialize(new
                {
                    UserId = userId,
                    Title = title,
                    Note = AiToolSchemaHelper.GetString(args, "reminderNote"),
                    Url = SanitizeSafeRoute(AiToolSchemaHelper.GetString(args, "targetUrl"), context.ClientRoute),
                    SourceNotificationId = (Guid?)null,
                });
                outboxEnqueuer.Enqueue("ai.reminder.schedule", reminderPayload, DateTimeOffset.UtcNow.AddMinutes(delayMinutes));
                await unitOfWork.SaveChangesAsync(cancellationToken);
                uiActions.Add(new AiUiActionCommand("HIGHLIGHT", null, "[aria-label='Thông báo và việc cần làm']", $"Đã hẹn lời nhắc “{title}” vào chuông thông báo", QueryKeysToInvalidate: ["notifications"]));
                outcome = new { status = "reminder_created", title, delayMinutes };
                break;

            default:
                return new AiToolExecutionResult(false, "{\"error\":\"Operation không hợp lệ.\"}");
        }

        return new AiToolExecutionResult(true, AiToolSchemaHelper.Serialize(outcome), UiActions: uiActions, MutatedDomain: true);
    }

    private static string? SanitizeSafeRoute(string? rawUrl, string? fallback)
    {
        foreach (var candidate in new[] { rawUrl, fallback })
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            var trimmed = candidate.Trim();
            if (trimmed.StartsWith('/')
                && !trimmed.StartsWith("//", StringComparison.Ordinal)
                && !trimmed.Contains("://", StringComparison.Ordinal)
                && !trimmed.Contains('\\', StringComparison.Ordinal)
                && !trimmed.Contains(':', StringComparison.Ordinal))
            {
                return trimmed;
            }
        }

        return null;
    }
}
