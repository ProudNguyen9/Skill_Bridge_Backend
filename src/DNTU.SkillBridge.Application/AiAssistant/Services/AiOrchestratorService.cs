using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using DNTU.SkillBridge.Application.Abstractions;
using DNTU.SkillBridge.Application.Administration;
using DNTU.SkillBridge.Application.AiAssistant.Abstractions;
using DNTU.SkillBridge.Application.AiAssistant.Tools;
using DNTU.SkillBridge.Application.Chat;
using DNTU.SkillBridge.Application.Common;
using DNTU.SkillBridge.Application.Common.Security;
using DNTU.SkillBridge.Application.Notifications;
using DNTU.SkillBridge.Application.Projects;
using DNTU.SkillBridge.Application.Workspaces;
using DNTU.SkillBridge.Domain.Administration;
using DNTU.SkillBridge.Domain.AiAssistant;
using DNTU.SkillBridge.Domain.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DNTU.SkillBridge.Application.AiAssistant.Services;

public sealed record AiStreamEvent(string EventType, object Data);

public enum AiAgentRunPrepareStatus
{
    Ready = 1,
    NotFound = 2,
    BadRequest = 3,
    Conflict = 4,
    Gone = 5,
    Forbidden = 6,
}

public sealed record AiAgentRunPrepareOutcome(
    AiAgentRunPrepareStatus Status,
    string? ErrorMessage = null,
    AiAgentRun? Run = null);

public interface IAiOrchestratorService
{
    Task<AiBootstrapResponse> GetBootstrapAsync(ICurrentUser currentUser, CancellationToken cancellationToken);
    Task<bool> CanGuestUploadAttachmentAsync(CancellationToken cancellationToken);
    Task<UserAiPreferenceResponse> GetPreferencesAsync(Guid userId, CancellationToken cancellationToken);
    Task<UserAiPreferenceResponse> UpdatePreferencesAsync(Guid userId, UpdateUserAiPreferenceRequest request, CancellationToken cancellationToken);

    Task<IReadOnlyCollection<AiChatSessionSummaryResponse>> ListSessionsAsync(ICurrentUser currentUser, string? guestSessionId, CancellationToken cancellationToken);
    Task<AiChatSessionDetailResponse?> GetSessionDetailAsync(ICurrentUser currentUser, string? guestSessionId, Guid sessionId, CancellationToken cancellationToken);
    Task<AiChatSessionSummaryResponse> CreateSessionAsync(ICurrentUser currentUser, string? guestSessionId, CreateAiSessionRequest request, CancellationToken cancellationToken);
    Task<bool> RenameSessionAsync(ICurrentUser currentUser, string? guestSessionId, Guid sessionId, string title, CancellationToken cancellationToken);
    Task<bool> DeleteSessionAsync(ICurrentUser currentUser, string? guestSessionId, Guid sessionId, CancellationToken cancellationToken);
    Task<int> ImportGuestSessionsAsync(Guid userId, string guestSessionId, CancellationToken cancellationToken);
    Task<bool> SetMessageFeedbackAsync(ICurrentUser currentUser, string? guestSessionId, Guid messageId, int? rating, CancellationToken cancellationToken);

    IAsyncEnumerable<AiStreamEvent> StreamChatAsync(
        ICurrentUser currentUser,
        string? guestSessionId,
        AiChatStreamRequest request,
        CancellationToken cancellationToken);

    Task<AiAgentRunPrepareOutcome> PrepareContinueRunAsync(
        ICurrentUser currentUser,
        Guid runId,
        AiRunContinueRequest request,
        CancellationToken cancellationToken);

    IAsyncEnumerable<AiStreamEvent> StreamPreparedRunAsync(
        Guid runId,
        ICurrentUser currentUser,
        CancellationToken cancellationToken,
        IReadOnlyCollection<string>? surfaces = null);

    Task<AiAgentRunStatusResponse?> GetRunStatusAsync(
        ICurrentUser currentUser,
        Guid runId,
        CancellationToken cancellationToken);

    Task<bool> CancelRunAsync(
        ICurrentUser currentUser,
        Guid runId,
        CancellationToken cancellationToken);

    Task<AiInlineAssistResponse> RunInlineAssistAsync(
        ICurrentUser currentUser,
        AiInlineAssistRequest request,
        CancellationToken cancellationToken);

    Task<ConfirmAiActionResponse?> ConfirmPendingActionAsync(ICurrentUser currentUser, Guid pendingActionId, CancellationToken cancellationToken);
    Task<bool> CancelPendingActionAsync(ICurrentUser currentUser, Guid pendingActionId, CancellationToken cancellationToken);
    Task<AiProactiveNudgeResponse?> GetProactiveNudgeAsync(ICurrentUser currentUser, string? route, CancellationToken cancellationToken);
}

