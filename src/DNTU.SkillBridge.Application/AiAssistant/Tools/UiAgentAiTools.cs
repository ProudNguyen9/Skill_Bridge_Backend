using System.Text.Json;
using DNTU.SkillBridge.Application.Common.Security;
using DNTU.SkillBridge.Domain.Identity;

namespace DNTU.SkillBridge.Application.AiAssistant.Tools;

public static class AiAgentSafetyRules
{
    private static readonly string[] ForbiddenUiPrefixes =
    [
        "/auth",
        "/account",
        "/login",
        "/register",
        "/forgot-password",
        "/reset-password",
        "/verify-email",
        "/payments",
        "/sepay",
        "/company/allowance",
        "/admin/finance",
        "/admin/ai-assistant",
        "/admin/users",
        "/admin/roles",
        "/settings",
        "/student/settings",
        "/company/settings",
        "/lecturer/settings",
        "/admin/settings",
    ];

    private static readonly string[] TeamWorkspaceForbiddenUiPrefixes =
    [
        "/login",
        "/register",
        "/forgot-password",
        "/reset-password",
        "/verify-email",
        "/magic",
        "/admin",
        "/profile",
        "/account",
        "/auth",
        "/payments",
        "/sepay",
    ];

    private static readonly string[] ForbiddenApiPrefixes =
    [
        "/api/v1/payments",
        "/api/v1/sepay",
        "/api/v1/integrations/sepay",
        "/api/v1/company/funding-orders",
        "/api/v1/admin/disbursements",
        "/api/v1/admin/ai-assistant",
        "/api/v1/admin/users",
        "/api/v1/admin/roles",
        "/api/v1/account",
    ];

    private static readonly string[] TeamWorkspaceForbiddenApiPrefixes =
    [
        "/api/v1/auth",
        "/api/v1/admin",
        "/api/v1/tokens",
        "/api/v1/webhooks",
        "/internal",
    ];

