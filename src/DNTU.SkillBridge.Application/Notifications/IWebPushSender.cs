namespace DNTU.SkillBridge.Application.Notifications;

/// <summary>Thông báo đẩy ra trình duyệt web (hiện cả khi người dùng không mở SkillBridge).</summary>
public interface IWebPushSender
{
    WebPushClientConfig GetClientConfig(Guid userId);

    Task SendAsync(WebPushMessage message, CancellationToken cancellationToken = default);
}

/// <summary>Cấu hình trả cho trình duyệt. Không chứa REST API key.</summary>
public sealed record WebPushClientConfig(bool Enabled, string? AppId, string? ExternalId);

public sealed record WebPushMessage(Guid NotificationId, Guid UserId, string Type, string Title, string? ActionUrl);
