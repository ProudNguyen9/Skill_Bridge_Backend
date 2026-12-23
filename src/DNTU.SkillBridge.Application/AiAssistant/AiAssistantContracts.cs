using System.Text.Json;
using DNTU.SkillBridge.Domain.AiAssistant;

namespace DNTU.SkillBridge.Application.AiAssistant;

// ---------- Bootstrap & Preferences ----------

public sealed record AiSelectableModelResponse(
    Guid Id,
    string Provider,
    string ModelId,
    string DisplayName,
    string? Description,
    string? BadgeLabel,
    string RecommendedTier,
    bool SupportsToolCalling,
    bool SupportsVision);

public sealed record UserAiPreferenceResponse(
    string AssistantName,
    string? UserHonorific,
    string PersonaStyle,
    string AvatarSkin,
    Guid? PreferredModelProfileId,
    string DockSide,
    string BubbleScale,
    string ProactiveFrequency,
    bool EnableActionCursorAnimation,
    bool EnableSelectionPopover,
    bool EnableVoiceAutoSpeak,
    decimal VoiceSpeechRate,
    string PreferredLanguage,
    string ResponseLength = "BALANCED",
    string? CustomInstructions = null);

public sealed record UpdateUserAiPreferenceRequest(
    string AssistantName,
    string? UserHonorific,
    string PersonaStyle,
    string AvatarSkin,
    Guid? PreferredModelProfileId,
    string DockSide,
    string BubbleScale,
    string ProactiveFrequency,
    bool EnableActionCursorAnimation,
    bool EnableSelectionPopover,
    bool EnableVoiceAutoSpeak,
    decimal VoiceSpeechRate,
    string PreferredLanguage,
    string? ResponseLength = null,
    string? CustomInstructions = null);

public sealed record AiBootstrapResponse(
    bool IsEnabled,
    bool AllowGuestAccess,
    bool AllowUserModelSwitch,
    bool EnableUiActionExecution,
    bool ProactiveNudgesEnabled,
    int NudgeCooldownMinutes,
    string ActorRole,
    Guid? DefaultFastModelProfileId,
    Guid? DefaultDeepModelProfileId,
    IReadOnlyCollection<AiSelectableModelResponse> SelectableModels,
    UserAiPreferenceResponse Preferences,
    bool HasAnyActiveKey = false,
    bool EnableAgentUiControl = false,
    int MaxAgentSteps = 15,
    int AgentRunTokenBudget = 120000);

// ---------- Chat Sessions, Messages, Streaming & UI Actions ----------

public sealed record AiChatSessionSummaryResponse(
    Guid Id,
    string Title,
    string ScopeType,
    Guid? ScopeEntityId,
    Guid? ModelProfileId,
    string? LastMessagePreview,
    DateTimeOffset? LastMessageAt,
    bool IsPinned,
    DateTimeOffset CreatedAt);

public sealed record AiUiActionCommand(
    string ActionType, // NAVIGATE | HIGHLIGHT | CLICK | PREFILL_FORM | OPEN_BELL | SCROLL_TO | REFRESH_QUERY
    string? TargetRoute,
    string? Selector,
    string? Label,
    JsonElement? Payload = null,
    IReadOnlyCollection<string>? QueryKeysToInvalidate = null);

public sealed record AiInteractiveCardPayload(
    string CardType, // ACTION_CONFIRM | SKILL_MATCH | MOCK_INTERVIEW | KANBAN_BATCH | RUBRIC_READINESS | PORTFOLIO_DRAFT | NOTIFICATION_DIGEST | PROJECT_LIST
    string Title,
    string? Subtitle,
    JsonElement Data);

public sealed record AiPendingActionSummary(
    Guid Id,
    string ToolName,
    string Title,
    string Summary,
    string RiskLevel,
    string Status,
    JsonElement DiffPreview,
    DateTimeOffset ExpiresAt,
    Guid? AgentRunId = null);

public sealed record AiChatAttachmentDto(
    string Url,
    string StorageKey,
    string FileName,
    string ContentType,
    long SizeBytes);

public sealed record AiToolTraceEntry(
    int Step,
    string ToolName,
    string? Summary,
    bool Success,
    string? Route = null);