    public static bool IsForbiddenUiRoute(string? rawRoute, string? clientApp = null)
    {
        if (string.IsNullOrWhiteSpace(rawRoute))
        {
            return false;
        }

        var trimmed = rawRoute.Trim();
        if (trimmed.Contains("://", StringComparison.Ordinal)
            || trimmed.StartsWith("//", StringComparison.Ordinal)
            || trimmed.Contains('\\', StringComparison.Ordinal)
            || trimmed.Contains("..", StringComparison.Ordinal)
            || trimmed.Contains(':', StringComparison.Ordinal))
        {
            return true;
        }

        var pathOnly = trimmed.Split(['?', '#'], 2)[0].TrimEnd('/');
        if (string.IsNullOrEmpty(pathOnly))
        {
            pathOnly = "/";
        }

        if (string.Equals(clientApp, "teamworkspace", StringComparison.OrdinalIgnoreCase))
        {
            if (TeamWorkspaceForbiddenUiPrefixes.Any(prefix => MatchesPrefix(pathOnly, prefix)))
                return true;
            var segments = pathOnly.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length >= 2 && string.Equals(segments[1], "settings", StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        return ForbiddenUiPrefixes.Any(prefix => MatchesPrefix(pathOnly, prefix))
            || pathOnly.EndsWith("/commitment", StringComparison.OrdinalIgnoreCase)
            || pathOnly.Contains("/commitment/", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsForbiddenApiRequest(string? method, string? rawPath, string? clientApp = null)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return false;
        }

        var pathOnly = rawPath.Split(['?', '#'], 2)[0].Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(pathOnly))
        {
            pathOnly = "/";
        }

        if (string.Equals(clientApp, "teamworkspace", StringComparison.OrdinalIgnoreCase))
        {
            if (TeamWorkspaceForbiddenApiPrefixes.Any(prefix => MatchesPrefix(pathOnly, prefix))
                || ForbiddenApiPrefixes.Any(prefix => MatchesPrefix(pathOnly, prefix)))
                return true;
            if (pathOnly.Contains("/api-tokens", StringComparison.OrdinalIgnoreCase)
                || pathOnly.Contains("/webhooks", StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        if (ForbiddenApiPrefixes.Any(prefix => MatchesPrefix(pathOnly, prefix))
            || pathOnly.Contains("/funding-orders", StringComparison.OrdinalIgnoreCase)
            || pathOnly.EndsWith("/checkout", StringComparison.OrdinalIgnoreCase)
            || pathOnly.Contains("/checkout/", StringComparison.OrdinalIgnoreCase)
            || pathOnly.EndsWith("/commitment", StringComparison.OrdinalIgnoreCase)
            || pathOnly.Contains("/commitment/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (MatchesPrefix(pathOnly, "/api/v1/auth"))
        {
            if (pathOnly.Equals("/api/v1/auth/refresh", StringComparison.OrdinalIgnoreCase)
                || pathOnly.Equals("/api/v1/auth/me", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return true;
        }

        return false;
    }

    public static (bool IsValid, string? NormalizedPath, string? ErrorMessage) ValidateUiNavigateRoute(
        string? rawPath,
        ICurrentUser currentUser,
        string? clientApp = null)
    {
        if (!currentUser.IsAuthenticated || !currentUser.UserId.HasValue)
        {
            return (false, null, "Cần đăng nhập để AI tự điều hướng giao diện.");
        }

        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return (false, null, "Đường dẫn điều hướng không được để trống.");
        }

        var trimmed = rawPath.Trim();
        if (!trimmed.StartsWith('/')
            || trimmed.StartsWith("//", StringComparison.Ordinal)
            || trimmed.Contains("..", StringComparison.Ordinal)
            || trimmed.Contains('\\', StringComparison.Ordinal)
            || trimmed.Contains(':', StringComparison.Ordinal))
        {
            return (false, null, "Chỉ cho phép đường dẫn nội bộ hợp lệ bắt đầu bằng '/', không chứa '..', '//' hoặc URL bên ngoài.");
        }

        var pathOnly = trimmed.Split(['?', '#'], 2)[0];
        if (pathOnly.Length > 1)
        {
            pathOnly = pathOnly.TrimEnd('/');
        }

        if (IsForbiddenUiRoute(pathOnly, clientApp))
        {
            return (false, null, $"Đường dẫn '{pathOnly}' thuộc vùng cấm; thao tác này AI không được phép làm, người dùng cần tự thực hiện.");
        }

        if (string.Equals(clientApp, "teamworkspace", StringComparison.OrdinalIgnoreCase))
        {
            return (true, trimmed, null);
        }

        var isAdmin = currentUser.Roles.Contains(RoleNames.Admin) || currentUser.Roles.Contains(RoleNames.SuperAdmin);
        if (!isAdmin)
        {
            if (MatchesPrefix(pathOnly, "/admin")
                || (MatchesPrefix(pathOnly, "/company") && !currentUser.Roles.Contains(RoleNames.Company))
                || (MatchesPrefix(pathOnly, "/lecturer") && !currentUser.Roles.Contains(RoleNames.Lecturer))
                || (MatchesPrefix(pathOnly, "/student") && !currentUser.Roles.Contains(RoleNames.Student)))
            {
                return (false, null, $"Đường dẫn '{pathOnly}' không thuộc quyền vai trò hiện tại của bạn.");
            }
        }

        return (true, trimmed, null);
    }

    private static bool MatchesPrefix(string normalizedPath, string prefix) =>
        normalizedPath.Equals(prefix, StringComparison.OrdinalIgnoreCase)
        || normalizedPath.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase);
}

public abstract class ClientUiAgentToolBase : IAiTool
{
    public abstract string Name { get; }
    public abstract string Description { get; }
    public abstract JsonElement ParameterSchema { get; }
    public bool RequiresConfirmation => false;
    public bool IsDeepReasoningPreferred => false;
    public bool IsClientExecuted => true;

    public bool IsAuthorized(ICurrentUser currentUser) =>
        currentUser.IsAuthenticated && currentUser.UserId.HasValue;

    public Task<AiToolExecutionResult> ExecuteAsync(
        JsonElement args,
        ICurrentUser currentUser,
        AiToolRuntimeContext context,
        CancellationToken cancellationToken) =>
        Task.FromResult(new AiToolExecutionResult(
            false,
            "{\"error\":\"Tool giao diện chỉ được thực thi trên trình duyệt của người dùng qua giao thức client_tool_calls.\"}"));
}

public sealed class UiReadPageTool : ClientUiAgentToolBase
{
    public override string Name => "ui_read_page";
    public override string Description => "Đọc ảnh chụp DOM hiện tại của trang đang mở kèm danh sách phần tử tương tác được đánh số [1], [2]...";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "reason": { "type": "string", "description": "Mô tả ngắn tiếng Việt về việc đang đọc trang nào." }
          }
        }
        """);
}

public sealed class UiClickTool : ClientUiAgentToolBase
{
    public override string Name => "ui_click";
    public override string Description => "Bấm vào phần tử tương tác theo số thứ tự [ref] trong ảnh chụp trang mới nhất và trả về ảnh chụp trang mới.";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "ref": { "type": "integer", "description": "Số thứ tự [n] của phần tử từ ảnh chụp trang mới nhất." },
            "reason": { "type": "string", "description": "Mô tả ngắn tiếng Việt cho người dùng biết đang bấm gì." }
          },
          "required": ["ref"]
        }
        """);
}

public sealed class UiTypeTool : ClientUiAgentToolBase
{
    public override string Name => "ui_type";
    public override string Description => "Nhập văn bản vào ô nhập liệu [ref] (không bao giờ nhập vào ô mật khẩu, OTP hoặc chọn file) và trả về ảnh chụp trang mới.";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "ref": { "type": "integer", "description": "Số thứ tự [n] của ô nhập liệu từ ảnh chụp trang mới nhất." },
            "text": { "type": "string", "description": "Nội dung văn bản cần nhập." },
            "clearFirst": { "type": "boolean", "description": "Xóa nội dung cũ trước khi nhập (mặc định true)." },
            "reason": { "type": "string", "description": "Mô tả ngắn tiếng Việt về thao tác nhập." }
          },
          "required": ["ref", "text"]
        }
        """);
}

public sealed class UiSelectTool : ClientUiAgentToolBase
{
    public override string Name => "ui_select";
    public override string Description => "Chọn giá trị trong thẻ select hoặc combobox theo số thứ tự [ref] và trả về ảnh chụp trang mới.";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "ref": { "type": "integer", "description": "Số thứ tự [n] của dropdown/select từ ảnh chụp trang mới nhất." },
            "value": { "type": "string", "description": "Giá trị hoặc nhãn tùy chọn cần chọn." },
            "reason": { "type": "string", "description": "Mô tả ngắn tiếng Việt về lựa chọn." }
          },
          "required": ["ref", "value"]
        }
        """);
}

