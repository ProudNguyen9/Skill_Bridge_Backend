using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Asp.Versioning;
using DNTU.SkillBridge.Application.Abstractions;
using DNTU.SkillBridge.Application.Administration;
using DNTU.SkillBridge.Application.Common;
using DNTU.SkillBridge.Application.Notifications;
using DNTU.SkillBridge.Application.Common.Security;
using DNTU.SkillBridge.Domain.Administration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DNTU.SkillBridge.Api.Controllers;

[ApiController, ApiVersion("1.0"), Route("api/v1"), Authorize, Produces("application/json")]
public sealed class NotificationsController(
    INotificationService notificationService,
    ICurrentUser currentUser,
    IAdministrationRepository administrationRepository,
    IUnitOfWork unitOfWork,
    IWebPushSender webPushSender) : ControllerBase
{
    private const string PushCategoryPrefix = "mobile.push.u.";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    [HttpGet("notifications")]
    public async Task<ActionResult<ApiResponse<IReadOnlyCollection<NotificationResponse>>>> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 30,
        [FromQuery] bool excludeChatMessages = false,
        [FromQuery] bool unreadOnly = false,
        CancellationToken ct = default) =>
        Ok(new ApiResponse<IReadOnlyCollection<NotificationResponse>>(await notificationService.ListAsync(UserId, page, pageSize, excludeChatMessages, unreadOnly, ct)));

    [HttpGet("notifications/{id:guid}")]
    public async Task<ActionResult<ApiResponse<NotificationResponse>>> Get(Guid id, CancellationToken ct)
    {
        var result = await notificationService.GetAsync(UserId, id, ct);
        return result is null ? NotFound() : Ok(new ApiResponse<NotificationResponse>(result));
    }

    [HttpGet("notifications/unread-count")]
    public async Task<ActionResult<ApiResponse<int>>> UnreadCount(
        [FromQuery] bool excludeChatMessages = false,
        CancellationToken ct = default) =>
        Ok(new ApiResponse<int>(await notificationService.UnreadCountAsync(UserId, excludeChatMessages, ct)));

    [HttpPatch("notifications/{id:guid}/read")]
    public async Task<IActionResult> MarkRead(Guid id, CancellationToken ct) =>
        await notificationService.MarkReadAsync(UserId, id, ct) ? NoContent() : NotFound();

    [HttpPost("notifications/read-all")]
    public async Task<IActionResult> MarkAllRead(
        [FromQuery] bool excludeChatMessages = false,
        CancellationToken ct = default)
    {
        await notificationService.MarkAllReadAsync(UserId, excludeChatMessages, ct);
        return NoContent();
    }
    [HttpDelete("notifications/{id:guid}")] public async Task<IActionResult> Delete(Guid id, CancellationToken ct) => await notificationService.DeleteAsync(UserId, id, ct) ? NoContent() : NotFound();
    [HttpGet("notification-preferences")] public async Task<ActionResult<ApiResponse<NotificationPreferenceResponse>>> GetPreferences(CancellationToken ct) => Ok(new ApiResponse<NotificationPreferenceResponse>(await notificationService.GetPreferencesAsync(UserId, ct)));
    [HttpPut("notification-preferences")] public async Task<ActionResult<ApiResponse<NotificationPreferenceResponse>>> UpdatePreferences(UpdateNotificationPreferenceRequest request, CancellationToken ct) => Ok(new ApiResponse<NotificationPreferenceResponse>(await notificationService.UpdatePreferencesAsync(UserId, request, ct)));

    /// <summary>Cấu hình để trình duyệt đăng ký nhận thông báo đẩy qua OneSignal.</summary>
    [HttpGet("notifications/web-push")]
    public ActionResult<ApiResponse<WebPushClientConfig>> WebPushConfig() =>
        Ok(new ApiResponse<WebPushClientConfig>(webPushSender.GetClientConfig(UserId)));

    [HttpPost("notifications/push-tokens")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RegisterPushToken([FromBody] RegisterPushTokenRequest request, CancellationToken ct)
    {
        var token = request.Token?.Trim() ?? string.Empty;
        if (token.Length > 256 ||
            (!token.StartsWith("ExponentPushToken[", StringComparison.Ordinal) &&
             !token.StartsWith("ExpoPushToken[", StringComparison.Ordinal)) ||
            !token.EndsWith("]", StringComparison.Ordinal))
        {
            return BadRequest(new { message = "Invalid Expo push token format." });
        }

        var platform = string.IsNullOrWhiteSpace(request.Platform) ? "unknown" : request.Platform.Trim().ToLowerInvariant();
        if (platform.Length > 32) platform = platform[..32];

        var category = PushCategoryPrefix + UserId.ToString("N");
        var setting = await administrationRepository.FindPolicyForUpdateAsync(category, ct);
        var tokens = ParseTokens(setting?.SettingsJson);
        tokens.RemoveAll(item => string.Equals(item.Token, token, StringComparison.Ordinal));
        tokens.Insert(0, new MobilePushTokenEntry(token, platform, DateTimeOffset.UtcNow));
        if (tokens.Count > 10)
        {
            tokens.RemoveRange(10, tokens.Count - 10);
        }

        var json = JsonSerializer.Serialize(tokens, JsonOptions);
        if (setting is null)
        {
            administrationRepository.AddPolicy(new AdminPolicySetting(category, json));
        }
        else
        {
            setting.Update(json);
        }

        await unitOfWork.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpDelete("notifications/push-tokens")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> UnregisterPushToken([FromQuery] string? token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token)) return NoContent();
        var trimmed = token.Trim();
        var category = PushCategoryPrefix + UserId.ToString("N");
        var setting = await administrationRepository.FindPolicyForUpdateAsync(category, ct);
        if (setting is null) return NoContent();

        var tokens = ParseTokens(setting.SettingsJson);
        var removed = tokens.RemoveAll(item => string.Equals(item.Token, trimmed, StringComparison.Ordinal));
        if (removed > 0)
        {
            setting.Update(JsonSerializer.Serialize(tokens, JsonOptions));
            await unitOfWork.SaveChangesAsync(ct);
        }

        return NoContent();
    }

    private static List<MobilePushTokenEntry> ParseTokens(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<MobilePushTokenEntry>>(json, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private Guid UserId => currentUser.UserId!.Value;

    public sealed record RegisterPushTokenRequest([Required, StringLength(256)] string Token, [StringLength(32)] string? Platform);
    public sealed record MobilePushTokenEntry(string Token, string Platform, DateTimeOffset UpdatedAt);
}