public sealed record AiChatMessageResponse(
    Guid Id,
    Guid SessionId,
    string Role,
    string Content,
    string? MascotMood,
    string? ProviderUsed,
    string? ModelUsed,
    int PromptTokens,
    int CompletionTokens,
    int LatencyMs,
    IReadOnlyCollection<AiInteractiveCardPayload> InteractiveCards,
    IReadOnlyCollection<AiUiActionCommand> UiActions,
    IReadOnlyCollection<string> Suggestions,
    int? FeedbackRating,
    DateTimeOffset CreatedAt,
    IReadOnlyCollection<AiChatAttachmentDto>? Attachments = null,
    IReadOnlyCollection<AiToolTraceEntry>? ToolTrace = null);

public sealed record AiClientToolCallDto(
    string CallId,
    string Name,
    JsonElement Arguments);

public sealed record AiClientToolResultDto(
    string CallId,
    string Name,
    bool Success,
    string Output,
    string? Summary = null);

public sealed record AiRunContinueRequest(
    IReadOnlyCollection<AiClientToolResultDto> Results,
    string? ClientRoute = null,
    string? PageTitle = null,
    Guid? ResolvedPendingActionId = null,
    bool? PendingActionApproved = null,
    string? ClientApp = null,
    IReadOnlyCollection<string>? ClientSurfaces = null);

public sealed record AiAgentRunStatusResponse(
    Guid Id,
    Guid SessionId,
    string Status,
    int StepCount,
    int PromptTokens,
    int CompletionTokens,
    string? ClientRoute,
    string? PageTitle,
    IReadOnlyCollection<AiClientToolCallDto> PendingCalls,
    IReadOnlyCollection<AiToolTraceEntry> ToolTrace,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? CompletedAt,
    string? ErrorMessage);

public sealed record AiChatSessionDetailResponse(
    AiChatSessionSummaryResponse Session,
    IReadOnlyCollection<AiChatMessageResponse> Messages,
    IReadOnlyCollection<AiPendingActionSummary> PendingActions);

public sealed record AiChatStreamRequest(
    Guid? SessionId,
    string Message,
    string? ClientRoute,
    string? PageTitle,
    string? ScopeType,
    Guid? ScopeEntityId,
    Guid? ModelProfileId,
    string? ContextSnapshotJson,
    IReadOnlyCollection<AiChatAttachmentDto>? Attachments = null,
    string? ClientApp = null,
    IReadOnlyCollection<string>? ClientSurfaces = null);

public sealed record AiInlineAssistRequest(
    string Mode, // EXPLAIN | SUMMARIZE | MATCH_CHECK | CHAT_REPLY_DRAFT | CHAT_THREAD_SUMMARY | EXTRACT_TASKS
    string SelectedText,
    string? ClientRoute,
    Guid? ConversationId,
    Guid? ProjectId,
    Guid? ModelProfileId,
    string? ClientApp = null);

public sealed record AiInlineAssistResponse(
    string ResultText,
    string MascotMood,
    string ProviderUsed,
    string ModelUsed,
    IReadOnlyCollection<AiInteractiveCardPayload> InteractiveCards,
    IReadOnlyCollection<string> SuggestedFollowUps);

public sealed record ImportGuestSessionRequest(string GuestSessionId, Guid? TargetSessionId);

public sealed record CreateAiSessionRequest(string? Title, string? ScopeType, Guid? ScopeEntityId, Guid? ModelProfileId);

public sealed record RenameAiSessionRequest(string Title);

public sealed record MessageFeedbackRequest(int? Rating);

// ---------- Proactive Nudges ----------

public sealed record AiProactiveNudgeResponse(
    string NudgeId,
    string Mood,
    string Title,
    string Message,
    string PrimaryActionLabel,
    string? PrimaryPrompt,
    string? TargetRoute,
    int Priority);

// ---------- Pending Action Confirmation ----------

public sealed record ConfirmAiActionResponse(
    Guid PendingActionId,
    string Status,
    string Message,
    IReadOnlyCollection<AiUiActionCommand> UiActions,
    IReadOnlyCollection<AiInteractiveCardPayload> ResultCards,
    Guid? AgentRunId = null);

// ---------- Admin Configuration, Key Pool, Model Registry & Analytics ----------

public sealed record AdminAiSystemConfigResponse(
    bool IsEnabled,
    bool AllowGuestAccess,
    bool AllowUserModelSwitch,
    bool EnableUiActionExecution,
    Guid? DefaultFastModelProfileId,
    Guid? DefaultDeepModelProfileId,
    decimal Temperature,
    int MaxOutputTokens,
    string? CustomSystemInstructions,
    IReadOnlyCollection<string> BlockedTopics,
    bool ProactiveNudgesEnabled,
    int NudgeCooldownMinutes,
    int GuestHourlyMessageLimit,
    string RoleQuotasJson,
    DateTimeOffset? UpdatedAt,
    bool EnableAgentUiControl = false,
    int MaxAgentSteps = 15,
    int AgentRunTokenBudget = 120000);

