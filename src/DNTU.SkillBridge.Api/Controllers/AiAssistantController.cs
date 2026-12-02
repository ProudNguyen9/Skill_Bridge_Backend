using System.Text.Json;
using System.Text.RegularExpressions;
using Asp.Versioning;
using DNTU.SkillBridge.Application.AiAssistant;
using DNTU.SkillBridge.Application.AiAssistant.Services;
using DNTU.SkillBridge.Application.Common;
using DNTU.SkillBridge.Application.Common.Security;
using DNTU.SkillBridge.Application.Files;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DNTU.SkillBridge.Api.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v1/ai-assistant")]
[Produces("application/json")]
public sealed class AiAssistantController(
    IAiOrchestratorService orchestrator,
    ICurrentUser currentUser,
    IFileStorage fileStorage,
    IWebHostEnvironment environment) : ControllerBase
{
    private static readonly JsonSerializerOptions SseJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    [HttpGet("bootstrap")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<AiBootstrapResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AiBootstrapResponse>>> Bootstrap(CancellationToken cancellationToken)
    {
        var data = await orchestrator.GetBootstrapAsync(currentUser, cancellationToken);
        return Ok(new ApiResponse<AiBootstrapResponse>(data));
    }

    [HttpGet("preferences")]
    [Authorize]
    [ProducesResponseType(typeof(ApiResponse<UserAiPreferenceResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<UserAiPreferenceResponse>>> GetPreferences(CancellationToken cancellationToken)
    {
        var prefs = await orchestrator.GetPreferencesAsync(currentUser.UserId!.Value, cancellationToken);
        return Ok(new ApiResponse<UserAiPreferenceResponse>(prefs));
    }

    [HttpPut("preferences")]
    [Authorize]
    [ProducesResponseType(typeof(ApiResponse<UserAiPreferenceResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<UserAiPreferenceResponse>>> UpdatePreferences(
        [FromBody] UpdateUserAiPreferenceRequest request,
        CancellationToken cancellationToken)
    {
        var prefs = await orchestrator.UpdatePreferencesAsync(currentUser.UserId!.Value, request, cancellationToken);
        return Ok(new ApiResponse<UserAiPreferenceResponse>(prefs));
    }

    [HttpGet("sessions")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyCollection<AiChatSessionSummaryResponse>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyCollection<AiChatSessionSummaryResponse>>>> ListSessions(CancellationToken cancellationToken)
    {
        var guestId = ResolveGuestSessionId();
        var list = await orchestrator.ListSessionsAsync(currentUser, guestId, cancellationToken);
        return Ok(new ApiResponse<IReadOnlyCollection<AiChatSessionSummaryResponse>>(list));
    }

    [HttpPost("sessions")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<AiChatSessionSummaryResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AiChatSessionSummaryResponse>>> CreateSession(
        [FromBody] CreateAiSessionRequest? request,
        CancellationToken cancellationToken)
    {
        var guestId = ResolveGuestSessionId();
        var created = await orchestrator.CreateSessionAsync(currentUser, guestId, request ?? new CreateAiSessionRequest(null, null, null, null), cancellationToken);
        return Ok(new ApiResponse<AiChatSessionSummaryResponse>(created));
    }

    [HttpGet("sessions/{sessionId:guid}")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<AiChatSessionDetailResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AiChatSessionDetailResponse>>> GetSessionDetail(Guid sessionId, CancellationToken cancellationToken)
    {
        var detail = await orchestrator.GetSessionDetailAsync(currentUser, ResolveGuestSessionId(), sessionId, cancellationToken);
        return detail is null ? NotFound() : Ok(new ApiResponse<AiChatSessionDetailResponse>(detail));
    }

    [HttpPatch("sessions/{sessionId:guid}")]
    [AllowAnonymous]
    public async Task<IActionResult> RenameSession(Guid sessionId, [FromBody] RenameAiSessionRequest request, CancellationToken cancellationToken)
    {
        var ok = await orchestrator.RenameSessionAsync(currentUser, ResolveGuestSessionId(), sessionId, request.Title, cancellationToken);
        return ok ? NoContent() : NotFound();
    }

    [HttpDelete("sessions/{sessionId:guid}")]
    [AllowAnonymous]
    public async Task<IActionResult> DeleteSession(Guid sessionId, CancellationToken cancellationToken)
    {
        var ok = await orchestrator.DeleteSessionAsync(currentUser, ResolveGuestSessionId(), sessionId, cancellationToken);
        return ok ? NoContent() : NotFound();
    }

    [HttpPost("import-guest-session")]
    [Authorize]
    [ProducesResponseType(typeof(ApiResponse<int>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<int>>> ImportGuestSession(
        [FromBody] ImportGuestSessionRequest request,
        CancellationToken cancellationToken)
    {
        var count = await orchestrator.ImportGuestSessionsAsync(currentUser.UserId!.Value, request.GuestSessionId, cancellationToken);
        return Ok(new ApiResponse<int>(count));
    }

    [HttpPost("messages/{messageId:guid}/feedback")]
    [AllowAnonymous]
    public async Task<IActionResult> SetFeedback(Guid messageId, [FromBody] MessageFeedbackRequest request, CancellationToken cancellationToken)
    {
        var ok = await orchestrator.SetMessageFeedbackAsync(currentUser, ResolveGuestSessionId(), messageId, request.Rating, cancellationToken);
        return ok ? NoContent() : NotFound();
    }

    [HttpPost("chat/stream")]
    [Authorize]
    [EnableRateLimiting("chat-send")]
    public Task StreamChat([FromBody] AiChatStreamRequest request, CancellationToken cancellationToken) =>
        WriteSseStreamAsync(request, null, cancellationToken);

    [HttpPost("guest/chat/stream")]
    [AllowAnonymous]
    [EnableRateLimiting("ai-guest")]
    public Task StreamGuestChat([FromBody] AiChatStreamRequest request, CancellationToken cancellationToken) =>
        WriteSseStreamAsync(request, ResolveGuestSessionId(), cancellationToken);

    [HttpPost("inline-assist")]
    [Authorize]
    [EnableRateLimiting("chat-send")]
    [ProducesResponseType(typeof(ApiResponse<AiInlineAssistResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AiInlineAssistResponse>>> InlineAssist(
        [FromBody] AiInlineAssistRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await orchestrator.RunInlineAssistAsync(currentUser, request, cancellationToken);
            return Ok(new ApiResponse<AiInlineAssistResponse>(result));
        }
        catch (InvalidOperationException ex)
        {
            return Problem(title: "AI_INLINE_UNAVAILABLE", detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    [HttpPost("actions/{pendingActionId:guid}/confirm")]
    [Authorize]
    [ProducesResponseType(typeof(ApiResponse<ConfirmAiActionResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ConfirmAiActionResponse>>> ConfirmAction(Guid pendingActionId, CancellationToken cancellationToken)
    {
        var result = await orchestrator.ConfirmPendingActionAsync(currentUser, pendingActionId, cancellationToken);
        return result is null ? NotFound() : Ok(new ApiResponse<ConfirmAiActionResponse>(result));
    }

    [HttpPost("actions/{pendingActionId:guid}/cancel")]
    [Authorize]
    public async Task<IActionResult> CancelAction(Guid pendingActionId, CancellationToken cancellationToken)
    {
        var ok = await orchestrator.CancelPendingActionAsync(currentUser, pendingActionId, cancellationToken);
        return ok ? NoContent() : NotFound();
    }

    [HttpPost("attachments")]
    [AllowAnonymous]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(8 * 1024 * 1024)]
    [ProducesResponseType(typeof(ApiResponse<AiChatAttachmentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ApiResponse<AiChatAttachmentDto>>> UploadAttachment(
        IFormFile? file,
        CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0)
        {
            return BadRequest(new { message = "Vui lòng chọn một hình ảnh hợp lệ để tải lên." });
        }

        if (file.Length > 6 * 1024 * 1024)
        {
            return BadRequest(new { message = "Hình ảnh vượt quá giới hạn tối đa 6 MB." });
        }

        await using var rawStream = file.OpenReadStream();
        using var ms = new MemoryStream((int)Math.Min(file.Length, 6 * 1024 * 1024));
        await rawStream.CopyToAsync(ms, cancellationToken);
        var bytes = ms.ToArray();

        if (!TryDetectImageFormat(bytes, out var ext, out var contentType))
        {
            return BadRequest(new { message = "Chỉ hỗ trợ định dạng ảnh hợp lệ PNG, JPG, WEBP hoặc GIF." });
        }

        var safeName = Regex.Replace(Path.GetFileName(file.FileName ?? $"image{ext}"), @"[^a-zA-Z0-9_\-\.]", "_");
        if (safeName.Length > 100) safeName = safeName[^100..];
        var storageKey = $"ai-attachments/{DateTime.UtcNow:yyyyMM}/{Guid.NewGuid():N}{ext}";

        ms.Position = 0;
        await fileStorage.DirectUploadAsync(storageKey, ms, contentType, cancellationToken);

        var url = $"/api/v1/ai-assistant/attachments/view?key={Uri.EscapeDataString(storageKey)}";
        return Ok(new ApiResponse<AiChatAttachmentDto>(new AiChatAttachmentDto(url, storageKey, safeName, contentType, bytes.Length)));
    }

    [HttpGet("attachments/view")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ViewAttachment([FromQuery] string? key, CancellationToken cancellationToken)
    {
        if (!TryNormalizeAttachmentKey(key, out var cleanKey))
        {
            return BadRequest(new { message = "Mã tệp đính kèm không hợp lệ." });
        }

        var candidates = new[]
        {
            Path.Combine(environment.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot"), "uploads", cleanKey),
            Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "uploads", cleanKey),
            Path.Combine(AppContext.BaseDirectory, "wwwroot", "uploads", cleanKey),
        };

        foreach (var path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (System.IO.File.Exists(path))
            {
                var contentType = Path.GetExtension(path).ToLowerInvariant() switch
                {
                    ".png" => "image/png",
                    ".jpg" or ".jpeg" => "image/jpeg",
                    ".webp" => "image/webp",
                    ".gif" => "image/gif",
                    _ => "application/octet-stream",
                };
                Response.Headers.CacheControl = "public, max-age=31536000, immutable";
                return PhysicalFile(Path.GetFullPath(path), contentType, enableRangeProcessing: true);
            }
        }

        try
        {
            var downloadUri = await fileStorage.CreateDownloadUrlAsync(cleanKey, TimeSpan.FromMinutes(15), cancellationToken);
            if (downloadUri.IsAbsoluteUri && !downloadUri.Host.Equals(Request.Host.Host, StringComparison.OrdinalIgnoreCase))
            {
                return Redirect(downloadUri.ToString());
            }
        }
        catch
        {
            // Fall through to NotFound
        }

        return NotFound();
    }

    [HttpGet("nudges")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<AiProactiveNudgeResponse?>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AiProactiveNudgeResponse?>>> GetProactiveNudge(
        [FromQuery] string? route,
        CancellationToken cancellationToken)
    {
        var nudge = await orchestrator.GetProactiveNudgeAsync(currentUser, route, cancellationToken);
        return Ok(new ApiResponse<AiProactiveNudgeResponse?>(nudge));
    }

    private async Task WriteSseStreamAsync(AiChatStreamRequest request, string? guestSessionId, CancellationToken cancellationToken)
    {
        Response.StatusCode = StatusCodes.Status200OK;
        Response.ContentType = "text/event-stream; charset=utf-8";
        Response.Headers.CacheControl = "no-cache, no-store";
        Response.Headers.Connection = "keep-alive";
        Response.Headers["X-Accel-Buffering"] = "no";

        await foreach (var ev in orchestrator.StreamChatAsync(currentUser, guestSessionId, request, cancellationToken))
        {
            var json = JsonSerializer.Serialize(ev.Data, SseJsonOptions);
            await Response.WriteAsync($"event: {ev.EventType}\ndata: {json}\n\n", cancellationToken);
            await Response.Body.FlushAsync(cancellationToken);
        }
    }

    private string? ResolveGuestSessionId()
    {
        if (currentUser.IsAuthenticated) return null;
        var header = Request.Headers["X-Ai-Guest-Session"].FirstOrDefault();
        return string.IsNullOrWhiteSpace(header) ? HttpContext.Connection.RemoteIpAddress?.ToString() ?? "guest-default" : header.Trim();
    }

    private static bool TryNormalizeAttachmentKey(string? rawKey, out string normalizedKey)
    {
        normalizedKey = string.Empty;
        if (string.IsNullOrWhiteSpace(rawKey) || rawKey.Length > 260) return false;
        var clean = rawKey.Trim().TrimStart('/').Replace('\\', '/');
        if (clean.StartsWith("uploads/", StringComparison.OrdinalIgnoreCase))
        {
            clean = clean["uploads/".Length..];
        }
        if (!clean.StartsWith("ai-attachments/", StringComparison.OrdinalIgnoreCase)) return false;
        if (clean.Contains("..", StringComparison.Ordinal) || clean.Contains(':', StringComparison.Ordinal)) return false;
        if (!Regex.IsMatch(clean, @"^ai-attachments/[a-zA-Z0-9_\-/\.]+$")) return false;
        normalizedKey = clean;
        return true;
    }

    private static bool TryDetectImageFormat(ReadOnlySpan<byte> bytes, out string extension, out string contentType)
    {
        if (bytes.Length >= 8 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
            bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
        {
            extension = ".png";
            contentType = "image/png";
            return true;
        }

        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            extension = ".jpg";
            contentType = "image/jpeg";
            return true;
        }

        if (bytes.Length >= 12 &&
            bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46 &&
            bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50)
        {
            extension = ".webp";
            contentType = "image/webp";
            return true;
        }

        if (bytes.Length >= 6 &&
            bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x38 &&
            (bytes[4] == 0x37 || bytes[4] == 0x39) && bytes[5] == 0x61)
        {
            extension = ".gif";
            contentType = "image/gif";
            return true;
        }

        extension = string.Empty;
        contentType = string.Empty;
        return false;
    }
}
