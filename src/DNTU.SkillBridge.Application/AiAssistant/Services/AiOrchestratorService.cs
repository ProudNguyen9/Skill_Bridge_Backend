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

namespace DNTU.SkillBridge.Application.AiAssistant.Services;

public sealed record AiStreamEvent(string EventType, object Data);

public interface IAiOrchestratorService
{
    Task<AiBootstrapResponse> GetBootstrapAsync(ICurrentUser currentUser, CancellationToken cancellationToken);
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
    IAiAttachmentReader? attachmentReader = null) : IAiOrchestratorService
{
    private static readonly JsonSerializerOptions CamelJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly IReadOnlyList<IAiTool> _tools = tools.ToList();

    public async Task<AiBootstrapResponse> GetBootstrapAsync(ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        var config = await aiRepository.GetOrCreateSystemConfigAsync(cancellationToken);
        var models = await aiRepository.ListModelProfilesAsync(enabledOnly: true, cancellationToken);
        var activeKeys = await aiRepository.ListApiKeysAsync(activeOnly: true, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var hasAnyKey = models.Any(m => HasProviderKey(m.Provider, activeKeys, now));
        var prefs = currentUser.IsAuthenticated && currentUser.UserId.HasValue
            ? await aiRepository.GetOrCreateUserPreferenceAsync(currentUser.UserId.Value, cancellationToken)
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
            hasAnyKey);
    }

    public async Task<UserAiPreferenceResponse> GetPreferencesAsync(Guid userId, CancellationToken cancellationToken)
    {
        var pref = await aiRepository.GetOrCreateUserPreferenceAsync(userId, cancellationToken);
        return MapPrefs(pref);
    }

    public async Task<UserAiPreferenceResponse> UpdatePreferencesAsync(Guid userId, UpdateUserAiPreferenceRequest request, CancellationToken cancellationToken)
    {
        var pref = await aiRepository.GetOrCreateUserPreferenceAsync(userId, cancellationToken);
        Enum.TryParse<AiPersonaStyle>(request.PersonaStyle, true, out var persona);
        if (!Enum.IsDefined(persona)) persona = AiPersonaStyle.FRIENDLY;

        Enum.TryParse<AiAvatarSkin>(request.AvatarSkin, true, out var skin);
        if (!Enum.IsDefined(skin)) skin = AiAvatarSkin.CLASSIC_OWL;

        Enum.TryParse<AiProactiveFrequency>(request.ProactiveFrequency, true, out var freq);
        if (!Enum.IsDefined(freq)) freq = AiProactiveFrequency.BALANCED;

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
            request.PreferredLanguage);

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
        var session = await aiRepository.GetSessionAsync(sessionId, includeMessages: true, cancellationToken);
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
        var config = await aiRepository.GetOrCreateSystemConfigAsync(cancellationToken);

        var actorRole = ResolveActorRole(currentUser);
        var userPrefs = currentUser.IsAuthenticated && currentUser.UserId.HasValue
            ? await aiRepository.GetOrCreateUserPreferenceAsync(currentUser.UserId.Value, cancellationToken)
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
            var existing = await aiRepository.GetSessionAsync(request.SessionId.Value, includeMessages: true, cancellationToken);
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

        yield return new AiStreamEvent("session", new { session = MapSession(session) });

        // Persist User message (preserving optional sanitized image attachments)
        var sanitizedAttachments = SanitizeAttachments(request.Attachments);
        var hasImages = sanitizedAttachments.Count > 0;
        var rawMessageText = (request.Message ?? string.Empty).Trim();
        var effectiveInput = string.IsNullOrWhiteSpace(rawMessageText) && hasImages
            ? "Hãy xem và phân tích chi tiết hình ảnh đính kèm này trong ngữ cảnh DNTU SkillBridge."
            : rawMessageText;
        var attachmentsJson = hasImages ? JsonSerializer.Serialize(sanitizedAttachments) : null;

        var userMsg = new AiChatMessage(session.Id, AiMessageRole.USER, rawMessageText, attachmentsJson: attachmentsJson);
        await aiRepository.AddMessageAsync(userMsg, cancellationToken);
        var previewText = string.IsNullOrWhiteSpace(rawMessageText) ? "📷 Đính kèm hình ảnh" : rawMessageText;
        session.TouchMessage(previewText, DateTimeOffset.UtcNow, string.IsNullOrWhiteSpace(rawMessageText) ? "Phân tích hình ảnh" : rawMessageText);
        await unitOfWork.SaveChangesAsync(cancellationToken);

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

        // 4. Resolve Active Model & Authorized Tools (auto-upgrading to Vision model if images are attached)
        var model = await ResolveModelProfileAsync(config, userPrefs, request.ModelProfileId ?? session.ModelProfileId, effectiveInput, cancellationToken, requiresVision: hasImages);
        if (model is null)
        {
            yield return new AiStreamEvent("error", new { message = "Chưa có Model AI hoặc API Key nào sẵn sàng hoạt động. Quản trị viên vui lòng kiểm tra trang Cấu hình AI." });
            yield break;
        }

        if (request.ModelProfileId.HasValue && config.AllowUserModelSwitch && !hasImages)
        {
            session.AssignModel(model.Id);
        }

        var authorizedTools = _tools.Where(t => t.IsAuthorized(currentUser)).ToList();
        var toolDefinitions = authorizedTools.Select(t => new LlmToolDefinition(t.Name, t.Description, t.ParameterSchema)).ToList();
        var systemInstruction = guardrailService.BuildSystemInstruction(
            config,
            currentUser,
            userPrefs,
            actorRole,
            request.ClientRoute,
            request.PageTitle,
            request.ContextSnapshotJson,
            authorizedTools.Select(t => t.Name).ToList());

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

        var turns = await BuildTurnsWithAttachmentsAsync(recentHistory, effectiveInput, cancellationToken);

        yield return new AiStreamEvent("mascot_state", new { state = "thinking", label = $"{userPrefs?.AssistantName ?? "Cú Trí Tuệ"} đang suy nghĩ ({model.DisplayName})..." });

        var collectedUiActions = new List<AiUiActionCommand>();
        var collectedCards = new List<AiInteractiveCardPayload>();
        var invokedToolNames = new List<string>();
        var finalText = new StringBuilder();
        var totalPromptTokens = 0;
        var totalCompletionTokens = 0;
        Guid? usedKeyId = null;
        var streamError = (string?)null;

        // Multi-turn Tool Calling Loop (max 4 rounds)
        for (var round = 0; round < 4; round++)
        {
            var llmReq = new LlmCompletionRequest(model, systemInstruction, turns, toolDefinitions, config.Temperature, config.MaxOutputTokens);
            var roundText = new StringBuilder();
            var roundTools = new List<LlmToolCallRequest>();
            var moodBuffer = new StringBuilder();
            var moodFlushed = false;
            var emittedSpeaking = false;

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
                    if (chunk.PromptTokens > 0) totalPromptTokens = chunk.PromptTokens;
                    if (chunk.CompletionTokens > 0) totalCompletionTokens = chunk.CompletionTokens;

                    if (!string.IsNullOrEmpty(chunk.TextDelta))
                    {
                        roundText.Append(chunk.TextDelta);
                        if (!moodFlushed)
                        {
                            moodBuffer.Append(chunk.TextDelta);
                            var current = moodBuffer.ToString();
                            var trimmedStart = current.TrimStart();
                            // Đợi nhận đủ thẻ [[MOOD:...]] ở đầu (kể cả khi LLM có khoảng trắng/xuống dòng đầu)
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
                if (round > 0 && finalText.Length > 0 && !char.IsWhiteSpace(finalText[^1]) && !char.IsWhiteSpace(roundText[0]))
                {
                    finalText.Append("\n\n");
                }
                finalText.Append(roundText);
            }

            if (roundTools.Count == 0)
            {
                break;
            }

            // Add assistant tool-call turn
            turns.Add(new LlmConversationTurn("assistant", roundText.ToString(), ToolCalls: roundTools));

            // Execute each requested tool with strict RBAC check
            foreach (var call in roundTools)
            {
                invokedToolNames.Add(call.Name);
                var tool = authorizedTools.FirstOrDefault(t => string.Equals(t.Name, call.Name, StringComparison.OrdinalIgnoreCase));
                if (tool is null)
                {
                    turns.Add(new LlmConversationTurn("tool", "{\"error\":\"Bạn không có quyền sử dụng công cụ này.\"}", call.CallId, call.Name));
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
                        preview.RiskLevel);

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
                            note = "Đã hiển thị thẻ xác nhận 1 chạm cho người dùng. Hãy giải thích ngắn gọn để người dùng bấm Thực hiện ngay hoặc Hủy.",
                        }),
                        call.CallId,
                        call.Name));
                    continue;
                }

                var execResult = await tool.ExecuteAsync(
                    call.Arguments,
                    currentUser,
                    new AiToolRuntimeContext(session.Id, actorRole, request.ClientRoute, config.EnableUiActionExecution),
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
            }
        }

        sw.Stop();
        if (streamError is not null)
        {
            await aiRepository.AddUsageLogAsync(new AiUsageAndActionLog(
                currentUser.UserId, guestSessionId, actorRole, session.Id, usedKeyId, model.Provider.ToString(), model.ModelId,
                totalPromptTokens, totalCompletionTokens, (int)sw.ElapsedMilliseconds, false, null,
                JsonSerializer.Serialize(invokedToolNames), false, "ERROR", request.ClientRoute), cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);

            yield return new AiStreamEvent("error", new { message = streamError });
            yield break;
        }

        var (finalClean, finalMood) = guardrailService.ExtractMoodTag(finalText.ToString());
        if (string.IsNullOrWhiteSpace(finalClean))
        {
            finalClean = "Mình đã kiểm tra thông tin hệ thống và chuẩn bị các bước hỗ trợ bên dưới cho bạn rồi nhé!";
        }

        if (collectedUiActions.Count > 0 || collectedCards.Any(c => c.CardType != "ACTION_CONFIRM"))
        {
            if (finalMood == "speaking") finalMood = "celebrating";
        }

        var suggestions = BuildDefaultSuggestions(actorRole, request.ClientRoute);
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
            JsonSerializer.Serialize(suggestions));

        await aiRepository.AddMessageAsync(assistantMsg, cancellationToken);
        session.TouchMessage(finalClean, DateTimeOffset.UtcNow);
        await aiRepository.AddUsageLogAsync(new AiUsageAndActionLog(
            currentUser.UserId, guestSessionId, actorRole, session.Id, usedKeyId, model.Provider.ToString(), model.ModelId,
            totalPromptTokens, totalCompletionTokens, (int)sw.ElapsedMilliseconds, false, null,
            JsonSerializer.Serialize(invokedToolNames), false, "SUCCESS", request.ClientRoute), cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        yield return new AiStreamEvent("mascot_state", new { state = finalMood, label = "Hoàn tất" });
        yield return new AiStreamEvent("suggestions", new { items = suggestions });
        yield return new AiStreamEvent("done", new { message = MapMessage(assistantMsg), session = MapSession(session) });
    }

    // ---------- Inline Assist (G6 Selection Pill + @AI in ChatThread) ----------

    public async Task<AiInlineAssistResponse> RunInlineAssistAsync(
        ICurrentUser currentUser,
        AiInlineAssistRequest request,
        CancellationToken cancellationToken)
    {
        var config = await aiRepository.GetOrCreateSystemConfigAsync(cancellationToken);
        if (!config.IsEnabled)
        {
            throw new InvalidOperationException("Trợ lý AI hiện đang tạm bảo trì theo cấu hình quản trị viên.");
        }

        var actorRole = ResolveActorRole(currentUser);
        var userPrefs = currentUser.UserId.HasValue
            ? await aiRepository.GetOrCreateUserPreferenceAsync(currentUser.UserId.Value, cancellationToken)
            : null;

        var model = await ResolveModelProfileAsync(config, userPrefs, request.ModelProfileId, request.Mode, cancellationToken)
            ?? throw new InvalidOperationException("Chưa có Model AI khả dụng. Vui lòng cấu hình API Key trong Admin.");

        var contextText = request.SelectedText?.Trim() ?? string.Empty;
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

        var sys = guardrailService.BuildSystemInstruction(config, currentUser, userPrefs, actorRole, request.ClientRoute, "Trợ lý nhanh Inline", null, []);
        var llmReq = new LlmCompletionRequest(model, sys, [new LlmConversationTurn("user", prompt)], [], config.Temperature, Math.Min(config.MaxOutputTokens, 1200));

        var sb = new StringBuilder();
        await foreach (var chunk in llmGateway.StreamCompletionAsync(llmReq, cancellationToken))
        {
            if (!string.IsNullOrEmpty(chunk.TextDelta)) sb.Append(chunk.TextDelta);
        }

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

        var args = JsonSerializer.Deserialize<JsonElement>(pending.ArgumentsJson);
        var result = await tool.ExecuteAsync(
            args,
            currentUser,
            new AiToolRuntimeContext(pending.SessionId, ResolveActorRole(currentUser), null, true),
            cancellationToken);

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
            result.Cards ?? []);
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
        var config = await aiRepository.GetOrCreateSystemConfigAsync(cancellationToken);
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
        var prefs = await aiRepository.GetOrCreateUserPreferenceAsync(userId, cancellationToken);
        if (prefs.ProactiveFrequency == AiProactiveFrequency.OFF) return null;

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
        bool requiresVision = false)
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

        return chosen;
    }

    private static IReadOnlyList<AiChatAttachmentDto> SanitizeAttachments(IReadOnlyCollection<AiChatAttachmentDto>? input)
    {
        if (input is null || input.Count == 0) return [];
        var list = new List<AiChatAttachmentDto>(4);
        foreach (var item in input.Take(4))
        {
            if (string.IsNullOrWhiteSpace(item.StorageKey)) continue;
            var clean = item.StorageKey.Trim().TrimStart('/').Replace('\\', '/');
            if (clean.StartsWith("uploads/", StringComparison.OrdinalIgnoreCase))
            {
                clean = clean["uploads/".Length..];
            }
            if (!clean.StartsWith("ai-attachments/", StringComparison.OrdinalIgnoreCase)
                || clean.Contains("..", StringComparison.Ordinal)
                || clean.Contains(':', StringComparison.Ordinal))
            {
                continue;
            }
            var mime = item.ContentType?.Trim().ToLowerInvariant() switch
            {
                "image/png" or "image/jpeg" or "image/webp" or "image/gif" => item.ContentType.Trim().ToLowerInvariant(),
                _ => "image/png",
            };
            var safeName = string.IsNullOrWhiteSpace(item.FileName) ? "image.png" : Path.GetFileName(item.FileName.Trim());
            if (safeName.Length > 120) safeName = safeName[..120];
            list.Add(new AiChatAttachmentDto(
                Url: $"/api/v1/ai-assistant/attachments/view?key={Uri.EscapeDataString(clean)}",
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
        CancellationToken cancellationToken)
    {
        var turns = new List<LlmConversationTurn>(recentHistory.Count);
        var hydratedImageCount = 0;

        // Hydrate base64 images starting from newest messages so active images always fit within budget (max 6)
        var imageMap = new Dictionary<Guid, List<LlmImageAttachment>>();
        if (attachmentReader is not null)
        {
            for (var i = recentHistory.Count - 1; i >= 0 && hydratedImageCount < 6; i--)
            {
                var msg = recentHistory[i];
                if (msg.Role != AiMessageRole.USER || string.IsNullOrWhiteSpace(msg.AttachmentsJson)) continue;
                var metaList = ParseArray<AiChatAttachmentDto>(msg.AttachmentsJson);
                if (metaList.Count == 0) continue;

                var loaded = new List<LlmImageAttachment>();
                foreach (var meta in metaList)
                {
                    if (hydratedImageCount >= 6) break;
                    var b64 = await attachmentReader.ReadBase64Async(meta.StorageKey, cancellationToken);
                    if (!string.IsNullOrEmpty(b64))
                    {
                        loaded.Add(new LlmImageAttachment(meta.ContentType, b64, meta.FileName));
                        hydratedImageCount++;
                    }
                }
                if (loaded.Count > 0)
                {
                    imageMap[msg.Id] = loaded;
                }
            }
        }

        for (var i = 0; i < recentHistory.Count; i++)
        {
            var m = recentHistory[i];
            imageMap.TryGetValue(m.Id, out var atts);
            var content = m.Content;
            if (m.Role == AiMessageRole.USER && string.IsNullOrWhiteSpace(content) && atts is { Count: > 0 })
            {
                content = i == recentHistory.Count - 1
                    ? fallbackTextForCurrentImages
                    : "Người dùng đã gửi hình ảnh đính kèm.";
            }
            turns.Add(new LlmConversationTurn(
                m.Role == AiMessageRole.USER ? "user" : "assistant",
                content,
                Attachments: atts));
        }

        return turns;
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
        catch { }

        return role switch
        {
            RoleNames.Admin or RoleNames.SuperAdmin => 500,
            RoleNames.Company or RoleNames.Lecturer => 120,
            _ => 80,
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
        ? new UserAiPreferenceResponse("Cú Trí Tuệ", null, "FRIENDLY", "CLASSIC_OWL", null, "RIGHT", "NORMAL", "BALANCED", true, true, false, 1.05m, "vi")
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
            p.PreferredLanguage);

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

    private static AiChatMessageResponse MapMessage(AiChatMessage m) => new(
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
        ParseArray<AiChatAttachmentDto>(m.AttachmentsJson));

    private static AiPendingActionSummary MapPendingAction(AiPendingAction a)
    {
        JsonElement diff;
        try { diff = JsonSerializer.Deserialize<JsonElement>(a.DiffPreviewJson); }
        catch { diff = JsonSerializer.SerializeToElement(new { }); }
        return new AiPendingActionSummary(a.Id, a.ToolName, a.Title, a.Summary, a.RiskLevel, a.Status.ToString(), diff, a.ExpiresAt);
    }

    private static IReadOnlyCollection<T> ParseArray<T>(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<T[]>(json) ?? []; }
        catch { return []; }
    }
}