public sealed class UiPressKeyTool : ClientUiAgentToolBase
{
    public override string Name => "ui_press_key";
    public override string Description => "Nhấn phím bàn phím (Enter, Escape hoặc Tab) trên phần tử đang focus và trả về ảnh chụp trang mới.";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "key": { "type": "string", "enum": ["Enter", "Escape", "Tab"], "description": "Phím cần nhấn." },
            "reason": { "type": "string", "description": "Mô tả ngắn tiếng Việt." }
          },
          "required": ["key"]
        }
        """);
}

public sealed class UiScrollTool : ClientUiAgentToolBase
{
    public override string Name => "ui_scroll";
    public override string Description => "Cuộn trang hoặc cuộn tới phần tử [ref] để xem thêm nội dung bị khuất, sau đó trả về ảnh chụp trang mới.";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "direction": { "type": "string", "enum": ["up", "down", "top", "bottom"], "description": "Hướng cuộn nếu không truyền ref." },
            "ref": { "type": "integer", "description": "Số thứ tự [n] cần cuộn tới (tùy chọn)." },
            "reason": { "type": "string", "description": "Mô tả ngắn tiếng Việt." }
          }
        }
        """);
}

public sealed class UiNavigateTool : ClientUiAgentToolBase
{
    public override string Name => "ui_navigate";
    public override string Description => "Điều hướng trình duyệt tới đường dẫn nội bộ hợp lệ bắt đầu bằng '/' (trừ vùng cấm như đăng nhập/thanh toán/phân quyền) và trả về ảnh chụp trang mới.";
    public override JsonElement ParameterSchema => AiToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "path": { "type": "string", "description": "Đường dẫn nội bộ bắt đầu bằng '/', ví dụ /student/teams hoặc /projects." },
            "reason": { "type": "string", "description": "Mô tả ngắn tiếng Việt." }
          },
          "required": ["path"]
        }
        """);
}
