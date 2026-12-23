using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.RegularExpressions;
using Asp.Versioning;
using DNTU.SkillBridge.Application.AiAssistant;
using DNTU.SkillBridge.Application.AiAssistant.Abstractions;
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
    IWebHostEnvironment environment,
    ISignedMediaUrlService signedMediaUrlService,
    ILlmGateway llmGateway,
    ILogger<AiAssistantController>? logger = null) : ControllerBase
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
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<ApiResponse<UserAiPreferenceResponse>>> UpdatePreferences(
        [FromBody] UpdateUserAiPreferenceRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var prefs = await orchestrator.UpdatePreferencesAsync(currentUser.UserId!.Value, request, cancellationToken);
            return Ok(new ApiResponse<UserAiPreferenceResponse>(prefs));
        }
        catch (UnauthorizedAccessException)
        {
            return Unauthorized();
        }
        catch (InvalidOperationException ex)
        {
            return Problem(title: "AI_PREFERENCES_INVALID", detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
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
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ApiResponse<int>>> ImportGuestSession(
        [FromBody] ImportGuestSessionRequest request,
        CancellationToken cancellationToken)
    {
        if (!IsValidImportableGuestSessionId(request?.GuestSessionId))
        {
            return BadRequest(new { message = "Mã phiên khách không hợp lệ." });
        }

        var count = await orchestrator.ImportGuestSessionsAsync(currentUser.UserId!.Value, request!.GuestSessionId.Trim(), cancellationToken);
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

    [HttpGet("runs/{runId:guid}")]
    [Authorize]
    [ProducesResponseType(typeof(ApiResponse<AiAgentRunStatusResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AiAgentRunStatusResponse>>> GetRunStatus(Guid runId, CancellationToken cancellationToken)
    {
        var runStatus = await orchestrator.GetRunStatusAsync(currentUser, runId, cancellationToken);
        return runStatus is null ? NotFound() : Ok(new ApiResponse<AiAgentRunStatusResponse>(runStatus));
    }

    [HttpPost("runs/{runId:guid}/continue")]
    [Authorize]
    [EnableRateLimiting("ai-agent-step")]
    public async Task<IActionResult> ContinueRun(
        Guid runId,
        [FromBody] AiRunContinueRequest request,
        CancellationToken cancellationToken)
    {
        var outcome = await orchestrator.PrepareContinueRunAsync(currentUser, runId, request, cancellationToken);
        switch (outcome.Status)
        {
            case AiAgentRunPrepareStatus.NotFound:
                return NotFound(new ProblemDetails { Status = StatusCodes.Status404NotFound, Title = "AI_RUN_NOT_FOUND", Detail = outcome.ErrorMessage });
            case AiAgentRunPrepareStatus.Forbidden:
                return Forbid();
            case AiAgentRunPrepareStatus.Conflict:
                return Conflict(new ProblemDetails { Status = StatusCodes.Status409Conflict, Title = "AI_RUN_CONFLICT", Detail = outcome.ErrorMessage });
            case AiAgentRunPrepareStatus.Gone:
                return StatusCode(StatusCodes.Status410Gone, new ProblemDetails { Status = StatusCodes.Status410Gone, Title = "AI_RUN_EXPIRED", Detail = outcome.ErrorMessage });
            case AiAgentRunPrepareStatus.BadRequest:
                return BadRequest(new ProblemDetails { Status = StatusCodes.Status400BadRequest, Title = "AI_RUN_BAD_REQUEST", Detail = outcome.ErrorMessage });
        }

        await WritePreparedRunSseAsync(runId, request.ClientSurfaces, cancellationToken);
        return new EmptyResult();
    }

    [HttpPost("runs/{runId:guid}/cancel")]
    [Authorize]
    public async Task<IActionResult> CancelRun(Guid runId, CancellationToken cancellationToken)
    {
        var ok = await orchestrator.CancelRunAsync(currentUser, runId, cancellationToken);
        return ok ? NoContent() : NotFound();
    }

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
    [EnableRateLimiting("ai-attachment")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(8 * 1024 * 1024)]
    [ProducesResponseType(typeof(ApiResponse<AiChatAttachmentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<ApiResponse<AiChatAttachmentDto>>> UploadAttachment(
        IFormFile? file,
        CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated && !await orchestrator.CanGuestUploadAttachmentAsync(cancellationToken))
        {
            return Unauthorized();
        }

        if (file is null || file.Length == 0)
        {
            return BadRequest(new { message = "Vui lòng chọn một tệp ảnh hoặc PDF hợp lệ để tải lên." });
        }

        if (file.Length > 8 * 1024 * 1024)
        {
            return BadRequest(new { message = "Tệp đính kèm vượt quá giới hạn tối đa 8 MB." });
        }

        await using var rawStream = file.OpenReadStream();
        using var ms = new MemoryStream((int)Math.Min(file.Length, 8 * 1024 * 1024));
        await rawStream.CopyToAsync(ms, cancellationToken);
        var bytes = ms.ToArray();

        if (!TryDetectAttachmentFormat(bytes, out var ext, out var contentType))
        {
            return BadRequest(new { message = "Chỉ hỗ trợ định dạng ảnh PNG, JPG, WEBP, GIF hoặc tài liệu PDF hợp lệ." });
        }

        var safeName = Regex.Replace(Path.GetFileName(file.FileName ?? $"attachment{ext}"), @"[^a-zA-Z0-9_\-\.]", "_");
        if (safeName.Length > 100) safeName = safeName[^100..];
        var storageKey = $"ai-attachments/{DateTime.UtcNow:yyyyMM}/{Guid.NewGuid():N}{ext}";

        ms.Position = 0;
        await fileStorage.DirectUploadAsync(storageKey, ms, contentType, cancellationToken);

        var url = signedMediaUrlService.CreateSignedViewUrl(
            "/api/v1/ai-assistant/attachments/view",
            SignedMediaUrlHelper.PurposeAiView,
            storageKey,
            TimeSpan.FromHours(24));
        return Ok(new ApiResponse<AiChatAttachmentDto>(new AiChatAttachmentDto(url, storageKey, safeName, contentType, bytes.Length)));
    }

    private static readonly HashSet<string> AllowedVoiceAudioMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "audio/mp4",
        "audio/m4a",
        "audio/x-m4a",
        "audio/mpeg",
        "audio/mp3",
        "audio/webm",
        "audio/wav",
        "audio/x-wav",
        "audio/ogg",
        "audio/aac"
    };

    [HttpPost("transcribe")]
    [AllowAnonymous]
    [EnableRateLimiting("ai-attachment")]
    [RequestSizeLimit(8 * 1024 * 1024)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<ApiResponse<object>>> TranscribeAudio(
        [FromBody] TranscribeAudioRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.AudioBase64))
        {
            return BadRequest(new { message = "Dữ liệu âm thanh không được để trống." });
        }

        var mimeType = string.IsNullOrWhiteSpace(request.MimeType) ? "audio/mp4" : request.MimeType.Trim().Split(';')[0].Trim();
        if (!AllowedVoiceAudioMimeTypes.Contains(mimeType))
        {
            return BadRequest(new { message = "Định dạng âm thanh không được hỗ trợ." });
        }

        byte[] audioBytes;
        try
        {
            var rawBase64 = request.AudioBase64.Contains(',', StringComparison.Ordinal)
                ? request.AudioBase64[(request.AudioBase64.IndexOf(',') + 1)..]
                : request.AudioBase64;
            audioBytes = Convert.FromBase64String(rawBase64);
        }
        catch (FormatException)
        {
            return BadRequest(new { message = "Dữ liệu âm thanh base64 không hợp lệ." });
        }

        if (audioBytes.Length == 0 || audioBytes.Length > 5 * 1024 * 1024)
        {
            return BadRequest(new { message = "Đoạn ghi âm phải có dung lượng tối đa 5 MB." });
        }

        var language = string.IsNullOrWhiteSpace(request.Language) ? "vi" : request.Language.Trim();
        var transcript = await llmGateway.TranscribeAudioAsync(audioBytes, mimeType, language, cancellationToken);
        if (transcript is null)
        {
            return Problem(
                title: "AI_VOICE_NOT_CONFIGURED",
                detail: "Chưa cấu hình API Key AI hỗ trợ nhận diện giọng nói (Gemini / Groq / OpenAI).",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        return Ok(new ApiResponse<object>(new { transcript }));
    }

    public sealed record TranscribeAudioRequest(
        [Required] string AudioBase64,
        string? MimeType = null,
        string? Language = null);

    [HttpGet("attachments/view")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ViewAttachment(
        [FromQuery] string? key,
        [FromQuery] string? sig = null,
        [FromQuery] long? exp = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryNormalizeAttachmentKey(key, out var cleanKey))
        {
            return BadRequest(new { message = "Mã tệp đính kèm không hợp lệ." });
        }

        var isAdmin = HttpContext.User.Identity?.IsAuthenticated == true &&
                      (HttpContext.User.IsInRole("ADMIN") || HttpContext.User.IsInRole("SUPER_ADMIN"));
        if (!isAdmin && !signedMediaUrlService.Verify(SignedMediaUrlHelper.PurposeAiView, cleanKey, sig, exp))
        {
            return HttpContext.User.Identity?.IsAuthenticated == true ? Forbid() : Unauthorized();
        }

        var uploadRoots = new[]
        {
            Path.Combine(environment.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot"), "uploads"),
            Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "uploads"),
            Path.Combine(AppContext.BaseDirectory, "wwwroot", "uploads"),
        };

        var relativeOsPath = cleanKey.Replace('/', Path.DirectorySeparatorChar);
        foreach (var root in uploadRoots.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var rootWithSep = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
            var path = Path.GetFullPath(Path.Combine(root, relativeOsPath));
            if (!path.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            {
                return BadRequest(new { message = "Mã tệp đính kèm không hợp lệ." });
            }

            if (System.IO.File.Exists(path))
            {
                var contentType = Path.GetExtension(path).ToLowerInvariant() switch
                {
                    ".png" => "image/png",
                    ".jpg" or ".jpeg" => "image/jpeg",
                    ".webp" => "image/webp",
                    ".gif" => "image/gif",
                    ".pdf" => "application/pdf",
                    _ => "application/octet-stream",
                };
                Response.Headers.CacheControl = "private, max-age=3600";
                Response.Headers["X-Content-Type-Options"] = "nosniff";
                return PhysicalFile(path, contentType, enableRangeProcessing: true);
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
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Failed to create fallback download URL for AI attachment key {StorageKey}.", cleanKey);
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

    private async Task WritePreparedRunSseAsync(Guid runId, IReadOnlyCollection<string>? surfaces, CancellationToken cancellationToken)
    {
        Response.StatusCode = StatusCodes.Status200OK;
        Response.ContentType = "text/event-stream; charset=utf-8";
        Response.Headers.CacheControl = "no-cache, no-store";
        Response.Headers.Connection = "keep-alive";
        Response.Headers["X-Accel-Buffering"] = "no";

        await foreach (var ev in orchestrator.StreamPreparedRunAsync(runId, currentUser, cancellationToken, surfaces))
        {
            var json = JsonSerializer.Serialize(ev.Data, SseJsonOptions);
            await Response.WriteAsync($"event: {ev.EventType}\ndata: {json}\n\n", cancellationToken);
            await Response.Body.FlushAsync(cancellationToken);
        }
    }

    private string? ResolveGuestSessionId()
    {
        if (currentUser.IsAuthenticated) return null;
        var header = Request.Headers["X-Ai-Guest-Session"].FirstOrDefault()?.Trim();
        if (!string.IsNullOrWhiteSpace(header)
            && !header.StartsWith("anonip_", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(header, "guest-default", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(header, "guest-ssr", StringComparison.OrdinalIgnoreCase)
            && !System.Net.IPAddress.TryParse(header, out _))
        {
            return header.Length > 120 ? header[..120] : header;
        }

        var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var anon = $"anonip_{ip}";
        return anon.Length > 120 ? anon[..120] : anon;
    }

    private static bool IsValidImportableGuestSessionId(string? guestSessionId)
    {
        if (string.IsNullOrWhiteSpace(guestSessionId)) return false;
        var trimmed = guestSessionId.Trim();
        if (trimmed.Length < 16 || trimmed.Length > 120) return false;
        if (trimmed.StartsWith("anonip_", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "guest-default", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "guest-ssr", StringComparison.OrdinalIgnoreCase)
            || System.Net.IPAddress.TryParse(trimmed, out _))
        {
            return false;
        }

        return Regex.IsMatch(trimmed, @"^guest_[a-zA-Z0-9_\-]{12,110}$");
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

    private static bool TryDetectAttachmentFormat(ReadOnlySpan<byte> bytes, out string extension, out string contentType)
    {
        if (bytes.Length >= 5 &&
            bytes[0] == 0x25 && bytes[1] == 0x50 && bytes[2] == 0x44 && bytes[3] == 0x46 && bytes[4] == 0x2D)
        {
            extension = ".pdf";
            contentType = "application/pdf";
            return true;
        }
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