public sealed record UpdateAdminAiSystemConfigRequest(
    bool IsEnabled,
    bool AllowGuestAccess,
    bool AllowUserModelSwitch,
    bool EnableUiActionExecution,
    Guid? DefaultFastModelProfileId,
    Guid? DefaultDeepModelProfileId,
    decimal Temperature,
    int MaxOutputTokens,
    string? CustomSystemInstructions,
    IReadOnlyCollection<string> BlockedTopics,
    bool ProactiveNudgesEnabled,
    int NudgeCooldownMinutes,
    int GuestHourlyMessageLimit,
    string RoleQuotasJson,
    bool EnableAgentUiControl = false,
    int MaxAgentSteps = 15,
    int AgentRunTokenBudget = 120000);

public sealed record AdminAiApiKeyResponse(
    Guid Id,
    string Provider,
    string Label,
    string? BaseUrl,
    string KeyMask,
    int Priority,
    bool IsActive,
    DateTimeOffset? CooldownUntil,
    DateTimeOffset? LastUsedAt,
    DateTimeOffset? LastFailedAt,
    int? LastLatencyMs,
    string? LastErrorMessage,
    long TotalTokensUsed,
    long TotalRequests,
    long FailedRequests,
    DateTimeOffset CreatedAt);

public sealed record CreateAdminAiApiKeyRequest(
    string Provider,
    string Label,
    string? BaseUrl,
    string ApiKey,
    int Priority = 1,
    bool IsActive = true);

public sealed record UpdateAdminAiApiKeyRequest(
    string Label,
    string? BaseUrl,
    string? ApiKey,
    int Priority,
    bool IsActive);

public sealed record AdminAiApiKeyTestResponse(
    bool Success,
    int LatencyMs,
    string Provider,
    string? TestedModelId,
    string Message);

public sealed record DiscoveredProviderModelResponse(
    string ModelId,
    string DisplayName,
    string? Description,
    bool AlreadyRegistered);

public sealed record AdminAiModelProfileResponse(
    Guid Id,
    string Provider,
    string ModelId,
    string DisplayName,
    string? Description,
    string? BadgeLabel,
    string RecommendedTier,
    bool SupportsToolCalling,
    bool SupportsVision,
    bool IsEnabled,
    bool IsUserSelectable,
    int SortOrder);

public sealed record UpsertAdminAiModelProfileRequest(
    string Provider,
    string ModelId,
    string DisplayName,
    string? Description,
    string? BadgeLabel,
    string RecommendedTier,
    bool SupportsToolCalling,
    bool SupportsVision,
    bool IsEnabled,
    bool IsUserSelectable,
    int SortOrder);

public sealed record AiDailyUsagePoint(string Date, int Requests, long Tokens, int GuardrailBlocked);
public sealed record AiRoleUsagePoint(string Role, int Requests, long Tokens);
public sealed record AiProviderUsagePoint(string Provider, string ModelId, int Requests, long Tokens);

public sealed record AdminAiUsageLogItemResponse(
    Guid Id,
    Guid? UserId,
    string? GuestSessionId,
    string ActorRole,
    string Provider,
    string ModelId,
    int PromptTokens,
    int CompletionTokens,
    int LatencyMs,
    bool WasGuardrailBlocked,
    string? GuardrailReason,
    string ToolsInvokedJson,
    bool MutatingActionExecuted,
    string OutcomeStatus,
    string? ClientRoute,
    DateTimeOffset CreatedAt);

public sealed record AdminAiAnalyticsResponse(
    int RequestsToday,
    long TokensToday,
    int ActiveHealthyKeys,
    int TotalKeys,
    int EnabledModels,
    int GuardrailBlockedLast7Days,
    int MutatingActionsLast7Days,
    IReadOnlyCollection<AiDailyUsagePoint> DailyTrend,
    IReadOnlyCollection<AiRoleUsagePoint> ByRole,
    IReadOnlyCollection<AiProviderUsagePoint> ByModel,
    IReadOnlyCollection<AdminAiUsageLogItemResponse> RecentLogs);