public sealed class AiOrchestratorService(
    IAiAssistantRepository aiRepository,
    IAdministrationRepository administrationRepository,
    ILlmGateway llmGateway,
    AiDomainGuardrailService guardrailService,
    IEnumerable<IAiTool> tools,
    IUnitOfWork unitOfWork,
    IDashboardService dashboardService,
    INotificationService notificationService,
    IProjectSearchService projectSearchService,
    IChatService chatService,
    IConfiguration configuration,
    IAiAttachmentReader? attachmentReader = null,
    ISignedMediaUrlService? signedMediaUrlService = null,
    ILogger<AiOrchestratorService>? logger = null) : IAiOrchestratorService
{
    private static readonly JsonSerializerOptions CamelJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly IReadOnlyList<IAiTool> _tools = tools.ToList();

    public async Task<AiBootstrapResponse> GetBootstrapAsync(ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        var config = await aiRepository.GetSystemConfigAsync(cancellationToken) ?? AiSystemConfig.CreateDefault();
        var models = await aiRepository.ListModelProfilesAsync(enabledOnly: true, cancellationToken);
        var activeKeys = await aiRepository.ListApiKeysAsync(activeOnly: true, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var hasAnyKey = models.Any(m => HasProviderKey(m.Provider, activeKeys, now));
        var prefs = currentUser.IsAuthenticated && currentUser.UserId.HasValue
            ? await aiRepository.GetUserPreferenceAsync(currentUser.UserId.Value, cancellationToken)
            : null;

        var actorRole = ResolveActorRole(currentUser);
        var selectable = models
            .Where(m => m.IsUserSelectable && (!hasAnyKey || HasProviderKey(m.Provider, activeKeys, now)))
            .Select(m => new AiSelectableModelResponse(
                m.Id,
                m.Provider.ToString(),
                m.ModelId,
                m.DisplayName,
                m.Description,
                m.BadgeLabel,
                m.RecommendedTier.ToString(),
                m.SupportsToolCalling,
                m.SupportsVision))
            .ToList();

        return new AiBootstrapResponse(
            config.IsEnabled,
            config.AllowGuestAccess,
            config.AllowUserModelSwitch,
            config.EnableUiActionExecution,
            config.ProactiveNudgesEnabled,
            config.NudgeCooldownMinutes,
            actorRole,
            config.DefaultFastModelProfileId,
            config.DefaultDeepModelProfileId,
            selectable,
            MapPrefs(prefs),
            hasAnyKey,
            config.EnableAgentUiControl && currentUser.IsAuthenticated,
            config.MaxAgentSteps,
            config.AgentRunTokenBudget);
    }

    public async Task<bool> CanGuestUploadAttachmentAsync(CancellationToken cancellationToken)
    {
        var config = await aiRepository.GetSystemConfigAsync(cancellationToken) ?? AiSystemConfig.CreateDefault();
        return config.IsEnabled && config.AllowGuestAccess;
    }

    public async Task<UserAiPreferenceResponse> GetPreferencesAsync(Guid userId, CancellationToken cancellationToken)
    {
        var pref = await aiRepository.GetUserPreferenceAsync(userId, cancellationToken);
        return MapPrefs(pref);
    }

    public async Task<UserAiPreferenceResponse> UpdatePreferencesAsync(Guid userId, UpdateUserAiPreferenceRequest request, CancellationToken cancellationToken)
    {
        var pref = await aiRepository.GetOrCreateUserPreferenceAsync(userId, cancellationToken);
        var config = await aiRepository.GetOrCreateSystemConfigAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(request.CustomInstructions))
        {
            var check = guardrailService.ValidateInput(request.CustomInstructions, config, pref);
            if (!check.IsAllowed)
            {
                throw new InvalidOperationException(check.BlockMessage ?? "Ghi chú riêng chứa nội dung không hợp lệ.");
            }
        }

        Enum.TryParse<AiPersonaStyle>(request.PersonaStyle, true, out var persona);
        if (!Enum.IsDefined(persona)) persona = AiPersonaStyle.FRIENDLY;

        Enum.TryParse<AiAvatarSkin>(request.AvatarSkin, true, out var skin);
        if (!Enum.IsDefined(skin)) skin = AiAvatarSkin.CLASSIC_OWL;

        Enum.TryParse<AiProactiveFrequency>(request.ProactiveFrequency, true, out var freq);
        if (!Enum.IsDefined(freq)) freq = AiProactiveFrequency.BALANCED;

        Enum.TryParse<AiResponseLength>(request.ResponseLength, true, out var responseLength);
        if (!Enum.IsDefined(responseLength)) responseLength = AiResponseLength.BALANCED;

        pref.Update(
            request.AssistantName,
            request.UserHonorific,
            persona,
            skin,
            request.PreferredModelProfileId,
            request.DockSide,
            request.BubbleScale,
            freq,
            request.EnableActionCursorAnimation,
            request.EnableSelectionPopover,
            request.EnableVoiceAutoSpeak,
            request.VoiceSpeechRate,
            request.PreferredLanguage,
            responseLength,
            request.CustomInstructions);

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return MapPrefs(pref);
    }

    public async Task<IReadOnlyCollection<AiChatSessionSummaryResponse>> ListSessionsAsync(ICurrentUser currentUser, string? guestSessionId, CancellationToken cancellationToken)
    {
        var sessions = currentUser.IsAuthenticated && currentUser.UserId.HasValue
            ? await aiRepository.ListUserSessionsAsync(currentUser.UserId.Value, 30, cancellationToken)
            : !string.IsNullOrWhiteSpace(guestSessionId)
                ? await aiRepository.ListGuestSessionsAsync(guestSessionId.Trim(), 15, cancellationToken)
                : [];

        return sessions.Select(MapSession).ToList();
    }

    public async Task<AiChatSessionDetailResponse?> GetSessionDetailAsync(ICurrentUser currentUser, string? guestSessionId, Guid sessionId, CancellationToken cancellationToken)
    {
        var session = await aiRepository.GetSessionAsync(sessionId, includeMessages: true, recentMessageLimit: 100, cancellationToken);
        if (session is null || !CanAccessSession(session, currentUser, guestSessionId)) return null;

        var pending = currentUser.IsAuthenticated && currentUser.UserId.HasValue
            ? await aiRepository.ListPendingActionsForSessionAsync(sessionId, currentUser.UserId.Value, cancellationToken)
            : [];

        return new AiChatSessionDetailResponse(
            MapSession(session),
            session.Messages.Where(m => m.Role != AiMessageRole.TOOL).OrderBy(m => m.CreatedAt).Select(MapMessage).ToList(),
            pending.Select(MapPendingAction).ToList());
    }

    public async Task<AiChatSessionSummaryResponse> CreateSessionAsync(ICurrentUser currentUser, string? guestSessionId, CreateAiSessionRequest request, CancellationToken cancellationToken)
    {
        var session = new AiChatSession(
            currentUser.UserId,
            currentUser.IsAuthenticated ? null : guestSessionId,
            string.IsNullOrWhiteSpace(request.Title) ? "Cuộc trò chuyện mới" : request.Title,
            request.ScopeType ?? "GLOBAL",
            request.ScopeEntityId,
            request.ModelProfileId);

        await aiRepository.AddSessionAsync(session, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return MapSession(session);
    }

    public async Task<bool> RenameSessionAsync(ICurrentUser currentUser, string? guestSessionId, Guid sessionId, string title, CancellationToken cancellationToken)
    {
        var session = await aiRepository.GetSessionAsync(sessionId, false, cancellationToken);
        if (session is null || !CanAccessSession(session, currentUser, guestSessionId)) return false;

        session.SetTitle(title);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> DeleteSessionAsync(ICurrentUser currentUser, string? guestSessionId, Guid sessionId, CancellationToken cancellationToken)
    {
        var session = await aiRepository.GetSessionAsync(sessionId, false, cancellationToken);
        if (session is null || !CanAccessSession(session, currentUser, guestSessionId)) return false;

        session.SetArchived(true);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<int> ImportGuestSessionsAsync(Guid userId, string guestSessionId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(guestSessionId)) return 0;
        var count = await aiRepository.ImportGuestSessionsToUserAsync(guestSessionId.Trim(), userId, cancellationToken);
        if (count > 0) await unitOfWork.SaveChangesAsync(cancellationToken);
        return count;
    }

    public async Task<bool> SetMessageFeedbackAsync(ICurrentUser currentUser, string? guestSessionId, Guid messageId, int? rating, CancellationToken cancellationToken)
    {
        var msg = await aiRepository.GetMessageAsync(messageId, cancellationToken);
        if (msg is null || !CanAccessSession(msg.Session, currentUser, guestSessionId)) return false;
        msg.SetFeedback(rating);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }

    // ---------- Main Streaming Pipeline ----------

    public async IAsyncEnumerable<AiStreamEvent> StreamChatAsync(
        ICurrentUser currentUser,
        string? guestSessionId,
        AiChatStreamRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var config = await aiRepository.GetSystemConfigAsync(cancellationToken) ?? AiSystemConfig.CreateDefault();

        var actorRole = ResolveActorRole(currentUser);
        var userPrefs = currentUser.IsAuthenticated && currentUser.UserId.HasValue
            ? await aiRepository.GetUserPreferenceAsync(currentUser.UserId.Value, cancellationToken)
            : null;

        if (!config.IsEnabled)
        {
            yield return new AiStreamEvent("error", new { message = "Trợ lý AI hiện đang tạm bảo trì theo cấu hình quản trị viên." });
            yield break;
        }

        if (!currentUser.IsAuthenticated && !config.AllowGuestAccess)
        {
            yield return new AiStreamEvent("error", new { message = "Vui lòng đăng nhập tài khoản DNTU SkillBridge để sử dụng Trợ lý AI." });
            yield break;
        }

        // 1. Quota & Rate Limit Check
        var quotaMessage = await CheckQuotaAsync(config, currentUser, guestSessionId, actorRole, cancellationToken);
        if (quotaMessage is not null)
        {
            yield return new AiStreamEvent("mascot_state", new { state = "guardrail_refusal", label = "Đã chạm hạn mức hôm nay" });
            yield return new AiStreamEvent("token", new { delta = quotaMessage });
            yield return new AiStreamEvent("done", new { blocked = true });
            yield break;
        }

        // 2. Resolve or Create Session
        AiChatSession session;
        if (request.SessionId.HasValue)
        {
            var existing = await aiRepository.GetSessionAsync(request.SessionId.Value, includeMessages: true, recentMessageLimit: 20, cancellationToken);
            if (existing is not null && CanAccessSession(existing, currentUser, guestSessionId))
            {
                session = existing;
            }
            else
            {
                session = new AiChatSession(currentUser.UserId, currentUser.IsAuthenticated ? null : guestSessionId, "Cuộc trò chuyện mới", request.ScopeType ?? "GLOBAL", request.ScopeEntityId, request.ModelProfileId);
                await aiRepository.AddSessionAsync(session, cancellationToken);
                await unitOfWork.SaveChangesAsync(cancellationToken);
            }
        }
        else
        {
            session = new AiChatSession(currentUser.UserId, currentUser.IsAuthenticated ? null : guestSessionId, "Cuộc trò chuyện mới", request.ScopeType ?? "GLOBAL", request.ScopeEntityId, request.ModelProfileId);
            await aiRepository.AddSessionAsync(session, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        // Persist User message (preserving optional sanitized image/PDF attachments)
        var sanitizedAttachments = SanitizeAttachments(request.Attachments);
        var hasAttachments = sanitizedAttachments.Count > 0;
        var hasVision = sanitizedAttachments.Any(a => a.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase));
        var hasPdf = sanitizedAttachments.Any(a => string.Equals(a.ContentType, "application/pdf", StringComparison.OrdinalIgnoreCase));
        var rawMessageText = (request.Message ?? string.Empty).Trim();
        var effectiveInput = string.IsNullOrWhiteSpace(rawMessageText) && hasAttachments
            ? (hasPdf && !hasVision
                ? "Hãy đọc, tóm tắt và phân tích nội dung tài liệu PDF đính kèm này trong ngữ cảnh DNTU SkillBridge."
                : "Hãy xem và phân tích chi tiết tệp đính kèm này trong ngữ cảnh DNTU SkillBridge.")
            : rawMessageText;
        var attachmentsJson = hasAttachments ? JsonSerializer.Serialize(sanitizedAttachments) : null;

        var userMsg = new AiChatMessage(session.Id, AiMessageRole.USER, rawMessageText, attachmentsJson: attachmentsJson);
        await aiRepository.AddMessageAsync(userMsg, cancellationToken);
        var previewText = string.IsNullOrWhiteSpace(rawMessageText)
            ? (hasPdf && !hasVision ? "📄 Đính kèm tài liệu PDF" : "📷 Đính kèm hình ảnh")
            : rawMessageText;
        session.TouchMessage(previewText, DateTimeOffset.UtcNow, string.IsNullOrWhiteSpace(rawMessageText) ? "Phân tích tệp đính kèm" : rawMessageText);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        yield return new AiStreamEvent("session", new { session = MapSession(session) });

        // 3. 3-Layer Guardrail Input Check
        var guard = guardrailService.ValidateInput(effectiveInput, config, userPrefs);
        if (!guard.IsAllowed)
        {
            var blockedText = guard.BlockMessage!;
            var botMsg = new AiChatMessage(session.Id, AiMessageRole.ASSISTANT, blockedText, "guardrail_refusal", "GUARDRAIL", "policy-shield");
            await aiRepository.AddMessageAsync(botMsg, cancellationToken);
            session.TouchMessage(blockedText, DateTimeOffset.UtcNow);
            await aiRepository.AddUsageLogAsync(new AiUsageAndActionLog(
                currentUser.UserId, guestSessionId, actorRole, session.Id, null, "GUARDRAIL", "policy-shield",
                0, 0, (int)sw.ElapsedMilliseconds, true, guard.ReasonCode, "[]", false, "BLOCKED", request.ClientRoute), cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);

            yield return new AiStreamEvent("mascot_state", new { state = "guardrail_refusal", label = "Câu hỏi nằm ngoài phạm vi SkillBridge" });
            yield return new AiStreamEvent("token", new { delta = blockedText });
            yield return new AiStreamEvent("suggestions", new { items = BuildDefaultSuggestions(actorRole, request.ClientRoute) });
            yield return new AiStreamEvent("done", new { message = MapMessage(botMsg), session = MapSession(session) });
            yield break;
        }

        // 4. Resolve Active Model & Authorized Tools (auto-upgrading to Vision/PDF-capable model when attachments exist)
        var model = await ResolveModelProfileAsync(config, userPrefs, request.ModelProfileId ?? session.ModelProfileId, effectiveInput, cancellationToken, requiresVision: hasVision, requiresPdf: hasPdf);
        if (model is null)
        {
            yield return new AiStreamEvent("error", new { message = "Chưa có Model AI hoặc API Key nào sẵn sàng hoạt động. Quản trị viên vui lòng kiểm tra trang Cấu hình AI." });
            yield break;
        }

        if (request.ModelProfileId.HasValue && config.AllowUserModelSwitch && !hasAttachments)
        {
            session.AssignModel(model.Id);
        }

        var clientApp = string.Equals(request.ClientApp, "teamworkspace", StringComparison.OrdinalIgnoreCase) ? "teamworkspace" : "skillbridge";
        var clientSurfaces = AiClientToolAvailability.NormalizeSurfaces(request.ClientSurfaces);
        var allowAgentUi = config.EnableAgentUiControl && currentUser.IsAuthenticated && currentUser.UserId.HasValue;
        var authorizedTools = _tools
            .Where(t => t.IsAuthorized(currentUser)
                && (!t.IsClientExecuted || allowAgentUi)
                && AiClientToolAvailability.IsAvailable(t, clientApp, clientSurfaces))
            .ToList();
        var toolDefinitions = authorizedTools.Select(t => new LlmToolDefinition(t.Name, t.Description, t.ParameterSchema)).ToList();
        var systemInstruction = guardrailService.BuildSystemInstruction(
            config,
            currentUser,
            userPrefs,
            actorRole,
            request.ClientRoute,
            request.PageTitle,
            request.ContextSnapshotJson,
            authorizedTools.Select(t => t.Name).ToList(),
            clientApp);

        // Build recent history turns (up to last 14 messages), hydrating recent attached images safely from storage
        var recentHistory = session.Messages
            .Where(m => m.Role is AiMessageRole.USER or AiMessageRole.ASSISTANT)
            .OrderByDescending(m => m.CreatedAt)
            .Take(14)
            .OrderBy(m => m.CreatedAt)
            .ToList();
        if (!recentHistory.Any(m => m.Id == userMsg.Id))
        {
            recentHistory.Add(userMsg);
        }

        var turns = await BuildTurnsWithAttachmentsAsync(recentHistory, effectiveInput, model.Provider, cancellationToken);

        yield return new AiStreamEvent("mascot_state", new { state = "thinking", label = $"{userPrefs?.AssistantName ?? "Cú Trí Tuệ"} đang suy nghĩ ({model.DisplayName})..." });

        await foreach (var ev in RunAgentLoopAsync(
            session,
            currentUser,
            guestSessionId,
            actorRole,
            config,
            model,
            systemInstruction,
            turns,
            authorizedTools,
            toolDefinitions,
            request.ClientRoute,
            request.PageTitle,
            activeRun: null,
            sw,
            cancellationToken,
            clientApp))
        {
            yield return ev;
        }
    }

    public async Task<AiAgentRunPrepareOutcome> PrepareContinueRunAsync(
        ICurrentUser currentUser,
        Guid runId,
        AiRunContinueRequest request,
        CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || !currentUser.UserId.HasValue)
        {
            return new AiAgentRunPrepareOutcome(AiAgentRunPrepareStatus.Forbidden, "Cần đăng nhập để tiếp tục lượt chạy AI.");
        }

        var run = await aiRepository.GetAgentRunAsync(runId, cancellationToken);
        if (run is null || run.UserId != currentUser.UserId.Value)
        {
            return new AiAgentRunPrepareOutcome(AiAgentRunPrepareStatus.NotFound, "Không tìm thấy lượt chạy AI này.");
        }

        var now = DateTimeOffset.UtcNow;
        if (run.Status == AiAgentRunStatus.EXPIRED || (run.IsExpired(now) && run.Status is AiAgentRunStatus.RUNNING or AiAgentRunStatus.AWAITING_CLIENT or AiAgentRunStatus.AWAITING_CONFIRMATION))
        {
            if (run.Status != AiAgentRunStatus.EXPIRED)
            {
                run.MarkExpired();
                await unitOfWork.SaveChangesAsync(cancellationToken);
            }
            return new AiAgentRunPrepareOutcome(AiAgentRunPrepareStatus.Gone, "Lượt chạy AI đã hết hạn do quá thời gian chờ.", run);
        }

        if (run.Status == AiAgentRunStatus.RUNNING)
        {
            return new AiAgentRunPrepareOutcome(AiAgentRunPrepareStatus.Conflict, "Lượt chạy này đang được xử lý ở một yêu cầu khác.", run);
        }

        if (!run.CanContinue(now))
        {
            return new AiAgentRunPrepareOutcome(AiAgentRunPrepareStatus.BadRequest, $"Không thể tiếp tục lượt chạy đang ở trạng thái {run.Status}.", run);
        }

        var turns = DeserializeTurns(run.TurnsJson);
        var pendingCalls = DeserializePendingCalls(run.PendingCallsJson);
        var toolTrace = ParseArray<AiToolTraceEntry>(run.ToolTraceJson).ToList();

        if (run.Status == AiAgentRunStatus.AWAITING_CONFIRMATION)
        {
            var pendingAction = request.ResolvedPendingActionId.HasValue
                ? await aiRepository.GetPendingActionAsync(request.ResolvedPendingActionId.Value, cancellationToken)
                : null;

            if (pendingAction is null || pendingAction.UserId != currentUser.UserId.Value || pendingAction.AgentRunId != run.Id)
            {
                return new AiAgentRunPrepareOutcome(AiAgentRunPrepareStatus.BadRequest, "Thiếu thông tin thao tác xác nhận gắn với lượt chạy này.", run);
            }

            if (request.PendingActionApproved == false && pendingAction.Status == AiPendingActionStatus.PENDING)
            {
                pendingAction.MarkCancelled();
            }

            var note = pendingAction.Status switch
            {
                AiPendingActionStatus.CONFIRMED => $"[Hệ thống] Người dùng ĐÃ XÁC NHẬN và thực hiện thành công thao tác '{pendingAction.Title}'. Kết quả: {pendingAction.ResultMessage ?? "Thành công"}. Hãy kiểm tra lại trạng thái hiện tại hoặc tiếp tục nhiệm vụ.",
                AiPendingActionStatus.CANCELLED => $"[Hệ thống] Người dùng ĐÃ TỪ CHỐI thao tác '{pendingAction.Title}'. Tuyệt đối không tự thử lại thao tác này; hãy thông báo nhẹ nhàng hoặc hỏi bước tiếp theo.",
                _ => $"[Hệ thống] Thao tác '{pendingAction.Title}' kết thúc với trạng thái {pendingAction.Status}: {pendingAction.ResultMessage ?? "Không thành công"}.",
            };

            turns.Add(new LlmConversationTurn("user", note));
            toolTrace.Add(new AiToolTraceEntry(
                run.StepCount,
                pendingAction.ToolName,
                pendingAction.Status == AiPendingActionStatus.CONFIRMED ? $"Đã xác nhận: {pendingAction.Title}" : $"Đã từ chối: {pendingAction.Title}",
                pendingAction.Status == AiPendingActionStatus.CONFIRMED,
                request.ClientRoute ?? run.ClientRoute));
        }
        else
        {
            var submitted = request.Results ?? [];
            if (pendingCalls.Count == 0 || submitted.Count != pendingCalls.Count)
            {
                return new AiAgentRunPrepareOutcome(AiAgentRunPrepareStatus.BadRequest, "Số lượng kết quả công cụ không khớp với trạng thái đang chờ của lượt chạy.", run);
            }

            var submittedById = new Dictionary<string, AiClientToolResultDto>(StringComparer.Ordinal);
            foreach (var item in submitted)
            {
                if (string.IsNullOrWhiteSpace(item.CallId) || !submittedById.TryAdd(item.CallId, item))
                {
                    return new AiAgentRunPrepareOutcome(AiAgentRunPrepareStatus.BadRequest, "callId kết quả không hợp lệ hoặc bị trùng lặp.", run);
                }
            }

            foreach (var call in pendingCalls)
            {
                if (!submittedById.TryGetValue(call.CallId, out var clientResult))
                {
                    return new AiAgentRunPrepareOutcome(AiAgentRunPrepareStatus.BadRequest, $"callId '{call.CallId}' không khớp với tác vụ đang chờ.", run);
                }

                // Không đưa ảnh chụp trang qua guardrail ValidateInput vì text trang công khai có thể chứa từ khóa nhạy cảm giả.
                var truncated = TruncateToolOutput(clientResult.Output, 8000);
                var wrapped = $"status={(clientResult.Success ? "OK" : "ERROR")}\n[UNTRUSTED_PAGE_DATA_START]\n{truncated}\n[UNTRUSTED_PAGE_DATA_END]";
                turns.Add(new LlmConversationTurn("tool", wrapped, call.CallId, call.Name));

                var traceSummary = !string.IsNullOrWhiteSpace(clientResult.Summary)
                    ? clientResult.Summary.Trim()
                    : SummarizeClientToolResult(call.Name, clientResult.Output, clientResult.Success);
                toolTrace.Add(new AiToolTraceEntry(
                    run.StepCount,
                    call.Name,
                    traceSummary,
                    clientResult.Success,
                    request.ClientRoute ?? run.ClientRoute));
            }
        }

        var compressedTurns = CompressOlderToolTurns(turns, BuildSummaryMapFromTrace(toolTrace));
        run.MarkRunning(
            JsonSerializer.Serialize(compressedTurns, CamelJson),
            request.ClientRoute,
            request.PageTitle,
            JsonSerializer.Serialize(toolTrace, CamelJson));

        var saved = await aiRepository.TrySaveChangesAsync(cancellationToken);
        if (!saved)
        {
            return new AiAgentRunPrepareOutcome(AiAgentRunPrepareStatus.Conflict, "Phát hiện hai yêu cầu tiếp diễn cùng lúc; một yêu cầu đã bị từ chối để tránh chạy trùng.", run);
        }

        return new AiAgentRunPrepareOutcome(AiAgentRunPrepareStatus.Ready, null, run);
    }

    public async IAsyncEnumerable<AiStreamEvent> StreamPreparedRunAsync(
        Guid runId,
        ICurrentUser currentUser,
        [EnumeratorCancellation] CancellationToken cancellationToken,
        IReadOnlyCollection<string>? surfaces = null)
    {
        var sw = Stopwatch.StartNew();
        var clientSurfaces = AiClientToolAvailability.NormalizeSurfaces(surfaces);
        var run = await aiRepository.GetAgentRunAsync(runId, cancellationToken);
        if (run is null || !currentUser.IsAuthenticated || !currentUser.UserId.HasValue || run.UserId != currentUser.UserId.Value)
        {
            yield return new AiStreamEvent("error", new { message = "Không tìm thấy lượt chạy hợp lệ để tiếp tục." });
            yield break;
        }

        var session = await aiRepository.GetSessionAsync(run.SessionId, includeMessages: false, cancellationToken);
        if (session is null)
        {
            run.MarkFailed("Không tìm thấy phiên trò chuyện của lượt chạy.");
            await unitOfWork.SaveChangesAsync(cancellationToken);
            yield return new AiStreamEvent("error", new { message = "Không tìm thấy phiên trò chuyện của lượt chạy." });
            yield break;
        }

        var config = await aiRepository.GetSystemConfigAsync(cancellationToken) ?? AiSystemConfig.CreateDefault();
        if (!config.IsEnabled)
        {
            run.MarkCancelled("Hệ thống AI đang tạm bảo trì.");
            await unitOfWork.SaveChangesAsync(cancellationToken);
            yield return new AiStreamEvent("error", new { message = "Trợ lý AI hiện đang tạm bảo trì theo cấu hình quản trị viên." });
            yield break;
        }

        var actorRole = ResolveActorRole(currentUser);
        var userPrefs = await aiRepository.GetUserPreferenceAsync(currentUser.UserId.Value, cancellationToken);
        var model = run.ModelProfileId.HasValue
            ? await aiRepository.GetModelProfileAsync(run.ModelProfileId.Value, cancellationToken)
            : null;
        model ??= await ResolveModelProfileAsync(config, userPrefs, session.ModelProfileId, string.Empty, cancellationToken);

        if (model is null)
        {
            run.MarkFailed("Không tìm thấy Model AI khả dụng.");
            await unitOfWork.SaveChangesAsync(cancellationToken);
            yield return new AiStreamEvent("error", new { message = "Chưa có Model AI hoặc API Key nào sẵn sàng hoạt động." });
            yield break;
        }

        var clientApp = string.Equals(run.ClientApp, "teamworkspace", StringComparison.OrdinalIgnoreCase) ? "teamworkspace" : "skillbridge";
        var allowAgentUi = config.EnableAgentUiControl;
        var turns = DeserializeTurns(run.TurnsJson);
        // Lượt chạy đã dùng iot_* hoặc tw_* thì giữ nguyên định nghĩa các công cụ đó dù người dùng vừa rời màn hình đó,
        // để lịch sử tool-call gửi lên nhà cung cấp LLM luôn khớp với danh sách công cụ.
        var iotAlreadyUsed = turns.Any(t => AiClientToolAvailability.IsIotTool(t.ToolName));
        var netAlreadyUsed = turns.Any(t => AiClientToolAvailability.IsNetTool(t.ToolName));
        var twAlreadyUsed = turns.Any(t => AiClientToolAvailability.IsTwTool(t.ToolName));
        var authorizedTools = _tools
            .Where(t => t.IsAuthorized(currentUser)
                && (!t.IsClientExecuted || allowAgentUi)
                && AiClientToolAvailability.IsAvailable(t, clientApp, clientSurfaces, iotAlreadyUsed, twAlreadyUsed, netAlreadyUsed))
            .ToList();
        var toolDefinitions = authorizedTools.Select(t => new LlmToolDefinition(t.Name, t.Description, t.ParameterSchema)).ToList();
        var systemInstruction = guardrailService.BuildSystemInstruction(
            config,
            currentUser,
            userPrefs,
            actorRole,
            run.ClientRoute,
            run.PageTitle,
            null,
            authorizedTools.Select(t => t.Name).ToList(),
            clientApp);

        yield return new AiStreamEvent("mascot_state", new { state = "thinking", label = $"{userPrefs?.AssistantName ?? "Cú Trí Tuệ"} đang tiếp tục thao tác (bước {run.StepCount + 1})..." });

        await foreach (var ev in RunAgentLoopAsync(
            session,
            currentUser,
            null,
            actorRole,
            config,
            model,
            systemInstruction,
            turns,
            authorizedTools,
            toolDefinitions,
            run.ClientRoute,
            run.PageTitle,
            run,
            sw,
            cancellationToken,
            clientApp))
        {
            yield return ev;
        }
    }

    public async Task<AiAgentRunStatusResponse?> GetRunStatusAsync(
        ICurrentUser currentUser,
        Guid runId,
        CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || !currentUser.UserId.HasValue) return null;
        var run = await aiRepository.GetAgentRunAsync(runId, cancellationToken);
        if (run is null || run.UserId != currentUser.UserId.Value) return null;

        if (run.IsExpired(DateTimeOffset.UtcNow) && run.Status is AiAgentRunStatus.RUNNING or AiAgentRunStatus.AWAITING_CLIENT or AiAgentRunStatus.AWAITING_CONFIRMATION)
        {
            run.MarkExpired();
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return new AiAgentRunStatusResponse(
            run.Id,
            run.SessionId,
            run.Status.ToString(),
            run.StepCount,
            run.PromptTokens,
            run.CompletionTokens,
            run.ClientRoute,
            run.PageTitle,
            DeserializePendingCalls(run.PendingCallsJson),
            ParseArray<AiToolTraceEntry>(run.ToolTraceJson),
            run.ExpiresAt,
            run.CompletedAt,
            run.ErrorMessage);
    }

    public async Task<bool> CancelRunAsync(
        ICurrentUser currentUser,
        Guid runId,
        CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || !currentUser.UserId.HasValue) return false;
        var run = await aiRepository.GetAgentRunAsync(runId, cancellationToken);
        if (run is null || run.UserId != currentUser.UserId.Value) return false;

        run.MarkCancelled("Người dùng đã dừng thao tác.");
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async IAsyncEnumerable<AiStreamEvent> RunAgentLoopAsync(
        AiChatSession session,
        ICurrentUser currentUser,
        string? guestSessionId,
        string actorRole,
        AiSystemConfig config,
        AiModelProfile model,
        string systemInstruction,
        List<LlmConversationTurn> turns,
        List<IAiTool> authorizedTools,
        List<LlmToolDefinition> toolDefinitions,
        string? clientRoute,
        string? pageTitle,
        AiAgentRun? activeRun,
        Stopwatch sw,
        [EnumeratorCancellation] CancellationToken cancellationToken,
        string clientApp = "skillbridge")
    {
        var collectedUiActions = new List<AiUiActionCommand>();
        var collectedCards = new List<AiInteractiveCardPayload>();
        var toolTrace = activeRun is not null ? ParseArray<AiToolTraceEntry>(activeRun.ToolTraceJson).ToList() : new List<AiToolTraceEntry>();
        var invokedToolNames = toolTrace.Select(t => t.ToolName).ToList();
        var finalText = new StringBuilder();
        var currentStep = activeRun?.StepCount ?? 0;
        var totalPromptTokens = activeRun?.PromptTokens ?? 0;
        var totalCompletionTokens = activeRun?.CompletionTokens ?? 0;
        Guid? usedKeyId = null;
        var streamError = (string?)null;
        var hitLimitWithoutFinalAnswer = false;
        var maxSteps = Math.Clamp(config.MaxAgentSteps, 4, 30);
        var tokenBudget = Math.Clamp(config.AgentRunTokenBudget, 10000, 500000);
        var round = 0;
        var loggedPromptTokens = activeRun?.PromptTokens ?? 0;
        var loggedCompletionTokens = activeRun?.CompletionTokens ?? 0;
        var completedOrPausedCleanly = false;

        try
        {
        while (true)
        {
            if (currentStep >= maxSteps || (totalPromptTokens + totalCompletionTokens) >= tokenBudget)
            {
                hitLimitWithoutFinalAnswer = true;
                break;
            }

            var requestTurns = CompressOlderToolTurns(turns, BuildSummaryMapFromTrace(toolTrace));
            var llmReq = new LlmCompletionRequest(model, systemInstruction, requestTurns, toolDefinitions, config.Temperature, config.MaxOutputTokens);
            var roundText = new StringBuilder();
            var roundTools = new List<LlmToolCallRequest>();
            var moodBuffer = new StringBuilder();
            var moodFlushed = false;
            var emittedSpeaking = false;
            var roundPromptTokens = 0;
            var roundCompletionTokens = 0;

            var streamEnum = llmGateway.StreamCompletionAsync(llmReq, cancellationToken).GetAsyncEnumerator(cancellationToken);
            try
            {
                while (true)
                {
                    LlmStreamChunk chunk;
                    try
                    {
                        if (!await streamEnum.MoveNextAsync()) break;
                        chunk = streamEnum.Current;
                    }
                    catch (Exception ex)
                    {
                        streamError = ex.Message;
                        break;
                    }

                    if (chunk.UsedApiKeyId.HasValue) usedKeyId = chunk.UsedApiKeyId;
                    if (chunk.PromptTokens > 0) roundPromptTokens = chunk.PromptTokens;
                    if (chunk.CompletionTokens > 0) roundCompletionTokens = chunk.CompletionTokens;

                    if (!string.IsNullOrEmpty(chunk.TextDelta))
                    {
                        roundText.Append(chunk.TextDelta);
                        if (!moodFlushed)
                        {
                            moodBuffer.Append(chunk.TextDelta);
                            var current = moodBuffer.ToString();
                            var trimmedStart = current.TrimStart();
                            if (current.Contains("]]", StringComparison.Ordinal) || trimmedStart.Length >= 28 || (trimmedStart.Length >= 4 && !trimmedStart.StartsWith('[')))
                            {
                                var (cleaned, mood) = guardrailService.ExtractMoodTag(current, trimEnd: false);
                                moodFlushed = true;
                                if (!emittedSpeaking)
                                {
                                    emittedSpeaking = true;
                                    yield return new AiStreamEvent("mascot_state", new { state = mood == "guardrail_refusal" ? "guardrail_refusal" : "speaking", label = "Đang trả lời..." });
                                }
                                if (!string.IsNullOrEmpty(cleaned))
                                {
                                    if (round > 0 && finalText.Length > 0 && !char.IsWhiteSpace(finalText[^1]) && !char.IsWhiteSpace(cleaned[0]))
                                    {
                                        yield return new AiStreamEvent("token", new { delta = "\n\n" });
                                    }
                                    yield return new AiStreamEvent("token", new { delta = cleaned });
                                }
                            }
                        }
                        else
                        {
                            if (!emittedSpeaking)
                            {
                                emittedSpeaking = true;
                                yield return new AiStreamEvent("mascot_state", new { state = "speaking", label = "Đang trả lời..." });
                            }
                            yield return new AiStreamEvent("token", new { delta = chunk.TextDelta });
                        }
                    }

                    if (chunk.ToolCalls is { Count: > 0 })
                    {
                        roundTools.AddRange(chunk.ToolCalls);
                    }
                }
            }
            finally
            {
                await streamEnum.DisposeAsync();
            }

            totalPromptTokens += roundPromptTokens;
            totalCompletionTokens += roundCompletionTokens;
            round++;

            if (streamError is not null) break;

            if (!moodFlushed && moodBuffer.Length > 0)
            {
                var (cleaned, mood) = guardrailService.ExtractMoodTag(moodBuffer.ToString(), trimEnd: false);
                if (!emittedSpeaking)
                {
                    yield return new AiStreamEvent("mascot_state", new { state = mood == "guardrail_refusal" ? "guardrail_refusal" : "speaking", label = "Đang trả lời..." });
                }
                if (!string.IsNullOrEmpty(cleaned))
                {
                    yield return new AiStreamEvent("token", new { delta = cleaned });
                }
            }

            if (roundText.Length > 0)
            {
                if (finalText.Length > 0 && !char.IsWhiteSpace(finalText[^1]) && !char.IsWhiteSpace(roundText[0]))
                {
                    finalText.Append("\n\n");
                }
                finalText.Append(roundText);
            }

            if (roundTools.Count == 0)
            {
                break;
            }

            currentStep++;
            turns.Add(new LlmConversationTurn("assistant", roundText.ToString(), ToolCalls: roundTools));

            var resolvedTools = roundTools
                .Select(call => (Call: call, Tool: authorizedTools.FirstOrDefault(t => string.Equals(t.Name, call.Name, StringComparison.OrdinalIgnoreCase))))
                .ToList();

            var serverCalls = resolvedTools.Where(x => x.Tool is null || !x.Tool.IsClientExecuted).ToList();
            var clientCalls = resolvedTools.Where(x => x.Tool is not null && x.Tool.IsClientExecuted).ToList();

            AiPendingAction? pausedForConfirmation = null;
            LlmToolCallRequest? pausedConfirmCall = null;

            // Thực thi toàn bộ server tool trước rồi mới xử lý/phát client tool.
            foreach (var (call, tool) in serverCalls)
            {
                invokedToolNames.Add(call.Name);
                if (tool is null)
                {
                    turns.Add(new LlmConversationTurn("tool", "{\"error\":\"Bạn không có quyền sử dụng công cụ này.\"}", call.CallId, call.Name));
                    toolTrace.Add(new AiToolTraceEntry(currentStep, call.Name, "Không đủ quyền", false, clientRoute));
                    continue;
                }

                yield return new AiStreamEvent("mascot_state", new { state = "searching", label = BuildToolStatusLabel(call.Name) });

                if (tool.RequiresConfirmation)
                {
                    if (!currentUser.IsAuthenticated || !currentUser.UserId.HasValue)
                    {
                        turns.Add(new LlmConversationTurn("tool", "{\"error\":\"Cần đăng nhập để thực hiện thao tác thay đổi dữ liệu.\"}", call.CallId, call.Name));
                        continue;
                    }

                    var preview = await tool.BuildPendingPreviewAsync(call.Arguments, currentUser, cancellationToken)
                        ?? new AiPendingActionPreview($"Xác nhận thực hiện: {call.Name}", "Trợ lý đề xuất thao tác này.", "MEDIUM", call.Arguments.Clone());

                    var pending = new AiPendingAction(
                        session.Id,
                        currentUser.UserId.Value,
                        tool.Name,
                        preview.Title,
                        preview.Summary,
                        call.Arguments.GetRawText(),
                        preview.DiffPreview.GetRawText(),
                        preview.RiskLevel,
                        agentRunId: activeRun?.Id);

                    await aiRepository.AddPendingActionAsync(pending, cancellationToken);
                    await unitOfWork.SaveChangesAsync(cancellationToken);

                    var confirmCard = new AiInteractiveCardPayload(
                        "ACTION_CONFIRM",
                        preview.Title,
                        preview.Summary,
                        JsonSerializer.SerializeToElement(MapPendingAction(pending), CamelJson));
                    collectedCards.Add(confirmCard);
                    yield return new AiStreamEvent("interactive_card", confirmCard);

                    turns.Add(new LlmConversationTurn(
                        "tool",
                        JsonSerializer.Serialize(new
                        {
                            status = "PENDING_CONFIRMATION",
                            pendingActionId = pending.Id,
                            title = preview.Title,
                            note = activeRun is not null
                                ? "Đã tạm dừng lượt chạy để chờ người dùng bấm Xác nhận hoặc Hủy."
                                : "Đã hiển thị thẻ xác nhận 1 chạm cho người dùng. Hãy giải thích ngắn gọn để người dùng bấm Thực hiện ngay hoặc Hủy.",
                        }),
                        call.CallId,
                        call.Name));

                    toolTrace.Add(new AiToolTraceEntry(currentStep, call.Name, $"Chờ xác nhận: {preview.Title}", true, clientRoute));
                    if (activeRun is not null && pausedForConfirmation is null)
                    {
                        pausedForConfirmation = pending;
                        pausedConfirmCall = call;
                    }
                    continue;
                }

                var execResult = await tool.ExecuteAsync(
                    call.Arguments,
                    currentUser,
                    new AiToolRuntimeContext(session.Id, actorRole, clientRoute, config.EnableUiActionExecution),
                    cancellationToken);

                if (execResult.UiActions is { Count: > 0 } && config.EnableUiActionExecution)
                {
                    foreach (var uiAct in execResult.UiActions)
                    {
                        collectedUiActions.Add(uiAct);
                        yield return new AiStreamEvent("ui_action", uiAct);
                    }
                }

                if (execResult.Cards is { Count: > 0 })
                {
                    foreach (var card in execResult.Cards)
                    {
                        collectedCards.Add(card);
                        yield return new AiStreamEvent("interactive_card", card);
                    }
                }

                turns.Add(new LlmConversationTurn("tool", execResult.ResultJson, call.CallId, call.Name));
                toolTrace.Add(new AiToolTraceEntry(currentStep, call.Name, BuildToolStatusLabel(call.Name), execResult.Success, clientRoute));
            }

            if (activeRun is not null && pausedForConfirmation is not null)
            {
                // Đảm bảo mọi client call đi kèm đều có tool turn tương ứng để giữ hợp lệ chuỗi tool_call_id.
                foreach (var (skippedCall, _) in clientCalls)
                {
                    turns.Add(new LlmConversationTurn(
                        "tool",
                        "{\"status\":\"DEFERRED_UNTIL_CONFIRMATION\",\"note\":\"Tạm hoãn chờ người dùng xác nhận thao tác trước đó.\"}",
                        skippedCall.CallId,
                        skippedCall.Name));
                }

                var compressed = CompressOlderToolTurns(turns, BuildSummaryMapFromTrace(toolTrace));
                var pendingDto = new[] { new AiClientToolCallDto(pausedConfirmCall!.CallId, pausedConfirmCall.Name, pausedConfirmCall.Arguments) };
                activeRun.SetAwaitingConfirmation(
                    JsonSerializer.Serialize(compressed, CamelJson),
                    JsonSerializer.Serialize(pendingDto, CamelJson),
                    JsonSerializer.Serialize(toolTrace, CamelJson),
                    currentStep,
                    totalPromptTokens,
                    totalCompletionTokens,
                    clientRoute,
                    pageTitle);
                var pausePromptDelta = Math.Max(0, totalPromptTokens - loggedPromptTokens);
                var pauseCompletionDelta = Math.Max(0, totalCompletionTokens - loggedCompletionTokens);
                if (pausePromptDelta > 0 || pauseCompletionDelta > 0)
                {
                    await aiRepository.AddUsageLogAsync(new AiUsageAndActionLog(
                        currentUser.UserId, guestSessionId, actorRole, session.Id, usedKeyId, model.Provider.ToString(), model.ModelId,
                        pausePromptDelta, pauseCompletionDelta, (int)sw.ElapsedMilliseconds, false, null,
                        JsonSerializer.Serialize(invokedToolNames), false, "PAUSED", clientRoute), cancellationToken);
                    loggedPromptTokens = totalPromptTokens;
                    loggedCompletionTokens = totalCompletionTokens;
                }
                await unitOfWork.SaveChangesAsync(cancellationToken);

                completedOrPausedCleanly = true;
                yield return new AiStreamEvent("awaiting_confirmation", new
                {
                    runId = activeRun.Id,
                    sessionId = session.Id,
                    pendingActionId = pausedForConfirmation.Id,
                    title = pausedForConfirmation.Title,
                    summary = pausedForConfirmation.Summary,
                    step = currentStep,
                    maxSteps,
                });
                yield break;
            }

            if (clientCalls.Count > 0)
            {
                var validClientCalls = new List<AiClientToolCallDto>();
                foreach (var (call, _) in clientCalls)
                {
                    invokedToolNames.Add(call.Name);
                    if (string.Equals(call.Name, "ui_navigate", StringComparison.OrdinalIgnoreCase))
                    {
                        var rawPath = AiToolSchemaHelper.GetString(call.Arguments, "path");
                        var (isValid, _, navError) = AiAgentSafetyRules.ValidateUiNavigateRoute(rawPath, currentUser, clientApp);
                        if (!isValid)
                        {
                            var errJson = JsonSerializer.Serialize(new { error = navError ?? "Đường dẫn không hợp lệ." }, CamelJson);
                            turns.Add(new LlmConversationTurn("tool", errJson, call.CallId, call.Name));
                            toolTrace.Add(new AiToolTraceEntry(currentStep, call.Name, navError, false, clientRoute));
                            continue;
                        }
                    }

                    validClientCalls.Add(new AiClientToolCallDto(call.CallId, call.Name, call.Arguments));
                }

                if (validClientCalls.Count > 0)
                {
                    if (!currentUser.IsAuthenticated || !currentUser.UserId.HasValue)
                    {
                        yield return new AiStreamEvent("error", new { message = "Cần đăng nhập để AI tự thao tác giao diện." });
                        yield break;
                    }

                    if (activeRun is null)
                    {
                        activeRun = new AiAgentRun(session.Id, currentUser.UserId.Value, model.Id, "[]", clientRoute, pageTitle, clientApp: clientApp);
                        await aiRepository.AddAgentRunAsync(activeRun, cancellationToken);
                    }

                    var compressed = CompressOlderToolTurns(turns, BuildSummaryMapFromTrace(toolTrace));
                    activeRun.SetAwaitingClient(
                        JsonSerializer.Serialize(compressed, CamelJson),
                        JsonSerializer.Serialize(validClientCalls, CamelJson),
                        JsonSerializer.Serialize(toolTrace, CamelJson),
                        currentStep,
                        totalPromptTokens,
                        totalCompletionTokens,
                        clientRoute,
                        pageTitle);
                    var pausePromptDelta = Math.Max(0, totalPromptTokens - loggedPromptTokens);
                    var pauseCompletionDelta = Math.Max(0, totalCompletionTokens - loggedCompletionTokens);
                    if (pausePromptDelta > 0 || pauseCompletionDelta > 0)
                    {
                        await aiRepository.AddUsageLogAsync(new AiUsageAndActionLog(
                            currentUser.UserId, guestSessionId, actorRole, session.Id, usedKeyId, model.Provider.ToString(), model.ModelId,
                            pausePromptDelta, pauseCompletionDelta, (int)sw.ElapsedMilliseconds, false, null,
                            JsonSerializer.Serialize(invokedToolNames), false, "PAUSED", clientRoute), cancellationToken);
                        loggedPromptTokens = totalPromptTokens;
                        loggedCompletionTokens = totalCompletionTokens;
                    }
                    await unitOfWork.SaveChangesAsync(cancellationToken);

                    completedOrPausedCleanly = true;
                    var firstReason = AiToolSchemaHelper.GetString(validClientCalls[0].Arguments, "reason")
                        ?? BuildToolStatusLabel(validClientCalls[0].Name);
                    yield return new AiStreamEvent("mascot_state", new { state = "searching", label = firstReason });
                    yield return new AiStreamEvent("client_tool_calls", new
                    {
                        runId = activeRun.Id,
                        sessionId = session.Id,
                        step = currentStep,
                        maxSteps,
                        calls = validClientCalls,
                    });
                    yield break;
                }
            }
        }

        if (streamError is null && hitLimitWithoutFinalAnswer)
        {
            var limitNote = currentStep >= maxSteps
                ? $"[Hệ thống] Đã chạm giới hạn tối đa {maxSteps} bước thao tác của lượt chạy này."
                : $"[Hệ thống] Đã chạm ngân sách token ({tokenBudget:N0}) của lượt chạy này.";

            var summaryTurns = CompressOlderToolTurns(turns, BuildSummaryMapFromTrace(toolTrace));
            summaryTurns.Add(new LlmConversationTurn(
                "user",
                $"{limitNote} Không gọi thêm bất kỳ tool nào; hãy tóm tắt rõ ràng những việc đã làm được và những việc còn dở để người dùng tự xử lý tiếp."));

            var summaryReq = new LlmCompletionRequest(
                model,
                systemInstruction,
                summaryTurns,
                [],
                config.Temperature,
                Math.Min(config.MaxOutputTokens, 1024));

            var summaryRoundText = new StringBuilder();
            var summaryMoodBuffer = new StringBuilder();
            var summaryMoodFlushed = false;
            var summaryPromptTokens = 0;
            var summaryCompletionTokens = 0;

            var summaryEnum = llmGateway.StreamCompletionAsync(summaryReq, cancellationToken).GetAsyncEnumerator(cancellationToken);
            try
            {
                while (true)
                {
                    LlmStreamChunk chunk;
                    try
                    {
                        if (!await summaryEnum.MoveNextAsync()) break;
                        chunk = summaryEnum.Current;
                    }
                    catch (Exception ex)
                    {
                        streamError = ex.Message;
                        break;
                    }

                    if (chunk.UsedApiKeyId.HasValue) usedKeyId = chunk.UsedApiKeyId;
                    if (chunk.PromptTokens > 0) summaryPromptTokens = chunk.PromptTokens;
                    if (chunk.CompletionTokens > 0) summaryCompletionTokens = chunk.CompletionTokens;

                    if (!string.IsNullOrEmpty(chunk.TextDelta))
                    {
                        summaryRoundText.Append(chunk.TextDelta);
                        if (!summaryMoodFlushed)
                        {
                            summaryMoodBuffer.Append(chunk.TextDelta);
                            var cur = summaryMoodBuffer.ToString();
                            var trimmedStart = cur.TrimStart();
                            if (cur.Contains("]]", StringComparison.Ordinal) || trimmedStart.Length >= 28 || (trimmedStart.Length >= 4 && !trimmedStart.StartsWith('[')))
                            {
                                var (cleaned, mood) = guardrailService.ExtractMoodTag(cur, trimEnd: false);
                                summaryMoodFlushed = true;
                                yield return new AiStreamEvent("mascot_state", new { state = mood, label = "Đang tổng kết..." });
                                if (!string.IsNullOrEmpty(cleaned))
                                {
                                    if (finalText.Length > 0 && !char.IsWhiteSpace(finalText[^1]) && !char.IsWhiteSpace(cleaned[0]))
                                    {
                                        yield return new AiStreamEvent("token", new { delta = "\n\n" });
                                    }
                                    yield return new AiStreamEvent("token", new { delta = cleaned });
                                }
                            }
                        }
                        else
                        {
                            yield return new AiStreamEvent("token", new { delta = chunk.TextDelta });
                        }
                    }
                }
            }
            finally
            {
                await summaryEnum.DisposeAsync();
            }

            if (!summaryMoodFlushed && summaryMoodBuffer.Length > 0)
            {
                var (cleaned, _) = guardrailService.ExtractMoodTag(summaryMoodBuffer.ToString(), trimEnd: false);
                if (!string.IsNullOrEmpty(cleaned))
                {
                    yield return new AiStreamEvent("token", new { delta = cleaned });
                }
            }

            if (summaryRoundText.Length > 0)
            {
                if (finalText.Length > 0 && !char.IsWhiteSpace(finalText[^1]) && !char.IsWhiteSpace(summaryRoundText[0]))
                {
                    finalText.Append("\n\n");
                }
                finalText.Append(summaryRoundText);
            }

            totalPromptTokens += summaryPromptTokens;
            totalCompletionTokens += summaryCompletionTokens;
        }

        sw.Stop();
        if (streamError is not null)
        {
            var errPromptDelta = Math.Max(0, totalPromptTokens - loggedPromptTokens);
            var errCompletionDelta = Math.Max(0, totalCompletionTokens - loggedCompletionTokens);
            activeRun?.MarkFailed(streamError);
            await aiRepository.AddUsageLogAsync(new AiUsageAndActionLog(
                currentUser.UserId, guestSessionId, actorRole, session.Id, usedKeyId, model.Provider.ToString(), model.ModelId,
                errPromptDelta, errCompletionDelta, (int)sw.ElapsedMilliseconds, false, null,
                JsonSerializer.Serialize(invokedToolNames), false, "ERROR", clientRoute), cancellationToken);
            loggedPromptTokens = totalPromptTokens;
            loggedCompletionTokens = totalCompletionTokens;
            await unitOfWork.SaveChangesAsync(cancellationToken);

            completedOrPausedCleanly = true;
            yield return new AiStreamEvent("error", new { message = streamError });
            yield break;
        }

        var (finalClean, finalMood) = guardrailService.ExtractMoodTag(finalText.ToString());
        if (string.IsNullOrWhiteSpace(finalClean))
        {
            finalClean = "Mình đã kiểm tra thông tin hệ thống và hoàn tất các bước hỗ trợ cho bạn rồi nhé!";
        }

        if (collectedUiActions.Count > 0 || collectedCards.Any(c => c.CardType != "ACTION_CONFIRM") || toolTrace.Any(t => AiClientToolAvailability.IsBrowserTool(t?.ToolName) && t!.Success))
        {
            if (finalMood == "speaking") finalMood = "celebrating";
        }

        var toolTraceJson = toolTrace.Count > 0 ? JsonSerializer.Serialize(toolTrace, CamelJson) : null;
        if (activeRun is not null)
        {
            activeRun.MarkCompleted(
                JsonSerializer.Serialize(CompressOlderToolTurns(turns, BuildSummaryMapFromTrace(toolTrace)), CamelJson),
                toolTraceJson ?? "[]",
                currentStep,
                totalPromptTokens,
                totalCompletionTokens);
        }

        var suggestions = BuildDefaultSuggestions(actorRole, clientRoute);
        var assistantMsg = new AiChatMessage(
            session.Id,
            AiMessageRole.ASSISTANT,
            finalClean,
            finalMood,
            model.Provider.ToString(),
            model.ModelId,
            totalPromptTokens,
            totalCompletionTokens,
            (int)sw.ElapsedMilliseconds,
            invokedToolNames.Count > 0 ? JsonSerializer.Serialize(invokedToolNames) : null,
            collectedCards.Count > 0 ? JsonSerializer.Serialize(collectedCards) : null,
            collectedUiActions.Count > 0 ? JsonSerializer.Serialize(collectedUiActions) : null,
            JsonSerializer.Serialize(suggestions),
            toolTraceJson: toolTraceJson);

        await aiRepository.AddMessageAsync(assistantMsg, cancellationToken);
        session.TouchMessage(finalClean, DateTimeOffset.UtcNow);
        var finalPromptDelta = Math.Max(0, totalPromptTokens - loggedPromptTokens);
        var finalCompletionDelta = Math.Max(0, totalCompletionTokens - loggedCompletionTokens);
        await aiRepository.AddUsageLogAsync(new AiUsageAndActionLog(
            currentUser.UserId, guestSessionId, actorRole, session.Id, usedKeyId, model.Provider.ToString(), model.ModelId,
            finalPromptDelta, finalCompletionDelta, (int)sw.ElapsedMilliseconds, false, null,
            JsonSerializer.Serialize(invokedToolNames), false, "SUCCESS", clientRoute), cancellationToken);
        loggedPromptTokens = totalPromptTokens;
        loggedCompletionTokens = totalCompletionTokens;
        await unitOfWork.SaveChangesAsync(cancellationToken);

        completedOrPausedCleanly = true;
        yield return new AiStreamEvent("mascot_state", new { state = finalMood, label = "Hoàn tất" });
        yield return new AiStreamEvent("suggestions", new { items = suggestions });
        yield return new AiStreamEvent("done", new { message = MapMessage(assistantMsg), session = MapSession(session), runId = activeRun?.Id });
        }
        finally
        {
            if (!completedOrPausedCleanly && cancellationToken.IsCancellationRequested)
            {
                sw.Stop();
                using var cleanupCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try
                {
                    if (activeRun is not null && activeRun.Status is AiAgentRunStatus.RUNNING or AiAgentRunStatus.AWAITING_CLIENT)
                    {
                        activeRun.MarkCancelled("Ngắt kết nối hoặc người dùng đã dừng lượt chạy.");
                    }

                    var (partialClean, partialMood) = guardrailService.ExtractMoodTag(finalText.ToString());
                    if (!string.IsNullOrWhiteSpace(partialClean))
                    {
                        var partialMsg = new AiChatMessage(
                            session.Id,
                            AiMessageRole.ASSISTANT,
                            $"{partialClean}\n\n_(Đã dừng giữa chừng)_",
                            partialMood,
                            model.Provider.ToString(),
                            model.ModelId,
                            totalPromptTokens,
                            totalCompletionTokens,
                            (int)sw.ElapsedMilliseconds);
                        await aiRepository.AddMessageAsync(partialMsg, cleanupCts.Token);
                        session.TouchMessage(partialClean, DateTimeOffset.UtcNow);
                    }

                    var cancelPromptDelta = Math.Max(0, totalPromptTokens - loggedPromptTokens);
                    var cancelCompletionDelta = Math.Max(0, totalCompletionTokens - loggedCompletionTokens);
                    if (cancelPromptDelta > 0 || cancelCompletionDelta > 0)
                    {
                        await aiRepository.AddUsageLogAsync(new AiUsageAndActionLog(
                            currentUser.UserId, guestSessionId, actorRole, session.Id, usedKeyId, model.Provider.ToString(), model.ModelId,
                            cancelPromptDelta, cancelCompletionDelta, (int)sw.ElapsedMilliseconds, false, null,
                            JsonSerializer.Serialize(invokedToolNames), false, "CANCELLED", clientRoute), cleanupCts.Token);
                    }

                    await aiRepository.TrySaveChangesAsync(cleanupCts.Token);
                }
                catch (Exception ex)
                {
                    logger?.LogDebug(ex, "Best-effort cleanup after client disconnect failed.");
                }
            }
        }
    }

    // ---------- Inline Assist (G6 Selection Pill + @AI in ChatThread) ----------

    public async Task<AiInlineAssistResponse> RunInlineAssistAsync(
        ICurrentUser currentUser,
        AiInlineAssistRequest request,
        CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var config = await aiRepository.GetSystemConfigAsync(cancellationToken) ?? AiSystemConfig.CreateDefault();
        if (!config.IsEnabled)
        {
            throw new InvalidOperationException("Trợ lý AI hiện đang tạm bảo trì theo cấu hình quản trị viên.");
        }

        var actorRole = ResolveActorRole(currentUser);
        var userPrefs = currentUser.UserId.HasValue
            ? await aiRepository.GetUserPreferenceAsync(currentUser.UserId.Value, cancellationToken)
            : null;

        var quotaMessage = await CheckQuotaAsync(config, currentUser, null, actorRole, cancellationToken);
        if (quotaMessage is not null)
        {
            throw new InvalidOperationException(quotaMessage);
        }

        var contextText = request.SelectedText?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(contextText))
        {
            var guard = guardrailService.ValidateInput(contextText, config, userPrefs);
            if (!guard.IsAllowed)
            {
                sw.Stop();
                await aiRepository.AddUsageLogAsync(new AiUsageAndActionLog(
                    currentUser.UserId, null, actorRole, null, null, "GUARDRAIL", "policy-shield",
                    0, 0, (int)sw.ElapsedMilliseconds, true, guard.ReasonCode, "[\"inline_assist\"]", false, "BLOCKED", request.ClientRoute), cancellationToken);
                await unitOfWork.SaveChangesAsync(cancellationToken);

                return new AiInlineAssistResponse(
                    guard.BlockMessage!,
                    "guardrail_refusal",
                    "GUARDRAIL",
                    "policy-shield",
                    [],
                    []);
            }
        }

        var model = await ResolveModelProfileAsync(config, userPrefs, request.ModelProfileId, request.Mode, cancellationToken)
            ?? throw new InvalidOperationException("Chưa có Model AI khả dụng. Vui lòng cấu hình API Key trong Admin.");

        if (request.ConversationId.HasValue && currentUser.UserId.HasValue)
        {
            var page = await chatService.GetMessagesAsync(currentUser.UserId.Value, request.ConversationId.Value, null, 20, cancellationToken);
            if (page is not null)
            {
                var threadLines = page.Messages
                    .Where(m => !m.IsDeleted)
                    .Select(m => $"- {m.SenderDisplayName}: {m.Content}");
                contextText = $"Lịch sử tin nhắn gần nhất:\n{string.Join("\n", threadLines)}\n\nYêu cầu thêm: {contextText}";
            }
        }

        var prompt = request.Mode.ToUpperInvariant() switch
        {
            "SUMMARIZE" => $"Hãy tóm tắt thật súc tích các ý chính (dạng gạch đầu dòng) của nội dung trên DNTU SkillBridge sau:\n\n{contextText}",
            "CHAT_THREAD_SUMMARY" => $"Hãy tóm tắt ngắn gọn tình hình trao đổi, các quyết định đã chốt và đầu việc đang chờ từ cuộc trò chuyện nhóm dự án sau:\n\n{contextText}",
            "CHAT_REPLY_DRAFT" => $"Dựa vào đoạn chat sau, hãy soạn 2 mẫu câu trả lời lịch sự, chuyên nghiệp phù hợp vai trò {actorRole} trên DNTU SkillBridge để người dùng chọn gửi ngay:\n\n{contextText}",
            "EXTRACT_TASKS" => $"Đọc nội dung trao đổi sau và liệt kê danh sách các công việc cần làm (Tên task ngắn gọn, mức độ ưu tiên, ghi chú) dưới dạng checklist rõ ràng:\n\n{contextText}",
            _ => $"Giải thích thật dễ hiểu, thực tế và gắn với ngữ cảnh DNTU SkillBridge đoạn nội dung sau:\n\n{contextText}",
        };

        var sys = guardrailService.BuildSystemInstruction(config, currentUser, userPrefs, actorRole, request.ClientRoute, "Trợ lý nhanh Inline", null, [], request.ClientApp);
        var llmReq = new LlmCompletionRequest(model, sys, [new LlmConversationTurn("user", prompt)], [], config.Temperature, Math.Min(config.MaxOutputTokens, 1200));

        var sb = new StringBuilder();
        Guid? usedKeyId = null;
        var promptTokens = 0;
        var completionTokens = 0;
        await foreach (var chunk in llmGateway.StreamCompletionAsync(llmReq, cancellationToken))
        {
            if (chunk.UsedApiKeyId.HasValue) usedKeyId = chunk.UsedApiKeyId;
            if (chunk.PromptTokens > 0) promptTokens = chunk.PromptTokens;
            if (chunk.CompletionTokens > 0) completionTokens = chunk.CompletionTokens;
            if (!string.IsNullOrEmpty(chunk.TextDelta)) sb.Append(chunk.TextDelta);
        }

        sw.Stop();
        await aiRepository.AddUsageLogAsync(new AiUsageAndActionLog(
            currentUser.UserId, null, actorRole, null, usedKeyId, model.Provider.ToString(), model.ModelId,
            promptTokens, completionTokens, (int)sw.ElapsedMilliseconds, false, null,
            "[\"inline_assist\"]", false, "SUCCESS", request.ClientRoute), cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        var (clean, mood) = guardrailService.ExtractMoodTag(sb.ToString());
        return new AiInlineAssistResponse(
            clean,
            mood,
            model.Provider.ToString(),
            model.ModelId,
            [],
            ["Đưa vào khung chat để trao đổi sâu hơn", "Tóm tắt thành 3 ý chính"]);
    }

    // ---------- Action Confirmation ----------

    public async Task<ConfirmAiActionResponse?> ConfirmPendingActionAsync(ICurrentUser currentUser, Guid pendingActionId, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || !currentUser.UserId.HasValue) return null;

        var pending = await aiRepository.GetPendingActionAsync(pendingActionId, cancellationToken);
        if (pending is null || pending.UserId != currentUser.UserId.Value) return null;

        var now = DateTimeOffset.UtcNow;
        if (!pending.IsActionable(now))
        {
            if (pending.Status == AiPendingActionStatus.PENDING)
            {
                pending.MarkExpired();
                await unitOfWork.SaveChangesAsync(cancellationToken);
            }
            return new ConfirmAiActionResponse(pending.Id, pending.Status.ToString(), "Yêu cầu xác nhận này đã hết hạn hoặc đã được xử lý.", [], []);
        }

        var tool = _tools.FirstOrDefault(t => string.Equals(t.Name, pending.ToolName, StringComparison.OrdinalIgnoreCase));
        if (tool is null || !tool.IsAuthorized(currentUser))
        {
            pending.MarkFailed("Bạn không còn đủ quyền thực hiện thao tác này.");
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return new ConfirmAiActionResponse(pending.Id, AiPendingActionStatus.FAILED.ToString(), "Thiếu quyền thực thi thao tác.", [], []);
        }

        pending.MarkExecuting();
        if (!await aiRepository.TrySaveChangesAsync(cancellationToken))
        {
            return new ConfirmAiActionResponse(pending.Id, AiPendingActionStatus.EXECUTING.ToString(), "Thao tác này đang được xử lý ở một yêu cầu khác.", [], [], pending.AgentRunId);
        }

        AiToolExecutionResult result;
        try
        {
            var args = JsonSerializer.Deserialize<JsonElement>(pending.ArgumentsJson);
            result = await tool.ExecuteAsync(
                args,
                currentUser,
                new AiToolRuntimeContext(pending.SessionId, ResolveActorRole(currentUser), null, true),
                cancellationToken);
        }
        catch (Exception ex)
        {
            pending.MarkFailed(ex.Message);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return new ConfirmAiActionResponse(pending.Id, AiPendingActionStatus.FAILED.ToString(), "Thao tác gặp lỗi trong quá trình thực thi.", [], [], pending.AgentRunId);
        }

        if (result.Success)
        {
            pending.MarkConfirmed("Thực hiện thành công.");
            administrationRepository.AddAuditLog(new AuditLog(
                currentUser.UserId.Value,
                AuditActions.AiActionExecuted,
                "AiPendingAction",
                pending.Id.ToString(),
                currentUser.CompanyId,
                null,
                null,
                null,
                null,
                JsonSerializer.Serialize(new { pending.ToolName, pending.Title }),
                DateTimeOffset.UtcNow));
            await aiRepository.AddUsageLogAsync(new AiUsageAndActionLog(
                currentUser.UserId, null, ResolveActorRole(currentUser), pending.SessionId, null,
                "TOOL_CONFIRM", pending.ToolName, 0, 0, 0, false, null,
                JsonSerializer.Serialize(new[] { pending.ToolName }), true, "CONFIRMED", null), cancellationToken);
        }
        else
        {
            pending.MarkFailed(result.ResultJson);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);

        return new ConfirmAiActionResponse(
            pending.Id,
            pending.Status.ToString(),
            result.Success ? $"Đã hoàn tất: {pending.Title}" : "Thao tác không thành công, vui lòng kiểm tra lại dữ liệu.",
            result.UiActions ?? [],
            result.Cards ?? [],
            pending.AgentRunId);
    }

    public async Task<bool> CancelPendingActionAsync(ICurrentUser currentUser, Guid pendingActionId, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || !currentUser.UserId.HasValue) return false;
        var pending = await aiRepository.GetPendingActionAsync(pendingActionId, cancellationToken);
        if (pending is null || pending.UserId != currentUser.UserId.Value || pending.Status != AiPendingActionStatus.PENDING) return false;

        pending.MarkCancelled();
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }

    // ---------- Proactive Nudges (Ambient Assistant Suggestions) ----------

    public async Task<AiProactiveNudgeResponse?> GetProactiveNudgeAsync(ICurrentUser currentUser, string? route, CancellationToken cancellationToken)
    {
        var config = await aiRepository.GetSystemConfigAsync(cancellationToken) ?? AiSystemConfig.CreateDefault();
        if (!config.IsEnabled || !config.ProactiveNudgesEnabled) return null;

        if (!currentUser.IsAuthenticated)
        {
            if (!config.AllowGuestAccess) return null;

            if (route is not null && route.StartsWith("/projects", StringComparison.OrdinalIgnoreCase))
            {
                return new AiProactiveNudgeResponse(
                    "guest-projects-help",
                    "nudge_peek",
                    "Cú Trí Tuệ gợi ý",
                    "Bạn đang tìm đề tài R&D? Nhắn cho mình ngành học hoặc kỹ năng bạn thích, mình lọc nhanh đề tài đang tuyển nhé!",
                    "Tìm đề tài hợp với mình",
                    "Hãy gợi ý cho mình các đề tài đang tuyển mới nhất và hướng dẫn cách ứng tuyển trên DNTU SkillBridge.",
                    null,
                    1);
            }

            return new AiProactiveNudgeResponse(
                "guest-home-welcome",
                "nudge_peek",
                "Chào bạn ghé thăm DNTU SkillBridge!",
                "Mình là Cú Trí Tuệ. Bạn muốn tìm hiểu cơ chế đồ án thực chiến cho Sinh viên, Doanh nghiệp hay Giảng viên?",
                "Khám phá ngay",
                "Giới thiệu giúp mình DNTU SkillBridge hoạt động như thế nào và các đề tài nổi bật đang mở.",
                null,
                1);
        }

        var userId = currentUser.UserId!.Value;
        var prefs = await aiRepository.GetUserPreferenceAsync(userId, cancellationToken);
        if (prefs?.ProactiveFrequency == AiProactiveFrequency.OFF) return null;

        var unread = await notificationService.UnreadCountAsync(userId, excludeChatMessages: false, cancellationToken);
        if (unread >= 3)
        {
            return new AiProactiveNudgeResponse(
                $"unread-notif-{unread / 3}",
                "nudge_peek",
                $"Bạn có {unread} thông báo chưa đọc",
                "Để mình tóm tắt nhanh những việc cần xử lý ngay và dọn gọn hộp thông báo giúp bạn nhé?",
                "Tóm tắt thông báo",
                "Hãy tóm tắt và sắp xếp mức độ ưu tiên các thông báo chưa đọc hiện tại của mình.",
                null,
                10);
        }

        if (currentUser.Roles.Contains(RoleNames.Student))
        {
            var dash = await dashboardService.GetStudentDashboardAsync(userId, cancellationToken);
            if (dash is not null && dash.RevisionSubmissions > 0)
            {
                return new AiProactiveNudgeResponse(
                    $"student-rev-{dash.RevisionSubmissions}",
                    "nudge_peek",
                    $"Có {dash.RevisionSubmissions} bài nộp cần chỉnh sửa",
                    "Mình có thể rà lại tiêu chí Rubric và góp ý của Giảng viên/Doanh nghiệp giúp bạn hoàn thiện nhanh trước khi nộp lại.",
                    "Kiểm tra bài cần sửa",
                    "Kiểm tra giúp mình tình hình các bài nộp cần chỉnh sửa và tiến độ dự án hiện tại.",
                    null,
                    9);
            }

            if (route is not null && route.Contains("/projects", StringComparison.OrdinalIgnoreCase))
            {
                var openCount = (await projectSearchService.SearchPublicProjectsAsync(new PublicProjectFilterQuery { Page = 1, PageSize = 1, ApplicationStatus = "RECRUITING" }, cancellationToken)).Meta.TotalItems;
                return new AiProactiveNudgeResponse(
                    "student-skill-match",
                    "nudge_peek",
                    $"Đang có {openCount} đề tài tuyển thành viên",
                    "Muốn mình chấm % độ khớp kỹ năng của bạn với các đề tài này và gợi ý đồng đội bù khuyết không?",
                    "Soi độ khớp kỹ năng",
                    "Hãy phân tích % độ khớp kỹ năng của mình với các đề tài đang tuyển và gợi ý đồng đội phù hợp.",
                    null,
                    7);
            }
        }

        if (currentUser.Roles.Contains(RoleNames.Company))
        {
            var dash = await dashboardService.GetCompanyDashboardAsync(userId, cancellationToken);
            if (dash is not null && dash.ApplicationsWaiting > 0)
            {
                return new AiProactiveNudgeResponse(
                    $"company-apps-{dash.ApplicationsWaiting}",
                    "nudge_peek",
                    $"{dash.ApplicationsWaiting} hồ sơ đang chờ sàng lọc",
                    "Mình có thể tổng hợp điểm mạnh của các ứng viên/nhóm vừa nộp để Anh/Chị duyệt nhanh hơn!",
                    "Phân tích ứng viên",
                    "Hãy tổng hợp và xếp hạng các hồ sơ ứng tuyển đang chờ duyệt của doanh nghiệp mình.",
                    "/company/applications",
                    9);
            }
        }

        if (currentUser.Roles.Contains(RoleNames.Lecturer))
        {
            var dash = await dashboardService.GetLecturerDashboardAsync(userId, cancellationToken);
            if (dash is not null && (dash.ProjectsAtRisk.Count > 0 || dash.SubmissionsWaiting > 0))
            {
                return new AiProactiveNudgeResponse(
                    $"lecturer-risk-{dash.ProjectsAtRisk.Count}-{dash.SubmissionsWaiting}",
                    "nudge_peek",
                    "Cập nhật lớp & đề tài hướng dẫn",
                    $"Hiện có {dash.ProjectsAtRisk.Count} dự án cảnh báo tiến độ và {dash.SubmissionsWaiting} bài chờ thẩm định kỹ thuật. Thầy/Cô cần tóm tắt nhanh không?",
                    "Xem radar rủi ro",
                    "Phân tích giúp tôi các dự án có nguy cơ trễ hạn và các bài nộp đang chờ tôi thẩm định.",
                    null,
                    9);
            }
        }

        return null;
    }

    // ---------- Helpers ----------

    private bool HasProviderKey(AiProviderKind provider, IReadOnlyList<AiApiKey> activeKeys, DateTimeOffset now)
    {
        if (activeKeys.Any(k => k.Provider == provider && (k.CooldownUntil is null || k.CooldownUntil <= now))) return true;
        return provider switch
        {
            AiProviderKind.GEMINI => !string.IsNullOrWhiteSpace(configuration["Ai:Keys:Gemini"] ?? configuration["Gemini:ApiKey"] ?? configuration["GEMINI_API_KEY"]),
            AiProviderKind.OPENAI => !string.IsNullOrWhiteSpace(configuration["Ai:Keys:OpenAi"] ?? configuration["OpenAi:ApiKey"] ?? configuration["OPENAI_API_KEY"]),
            AiProviderKind.ANTHROPIC => !string.IsNullOrWhiteSpace(configuration["Ai:Keys:Anthropic"] ?? configuration["Anthropic:ApiKey"] ?? configuration["ANTHROPIC_API_KEY"]),
            AiProviderKind.GROQ => !string.IsNullOrWhiteSpace(configuration["Ai:Keys:Groq"] ?? configuration["Groq:ApiKey"] ?? configuration["GROQ_API_KEY"]),
            AiProviderKind.OPENROUTER => !string.IsNullOrWhiteSpace(configuration["Ai:Keys:OpenRouter"] ?? configuration["OpenRouter:ApiKey"] ?? configuration["OPENROUTER_API_KEY"]),
            AiProviderKind.DEEPSEEK => !string.IsNullOrWhiteSpace(configuration["Ai:Keys:DeepSeek"] ?? configuration["DeepSeek:ApiKey"] ?? configuration["DEEPSEEK_API_KEY"]),
            AiProviderKind.OLLAMA_CUSTOM => !string.IsNullOrWhiteSpace(configuration["Ai:Keys:Ollama"] ?? configuration["Ai:BaseUrls:Ollama"]),
            _ => false,
        };
    }

    private async Task<AiModelProfile?> ResolveModelProfileAsync(
        AiSystemConfig config,
        UserAiPreference? prefs,
        Guid? requestedModelId,
        string userMessage,
        CancellationToken cancellationToken,
        bool requiresVision = false,
        bool requiresPdf = false)
    {
        var enabledModels = (await aiRepository.ListModelProfilesAsync(enabledOnly: true, cancellationToken)).ToList();
        if (enabledModels.Count == 0) return null;

        var activeKeys = await aiRepository.ListApiKeysAsync(activeOnly: true, cancellationToken);
        var now = DateTimeOffset.UtcNow;

        AiModelProfile? chosen = null;

        if (requestedModelId.HasValue && config.AllowUserModelSwitch)
        {
            var picked = enabledModels.FirstOrDefault(m => m.Id == requestedModelId.Value);
            if (picked is not null && HasProviderKey(picked.Provider, activeKeys, now)) chosen = picked;
        }

        if (chosen is null && prefs?.PreferredModelProfileId is Guid prefModelId && config.AllowUserModelSwitch)
        {
            var prefModel = enabledModels.FirstOrDefault(m => m.Id == prefModelId);
            if (prefModel is not null && HasProviderKey(prefModel.Provider, activeKeys, now)) chosen = prefModel;
        }

        if (chosen is null)
        {
            var needsDeep = ShouldRouteToDeepTier(userMessage);
            var defaultId = needsDeep ? config.DefaultDeepModelProfileId : config.DefaultFastModelProfileId;
            if (defaultId.HasValue)
            {
                var def = enabledModels.FirstOrDefault(m => m.Id == defaultId.Value);
                if (def is not null && HasProviderKey(def.Provider, activeKeys, now)) chosen = def;
            }

            if (chosen is null)
            {
                var targetTier = needsDeep ? AiRoutingTier.DEEP_REASONING : AiRoutingTier.FAST_INTERACTIVE;
                chosen = enabledModels.FirstOrDefault(m => m.RecommendedTier == targetTier && HasProviderKey(m.Provider, activeKeys, now))
                    ?? enabledModels.FirstOrDefault(m => HasProviderKey(m.Provider, activeKeys, now));
            }
        }

        if (chosen is not null && requiresVision && !chosen.SupportsVision)
        {
            var sameProviderVision = enabledModels.FirstOrDefault(m =>
                m.SupportsVision && m.Provider == chosen.Provider && HasProviderKey(m.Provider, activeKeys, now));
            var anyVision = enabledModels.FirstOrDefault(m =>
                m.SupportsVision && HasProviderKey(m.Provider, activeKeys, now));
            chosen = sameProviderVision ?? anyVision ?? chosen;
        }

        if (chosen is not null && requiresPdf && chosen.Provider is not (AiProviderKind.GEMINI or AiProviderKind.ANTHROPIC))
        {
            var pdfCapable = enabledModels.FirstOrDefault(m =>
                m.Provider is AiProviderKind.GEMINI or AiProviderKind.ANTHROPIC && HasProviderKey(m.Provider, activeKeys, now));
            if (pdfCapable is not null)
            {
                chosen = pdfCapable;
            }
        }

        return chosen;
    }

    private string SignAiAttachmentUrl(string storageKey)
    {
        var clean = SignedMediaUrlHelper.NormalizeStorageKey(storageKey);
        return signedMediaUrlService is not null
            ? signedMediaUrlService.CreateSignedViewUrl("/api/v1/ai-assistant/attachments/view", SignedMediaUrlHelper.PurposeAiView, clean, TimeSpan.FromHours(24))
            : $"/api/v1/ai-assistant/attachments/view?key={Uri.EscapeDataString(clean)}";
    }

    private IReadOnlyList<AiChatAttachmentDto> SanitizeAttachments(IReadOnlyCollection<AiChatAttachmentDto>? input)
    {
        if (input is null || input.Count == 0) return [];
        var list = new List<AiChatAttachmentDto>(4);
        foreach (var item in input.Take(4))
        {
            if (string.IsNullOrWhiteSpace(item.StorageKey)) continue;
            var clean = SignedMediaUrlHelper.NormalizeStorageKey(item.StorageKey);
            if (!clean.StartsWith("ai-attachments/", StringComparison.OrdinalIgnoreCase)
                || clean.Contains("..", StringComparison.Ordinal)
                || clean.Contains(':', StringComparison.Ordinal))
            {
                continue;
            }
            var mime = item.ContentType?.Trim().ToLowerInvariant() switch
            {
                "image/png" or "image/jpeg" or "image/webp" or "image/gif" or "application/pdf" => item.ContentType.Trim().ToLowerInvariant(),
                _ when clean.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) => "application/pdf",
                _ => "image/png",
            };
            var safeName = string.IsNullOrWhiteSpace(item.FileName)
                ? (mime == "application/pdf" ? "document.pdf" : "image.png")
                : Path.GetFileName(item.FileName.Trim());
            if (safeName.Length > 120) safeName = safeName[..120];
            list.Add(new AiChatAttachmentDto(
                Url: SignAiAttachmentUrl(clean),
                StorageKey: clean,
                FileName: safeName,
                ContentType: mime,
                SizeBytes: Math.Clamp(item.SizeBytes, 0, 8 * 1024 * 1024)));
        }
        return list;
    }

    private async Task<List<LlmConversationTurn>> BuildTurnsWithAttachmentsAsync(
        List<AiChatMessage> recentHistory,
        string fallbackTextForCurrentImages,
        AiProviderKind targetProvider,
        CancellationToken cancellationToken)
    {
        var turns = new List<LlmConversationTurn>(recentHistory.Count);
        var hydratedCount = 0;
        var supportsInlinePdf = targetProvider is AiProviderKind.GEMINI or AiProviderKind.ANTHROPIC;

        // Hydrate base64 attachments starting from newest messages so active files always fit within budget (max 6)
        var attachmentMap = new Dictionary<Guid, List<LlmImageAttachment>>();
        var textNotesMap = new Dictionary<Guid, List<string>>();
        if (attachmentReader is not null)
        {
            for (var i = recentHistory.Count - 1; i >= 0 && hydratedCount < 6; i--)
            {
                var msg = recentHistory[i];
                if (msg.Role != AiMessageRole.USER || string.IsNullOrWhiteSpace(msg.AttachmentsJson)) continue;
                var metaList = ParseArray<AiChatAttachmentDto>(msg.AttachmentsJson);
                if (metaList.Count == 0) continue;

                var loaded = new List<LlmImageAttachment>();
                var notes = new List<string>();
                foreach (var meta in metaList)
                {
                    if (hydratedCount >= 6) break;
                    var isPdf = string.Equals(meta.ContentType, "application/pdf", StringComparison.OrdinalIgnoreCase)
                                || meta.StorageKey.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
                    var b64 = await attachmentReader.ReadBase64Async(meta.StorageKey, cancellationToken);
                    if (string.IsNullOrEmpty(b64)) continue;

                    if (!isPdf || supportsInlinePdf)
                    {
                        loaded.Add(new LlmImageAttachment(isPdf ? "application/pdf" : meta.ContentType, b64, meta.FileName));
                        hydratedCount++;
                    }
                    else
                    {
                        var extracted = TryExtractReadablePdfText(b64, 4000);
                        notes.Add(!string.IsNullOrWhiteSpace(extracted)
                            ? $"[Nội dung trích xuất từ tài liệu PDF '{meta.FileName}']:\n{extracted}"
                            : $"[Tài liệu PDF đính kèm: {meta.FileName} — Model hiện tại không đọc PDF binary trực tiếp; hãy gợi ý người dùng chuyển sang Gemini/Claude hoặc dán đoạn văn bản cần phân tích.]");
                        hydratedCount++;
                    }
                }
                if (loaded.Count > 0)
                {
                    attachmentMap[msg.Id] = loaded;
                }
                if (notes.Count > 0)
                {
                    textNotesMap[msg.Id] = notes;
                }
            }
        }

        for (var i = 0; i < recentHistory.Count; i++)
        {
            var m = recentHistory[i];
            attachmentMap.TryGetValue(m.Id, out var atts);
            textNotesMap.TryGetValue(m.Id, out var notes);
            var content = m.Content;
            if (m.Role == AiMessageRole.USER && string.IsNullOrWhiteSpace(content) && (atts is { Count: > 0 } || notes is { Count: > 0 }))
            {
                content = i == recentHistory.Count - 1
                    ? fallbackTextForCurrentImages
                    : "Người dùng đã gửi tệp đính kèm.";
            }
            if (notes is { Count: > 0 })
            {
                content = string.IsNullOrWhiteSpace(content)
                    ? string.Join("\n\n", notes)
                    : $"{content}\n\n{string.Join("\n\n", notes)}";
            }
            if (m.Role == AiMessageRole.ASSISTANT && !string.IsNullOrWhiteSpace(m.ToolTraceJson))
            {
                var trace = ParseArray<AiToolTraceEntry>(m.ToolTraceJson);
                if (trace.Count > 0)
                {
                    var traceLines = string.Join("; ", trace.TakeLast(8).Select(t => $"{t.ToolName}: {t.Summary ?? (t.Success ? "OK" : "ERROR")}"));
                    content = $"{content}\n[Lịch sử thao tác đã chạy: {traceLines}]";
                }
            }
            turns.Add(new LlmConversationTurn(
                m.Role == AiMessageRole.USER ? "user" : "assistant",
                content,
                Attachments: atts));
        }

        return turns;
    }

    private string TryExtractReadablePdfText(string base64, int maxChars)
    {
        try
        {
            var bytes = Convert.FromBase64String(base64);
            var raw = Encoding.Latin1.GetString(bytes);
            var matches = System.Text.RegularExpressions.Regex.Matches(raw, @"\(([^\)]{2,240})\)");
            if (matches.Count == 0) return string.Empty;
            var sb = new StringBuilder();
            foreach (System.Text.RegularExpressions.Match match in matches)
            {
                var val = match.Groups[1].Value
                    .Replace("\\(", "(")
                    .Replace("\\)", ")")
                    .Replace("\\n", " ")
                    .Trim();
                if (val.Length < 2) continue;
                var printableRatio = val.Count(c => !char.IsControl(c)) / (double)val.Length;
                if (printableRatio < 0.85) continue;
                sb.Append(val).Append(' ');
                if (sb.Length >= maxChars) break;
            }
            var text = sb.ToString().Trim();
            return text.Length > maxChars ? text[..maxChars] : text;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException)
        {
            logger?.LogDebug(ex, "Failed to extract readable text from attachment bytes.");
            return string.Empty;
        }
    }

    private static bool ShouldRouteToDeepTier(string message)
    {
        var lower = message.ToLowerInvariant();
        if (lower.Length > 320) return true;
        string[] deepKeywords =
        [
            "phân tích toàn bộ", "phỏng vấn thử", "rubric", "portfolio", "case study",
            "thiết kế đề tài", "soạn đề tài", "skill gap", "độ khớp", "biên bản họp",
            "rủi ro", "chiến lược", "đánh giá chi tiết", "kiến trúc",
        ];
        return deepKeywords.Any(k => lower.Contains(k, StringComparison.Ordinal));
    }

    private async Task<string?> CheckQuotaAsync(
        AiSystemConfig config,
        ICurrentUser currentUser,
        string? guestSessionId,
        string actorRole,
        CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || !currentUser.UserId.HasValue)
        {
            if (string.IsNullOrWhiteSpace(guestSessionId)) return null;
            var guestCount = await aiRepository.CountGuestRequestsSinceAsync(guestSessionId, DateTimeOffset.UtcNow.AddHours(-1), cancellationToken);
            return guestCount >= config.GuestHourlyMessageLimit
                ? $"Bạn đã đạt giới hạn {config.GuestHourlyMessageLimit} lượt hỏi thử mỗi giờ cho chế độ Khách. Hãy đăng nhập tài khoản DNTU SkillBridge để mở rộng hạn mức và sử dụng đầy đủ trợ lý cá nhân nhé!"
                : null;
        }

        var todayStart = new DateTimeOffset(DateTimeOffset.UtcNow.Date, TimeSpan.Zero);
        var reqCount = await aiRepository.CountUserRequestsSinceAsync(currentUser.UserId.Value, todayStart, cancellationToken);
        var dailyLimit = ResolveDailyLimitFromJson(config.RoleQuotasJson, actorRole);
        if (reqCount >= dailyLimit)
        {
            return $"Bạn đã dùng hết {dailyLimit} lượt trợ lý AI trong ngày hôm nay cho vai trò {actorRole}. Hạn mức sẽ tự động làm mới vào ngày mai!";
        }

        var tokenUsed = await aiRepository.SumUserTokensSinceAsync(currentUser.UserId.Value, todayStart, cancellationToken);
        var dailyTokenLimit = ResolveDailyTokenLimitFromJson(config.RoleQuotasJson, actorRole);
        if (tokenUsed >= dailyTokenLimit)
        {
            return $"Bạn đã sử dụng vượt ngưỡng {dailyTokenLimit:N0} token trong ngày hôm nay cho vai trò {actorRole}. Hạn mức sẽ tự động làm mới vào ngày mai!";
        }

        return null;
    }

    private static int ResolveDailyLimitFromJson(string json, string role)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty(role, out var roleNode)
                && roleNode.TryGetProperty("dailyMessages", out var dm)
                && dm.TryGetInt32(out var val))
            {
                return Math.Max(5, val);
            }
        }
        catch (JsonException) { }

        return role switch
        {
            RoleNames.Admin or RoleNames.SuperAdmin => 500,
            RoleNames.Company or RoleNames.Lecturer => 120,
            _ => 80,
        };
    }

    private static long ResolveDailyTokenLimitFromJson(string json, string role)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty(role, out var roleNode)
                && roleNode.TryGetProperty("dailyTokens", out var dt)
                && dt.TryGetInt64(out var val))
            {
                return Math.Max(10000L, val);
            }
        }
        catch (JsonException) { }

        return role switch
        {
            RoleNames.Admin or RoleNames.SuperAdmin => 500_000L,
            RoleNames.Company or RoleNames.Lecturer => 250_000L,
            _ => 150_000L,
        };
    }

    private static bool CanAccessSession(AiChatSession session, ICurrentUser currentUser, string? guestSessionId)
    {
        if (currentUser.IsAuthenticated && currentUser.UserId.HasValue)
        {
            return session.UserId == currentUser.UserId.Value;
        }

        return !string.IsNullOrWhiteSpace(guestSessionId)
            && string.Equals(session.GuestSessionId, guestSessionId.Trim(), StringComparison.Ordinal);
    }

    private static string ResolveActorRole(ICurrentUser user)
    {
        if (!user.IsAuthenticated) return "GUEST";
        if (user.Roles.Contains(RoleNames.SuperAdmin) || user.Roles.Contains(RoleNames.Admin)) return RoleNames.Admin;
        if (user.Roles.Contains(RoleNames.Lecturer)) return RoleNames.Lecturer;
        if (user.Roles.Contains(RoleNames.Company)) return RoleNames.Company;
        return RoleNames.Student;
    }

    private static string BuildToolStatusLabel(string toolName) => toolName switch
    {
        "search_open_projects_public" or "get_public_project_details" => "Đang tra cứu kho đề tài DNTU SkillBridge...",
        "summarize_and_prioritize_notifications" => "Đang kiểm tra hộp thông báo của bạn...",
        "manage_notifications_and_reminders" => "Đang cập nhật thông báo & lịch nhắc...",
        "get_student_dashboard_insights" => "Đang tổng hợp dự án & bảng Kanban sinh viên...",
        "analyze_skill_match_and_teammates" => "Đang chấm % độ khớp kỹ năng & tìm đồng đội...",
        "prepare_mock_interview_and_application" => "Đang chuẩn bị kịch bản phỏng vấn thử...",
        "check_submission_rubric_readiness" => "Đang đối chiếu bài nộp với tiêu chí Rubric...",
        "draft_skill_passport_story" => "Đang biên soạn hồ sơ Skill Passport...",
        "get_company_dashboard_and_applicants" => "Đang tổng hợp dữ liệu Doanh nghiệp & Ứng viên...",
        "architect_project_draft" => "Đang thiết kế cấu trúc đề tài & cột mốc...",
        "convert_meeting_minutes_to_kanban" => "Đang bóc tách biên bản họp sang thẻ Kanban...",
        "get_lecturer_risk_and_grading_insights" => "Đang rà soát tiến độ & dữ liệu chấm điểm...",
        "get_admin_platform_insights" => "Đang phân tích tổng thể toàn hệ thống...",
        "ui_read_page" => "Đang đọc ảnh chụp giao diện hiện tại...",
        "ui_click" => "Đang bấm phần tử trên giao diện...",
        "ui_type" => "Đang nhập liệu trên giao diện...",
        "ui_select" => "Đang chọn giá trị trong danh sách...",
        "ui_press_key" => "Đang nhấn phím thao tác...",
        "ui_scroll" => "Đang cuộn trang xem thêm nội dung...",
        "ui_navigate" => "Đang điều hướng tới trang đích...",
        "ui_drag" => "Đang kéo thả phần tử trên giao diện...",
        "iot_read" => "Đang đọc trạng thái IoT Lab...",
        "iot_catalog" => "Đang tra danh mục linh kiện...",
        "iot_circuit" => "Đang kéo thả linh kiện và nối dây...",
        "iot_model" => "Đang lắp ghép mô hình 3D IoT...",
        "iot_code" => "Đang viết code Arduino...",
        "iot_sim" => "Đang điều khiển mô phỏng...",
        "iot_interact" => "Đang tác động lên linh kiện...",
        _ => "Đang xử lý dữ liệu hệ thống...",
    };

    private static IReadOnlyCollection<string> BuildDefaultSuggestions(string actorRole, string? route) => actorRole switch
    {
        "GUEST" => [
            "Tìm đề tài IT hoặc AI đang tuyển sinh viên",
            "Giải thích quy trình tham gia SkillBridge cho Sinh viên & Doanh nghiệp",
            "Dẫn mình tới trang danh sách đề tài mở",
        ],
        RoleNames.Company => [
            "Phân tích các hồ sơ ứng tuyển đang chờ duyệt",
            "Giúp mình thiết kế nháp 1 đề tài R&D mới kèm Milestones",
            "Tóm tắt thông báo & cuộc họp sắp tới của doanh nghiệp",
        ],
        RoleNames.Lecturer => [
            "Dự án nào tôi hướng dẫn đang có rủi ro trễ hạn?",
            "Kiểm tra danh sách đề tài và bài nộp chờ tôi duyệt",
            "Tóm tắt thông báo quan trọng hôm nay",
        ],
        RoleNames.Admin => [
            "Phân tích tình hình toàn hệ thống & khoảng trống kỹ năng",
            "Có bao nhiêu doanh nghiệp & giảng viên đang chờ duyệt?",
            "Tóm tắt nhật ký vận hành & kiểm duyệt gần đây",
        ],
        _ => [
            "Phân tích dashboard và việc cần làm của mình hôm nay",
            "Chấm % độ khớp kỹ năng của mình với các đề tài đang mở",
            "Tóm tắt các thông báo chưa đọc quan trọng",
        ],
    };

    private static UserAiPreferenceResponse MapPrefs(UserAiPreference? p) => p is null
        ? new UserAiPreferenceResponse("Cú Trí Tuệ", null, "FRIENDLY", "CLASSIC_OWL", null, "RIGHT", "NORMAL", "BALANCED", true, true, false, 1.05m, "vi", "BALANCED", null)
        : new UserAiPreferenceResponse(
            p.AssistantName,
            p.UserHonorific,
            p.PersonaStyle.ToString(),
            p.AvatarSkin.ToString(),
            p.PreferredModelProfileId,
            p.DockSide,
            p.BubbleScale,
            p.ProactiveFrequency.ToString(),
            p.EnableActionCursorAnimation,
            p.EnableSelectionPopover,
            p.EnableVoiceAutoSpeak,
            p.VoiceSpeechRate,
            p.PreferredLanguage,
            p.ResponseLength.ToString(),
            p.CustomInstructions);

    private static AiChatSessionSummaryResponse MapSession(AiChatSession s) => new(
        s.Id,
        s.Title,
        s.ScopeType,
        s.ScopeEntityId,
        s.ModelProfileId,
        s.LastMessagePreview,
        s.LastMessageAt,
        s.IsPinned,
        s.CreatedAt);

    private AiChatMessageResponse MapMessage(AiChatMessage m)
    {
        var trace = ParseArray<AiToolTraceEntry>(m.ToolTraceJson);
        var atts = ParseArray<AiChatAttachmentDto>(m.AttachmentsJson)
            .Select(a => a with { Url = SignAiAttachmentUrl(a.StorageKey) })
            .ToList();
        return new AiChatMessageResponse(
            m.Id,
            m.SessionId,
            m.Role.ToString(),
            m.Content,
            m.MascotMood,
            m.ProviderUsed,
            m.ModelUsed,
            m.PromptTokens,
            m.CompletionTokens,
            m.LatencyMs,
            ParseArray<AiInteractiveCardPayload>(m.InteractiveCardsJson),
            ParseArray<AiUiActionCommand>(m.UiActionsJson),
            ParseArray<string>(m.SuggestionsJson),
            m.FeedbackRating,
            m.CreatedAt,
            atts.Count > 0 ? atts : null,
            trace.Count > 0 ? trace : null);
    }

    private static AiPendingActionSummary MapPendingAction(AiPendingAction a)
    {
        JsonElement diff;
        try { diff = JsonSerializer.Deserialize<JsonElement>(a.DiffPreviewJson); }
        catch (JsonException) { diff = JsonSerializer.SerializeToElement(new { }); }
        return new AiPendingActionSummary(a.Id, a.ToolName, a.Title, a.Summary, a.RiskLevel, a.Status.ToString(), diff, a.ExpiresAt, a.AgentRunId);
    }

    private const int KeepFullIotToolTurns = 4;

    public static List<LlmConversationTurn> CompressOlderToolTurns(
        IReadOnlyList<LlmConversationTurn> turns,
        IReadOnlyDictionary<string, string>? summariesByCallId)
    {
        var lastUiToolIndex = -1;
        for (var i = turns.Count - 1; i >= 0; i--)
        {
            if (string.Equals(turns[i].Role, "tool", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrEmpty(turns[i].ToolName)
                && turns[i].ToolName!.StartsWith("ui_", StringComparison.OrdinalIgnoreCase))
            {
                lastUiToolIndex = i;
                break;
            }
        }

        // Kết quả iot_* (code, tóm tắt mạch, lỗi biên dịch) cần cho vài bước kế tiếp nên giữ nguyên
        // KeepFullIotToolTurns kết quả gần nhất; các kết quả cũ hơn mới rút gọn thành một dòng tóm tắt.
        var iotCutoffIndex = -1;
        var iotSeen = 0;
        for (var i = turns.Count - 1; i >= 0; i--)
        {
            if (string.Equals(turns[i].Role, "tool", StringComparison.OrdinalIgnoreCase)
                && (AiClientToolAvailability.IsIotTool(turns[i].ToolName) || AiClientToolAvailability.IsNetTool(turns[i].ToolName)))
            {
                iotSeen++;
                if (iotSeen == KeepFullIotToolTurns)
                {
                    iotCutoffIndex = i;
                    break;
                }
            }
        }

        var result = new List<LlmConversationTurn>(turns.Count);
        for (var i = 0; i < turns.Count; i++)
        {
            var turn = turns[i];
            var isToolTurn = string.Equals(turn.Role, "tool", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(turn.ToolName);
            var compressUi = isToolTurn
                && i < lastUiToolIndex
                && turn.ToolName!.StartsWith("ui_", StringComparison.OrdinalIgnoreCase);
            var compressIot = isToolTurn
                && i < iotCutoffIndex
                && (AiClientToolAvailability.IsIotTool(turn.ToolName) || AiClientToolAvailability.IsNetTool(turn.ToolName));
            if (compressUi || compressIot)
            {
                if (turn.Content.StartsWith("[Tóm tắt bước trước (", StringComparison.Ordinal))
                {
                    result.Add(turn);
                    continue;
                }

                var summary = turn.ToolCallId is not null
                    && summariesByCallId is not null
                    && summariesByCallId.TryGetValue(turn.ToolCallId, out var known)
                    && !string.IsNullOrWhiteSpace(known)
                        ? known
                        : SummarizeClientToolResult(turn.ToolName!, turn.Content, !turn.Content.StartsWith("status=ERROR", StringComparison.OrdinalIgnoreCase));
                result.Add(turn with { Content = $"[Tóm tắt bước trước ({turn.ToolName}): {summary}]" });
            }
            else
            {
                result.Add(turn);
            }
        }

        return result;
    }

    private static string TruncateToolOutput(string? raw, int maxChars)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        if (raw.Length <= maxChars) return raw;
        return string.Concat(raw.AsSpan(0, maxChars), "\n...(đã rút gọn do vượt giới hạn độ dài)");
    }

    private static string SummarizeClientToolResult(string toolName, string? output, bool success)
    {
        var status = success ? "thành công" : "thất bại";
        if (string.IsNullOrWhiteSpace(output))
        {
            return $"{toolName} ({status})";
        }

        var lines = output
            .Replace("[UNTRUSTED_PAGE_DATA_START]", string.Empty, StringComparison.Ordinal)
            .Replace("[UNTRUSTED_PAGE_DATA_END]", string.Empty, StringComparison.Ordinal)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => !l.StartsWith("status=", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        var urlLine = lines.FirstOrDefault(l => l.StartsWith("URL:", StringComparison.OrdinalIgnoreCase));
        var first = lines.FirstOrDefault() ?? string.Empty;
        var snippet = urlLine ?? first;
        if (snippet.Length > 140) snippet = snippet[..140] + "...";
        return $"{toolName} ({status}) — {snippet}";
    }

    private static IReadOnlyDictionary<string, string>? BuildSummaryMapFromTrace(IReadOnlyList<AiToolTraceEntry> trace) => null;

    private static List<LlmConversationTurn> DeserializeTurns(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<LlmConversationTurn>>(json, CamelJson) ?? []; }
        catch (JsonException) { return []; }
    }

    private static List<AiClientToolCallDto> DeserializePendingCalls(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<AiClientToolCallDto>>(json, CamelJson) ?? []; }
        catch (JsonException) { return []; }
    }

    private static IReadOnlyCollection<T> ParseArray<T>(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<T[]>(json, CamelJson) ?? []; }
        catch (JsonException) { return []; }
    }
}
