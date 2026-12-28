using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNTU.SkillBridge.Application.Common.Options;
using DNTU.SkillBridge.Application.Notifications;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DNTU.SkillBridge.Infrastructure.Notifications;

public sealed class OneSignalWebPushSender(
    HttpClient httpClient,
    IOptions<OneSignalOptions> options,
    IOptions<AppOptions> appOptions,
    ILogger<OneSignalWebPushSender> logger) : IWebPushSender
{
    private const string Endpoint = "https://api.onesignal.com/notifications";
    private const string FallbackPath = "/notifications";

    public WebPushClientConfig GetClientConfig(Guid userId) =>
        options.Value.Enabled
            ? new WebPushClientConfig(true, options.Value.AppId, CreateExternalId(userId))
            : new WebPushClientConfig(false, null, null);

    public async Task SendAsync(WebPushMessage message, CancellationToken cancellationToken = default)
    {
        if (!options.Value.Enabled) return;

        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = JsonContent.Create(new
            {
                app_id = options.Value.AppId,
                target_channel = "push",
                isAnyWeb = true,
                include_aliases = new { external_id = new[] { CreateExternalId(message.UserId) } },
                // OneSignal bắt buộc có khóa "en"; đây cũng là nội dung mặc định cho mọi ngôn ngữ.
                headings = new { en = appOptions.Value.Name },
                contents = new { en = message.Title },
                url = ResolveUrl(message.ActionUrl),
                web_push_topic = message.NotificationId.ToString("N"),
                data = new { notificationId = message.NotificationId, type = message.Type },
            }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Key", options.Value.RestApiKey);

        using var response = await httpClient.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning("OneSignal returned HTTP {Status} for notification {NotificationId}: {Body}",
                (int)response.StatusCode, message.NotificationId, body.Length > 500 ? body[..500] : body);
        }
        else if (!HasMessageId(body))
        {
            // HTTP 200 không kèm id: người dùng chưa bật thông báo trên trình duyệt nào.
            logger.LogDebug("OneSignal has no web subscription for notification {NotificationId}.", message.NotificationId);
        }
    }

    /// <summary>
    /// External ID do client tự khai với OneSignal, nên không dùng thẳng UserId (người khác có thể biết
    /// và đăng ký nhận hộ). Giá trị HMAC này chỉ lấy được qua API đã xác thực của chính người dùng đó.
    /// </summary>
    private string CreateExternalId(Guid userId) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(options.Value.RestApiKey!),
            Encoding.UTF8.GetBytes("onesignal-external-id:" + userId.ToString("N"))));

    private string ResolveUrl(string? actionUrl)
    {
        // Chỉ nhận đường dẫn nội bộ, tránh thông báo dẫn ra trang ngoài.
        var isInternalPath = actionUrl is ['/', ..] && !actionUrl.StartsWith("//", StringComparison.Ordinal) && !actionUrl.Contains('\\');
        return appOptions.Value.FrontendBaseUrl.TrimEnd('/') + (isInternalPath ? actionUrl : FallbackPath);
    }

    private static bool HasMessageId(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("id", out var id)
                && !string.IsNullOrEmpty(id.ToString());
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
