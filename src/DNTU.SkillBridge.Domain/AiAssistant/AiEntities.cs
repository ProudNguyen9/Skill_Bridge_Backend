using DNTU.SkillBridge.Domain.Common;

namespace DNTU.SkillBridge.Domain.AiAssistant;

public sealed class AiSystemConfig : AuditableEntity
{
    public bool IsEnabled { get; private set; } = true;
    public bool AllowGuestAccess { get; private set; } = true;
    public bool AllowUserModelSwitch { get; private set; } = true;
    public bool EnableUiActionExecution { get; private set; } = true;
    public bool EnableAgentUiControl { get; private set; }
    public int MaxAgentSteps { get; private set; } = 15;
    public int AgentRunTokenBudget { get; private set; } = 120000;
    public Guid? DefaultFastModelProfileId { get; private set; }
    public Guid? DefaultDeepModelProfileId { get; private set; }
    public decimal Temperature { get; private set; } = 0.45m;
    public int MaxOutputTokens { get; private set; } = 2048;
    public string? CustomSystemInstructions { get; private set; }
    public string BlockedTopicsJson { get; private set; } = "[]";
    public bool ProactiveNudgesEnabled { get; private set; } = true;
    public int NudgeCooldownMinutes { get; private set; } = 10;
    public int GuestHourlyMessageLimit { get; private set; } = 20;
    public string RoleQuotasJson { get; private set; } = DefaultRoleQuotasJson;

    public const string DefaultRoleQuotasJson = """
        {
          "GUEST": { "dailyMessages": 25, "dailyTokens": 45000 },
          "STUDENT": { "dailyMessages": 80, "dailyTokens": 180000 },
          "COMPANY": { "dailyMessages": 120, "dailyTokens": 260000 },
          "LECTURER": { "dailyMessages": 120, "dailyTokens": 260000 },
          "ADMIN": { "dailyMessages": 500, "dailyTokens": 1000000 }
        }
        """;

    private AiSystemConfig() { }

    public static AiSystemConfig CreateDefault(Guid? fastModelId = null, Guid? deepModelId = null) =>
        new()
        {
            IsEnabled = true,
            AllowGuestAccess = true,
            AllowUserModelSwitch = true,
            EnableUiActionExecution = true,
            EnableAgentUiControl = false,
            MaxAgentSteps = 15,
            AgentRunTokenBudget = 120000,
            DefaultFastModelProfileId = fastModelId,
            DefaultDeepModelProfileId = deepModelId,
            Temperature = 0.45m,
            MaxOutputTokens = 2048,
            BlockedTopicsJson = "[\"chính trị nhạy cảm\",\"cá độ cờ bạc\",\"gian lận thi cử\",\"làm bài hộ toàn bộ\"]",
            ProactiveNudgesEnabled = true,
            NudgeCooldownMinutes = 10,
            GuestHourlyMessageLimit = 20,
            RoleQuotasJson = DefaultRoleQuotasJson,
        };

    public void Update(
        bool isEnabled,
        bool allowGuestAccess,
        bool allowUserModelSwitch,
        bool enableUiActionExecution,
        Guid? defaultFastModelProfileId,
        Guid? defaultDeepModelProfileId,
        decimal temperature,
        int maxOutputTokens,
        string? customSystemInstructions,
        string blockedTopicsJson,
        bool proactiveNudgesEnabled,
        int nudgeCooldownMinutes,
        int guestHourlyMessageLimit,
        string roleQuotasJson,
        bool enableAgentUiControl = false,
        int maxAgentSteps = 15,
        int agentRunTokenBudget = 120000)
    {
        IsEnabled = isEnabled;
        AllowGuestAccess = allowGuestAccess;
        AllowUserModelSwitch = allowUserModelSwitch;
        EnableUiActionExecution = enableUiActionExecution;
        EnableAgentUiControl = enableAgentUiControl;
        MaxAgentSteps = Math.Clamp(maxAgentSteps, 4, 30);
        AgentRunTokenBudget = Math.Clamp(agentRunTokenBudget, 10000, 500000);
        DefaultFastModelProfileId = defaultFastModelProfileId;
        DefaultDeepModelProfileId = defaultDeepModelProfileId;
        Temperature = Math.Clamp(temperature, 0m, 1.5m);
        MaxOutputTokens = Math.Clamp(maxOutputTokens, 256, 16384);
        CustomSystemInstructions = string.IsNullOrWhiteSpace(customSystemInstructions) ? null : customSystemInstructions.Trim();
        BlockedTopicsJson = string.IsNullOrWhiteSpace(blockedTopicsJson) ? "[]" : blockedTopicsJson;
        ProactiveNudgesEnabled = proactiveNudgesEnabled;
        NudgeCooldownMinutes = Math.Clamp(nudgeCooldownMinutes, 1, 180);
        GuestHourlyMessageLimit = Math.Clamp(guestHourlyMessageLimit, 1, 200);
        RoleQuotasJson = string.IsNullOrWhiteSpace(roleQuotasJson) ? DefaultRoleQuotasJson : roleQuotasJson;
    }

    public void SetDefaultModels(Guid? fastModelId, Guid? deepModelId)
    {
        DefaultFastModelProfileId ??= fastModelId;
        DefaultDeepModelProfileId ??= deepModelId;
    }
}

public sealed class AiApiKey : AuditableEntity
{
    public AiProviderKind Provider { get; private set; }
    public string Label { get; private set; } = string.Empty;
    public string? BaseUrl { get; private set; }
    public string EncryptedKey { get; private set; } = string.Empty;
    public string KeyMask { get; private set; } = string.Empty;
    public int Priority { get; private set; } = 1;
    public bool IsActive { get; private set; } = true;
    public DateTimeOffset? CooldownUntil { get; private set; }
    public DateTimeOffset? LastUsedAt { get; private set; }
    public DateTimeOffset? LastFailedAt { get; private set; }
    public int? LastLatencyMs { get; private set; }
    public string? LastErrorMessage { get; private set; }
    public long TotalTokensUsed { get; private set; }
    public long TotalRequests { get; private set; }
    public long FailedRequests { get; private set; }

    private AiApiKey() { }

    public AiApiKey(AiProviderKind provider, string label, string? baseUrl, string encryptedKey, string keyMask, int priority = 1, bool isActive = true)
    {
        Provider = provider;
        Label = string.IsNullOrWhiteSpace(label) ? provider.ToString() : label.Trim();
        BaseUrl = string.IsNullOrWhiteSpace(baseUrl) ? null : baseUrl.Trim().TrimEnd('/');
        EncryptedKey = encryptedKey;
        KeyMask = keyMask;
        Priority = Math.Clamp(priority, 1, 1000);
        IsActive = isActive;
    }

    public void UpdateMetadata(string label, string? baseUrl, int priority, bool isActive)
    {
        if (!string.IsNullOrWhiteSpace(label)) Label = label.Trim();
        BaseUrl = string.IsNullOrWhiteSpace(baseUrl) ? null : baseUrl.Trim().TrimEnd('/');
        Priority = Math.Clamp(priority, 1, 1000);
        IsActive = isActive;
        if (isActive) CooldownUntil = null;
    }

    public void ReplaceSecret(string encryptedKey, string keyMask)
    {
        EncryptedKey = encryptedKey;
        KeyMask = keyMask;
        CooldownUntil = null;
        LastErrorMessage = null;
    }

    public void RecordSuccess(int latencyMs, int tokensUsed)
    {
        var now = DateTimeOffset.UtcNow;
        LastUsedAt = now;
        LastLatencyMs = Math.Max(0, latencyMs);
        LastErrorMessage = null;
        CooldownUntil = null;
        TotalRequests++;
        TotalTokensUsed += Math.Max(0, tokensUsed);
    }

    public void RecordFailure(string errorMessage, TimeSpan? cooldownDuration = null)
    {
        var now = DateTimeOffset.UtcNow;
        LastFailedAt = now;
        LastErrorMessage = errorMessage.Length > 500 ? errorMessage[..500] : errorMessage;
        FailedRequests++;
        if (cooldownDuration.HasValue)
        {
            CooldownUntil = now.Add(cooldownDuration.Value);
        }
    }
}

public sealed class AiModelProfile : AuditableEntity
{
    public AiProviderKind Provider { get; private set; }
    public string ModelId { get; private set; } = string.Empty;
    public string DisplayName { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public string? BadgeLabel { get; private set; }
    public AiRoutingTier RecommendedTier { get; private set; } = AiRoutingTier.FAST_INTERACTIVE;
    public bool SupportsToolCalling { get; private set; } = true;
    public bool SupportsVision { get; private set; }
    public bool IsEnabled { get; private set; } = true;
    public bool IsUserSelectable { get; private set; } = true;
    public int SortOrder { get; private set; }

    private AiModelProfile() { }

    public AiModelProfile(
        AiProviderKind provider,
        string modelId,
        string displayName,
        string? description,
        string? badgeLabel,
        AiRoutingTier recommendedTier,
        bool supportsToolCalling = true,
        bool supportsVision = false,
        bool isEnabled = true,
        bool isUserSelectable = true,
        int sortOrder = 0)
    {
        Provider = provider;
        ModelId = modelId.Trim();
        DisplayName = displayName.Trim();
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        BadgeLabel = string.IsNullOrWhiteSpace(badgeLabel) ? null : badgeLabel.Trim();
        RecommendedTier = recommendedTier;
        SupportsToolCalling = supportsToolCalling;
        SupportsVision = supportsVision;
        IsEnabled = isEnabled;
        IsUserSelectable = isUserSelectable;
        SortOrder = sortOrder;
    }

    public void Update(
        string displayName,
        string? description,
        string? badgeLabel,
        AiRoutingTier recommendedTier,
        bool supportsToolCalling,
        bool supportsVision,
        bool isEnabled,
        bool isUserSelectable,
        int sortOrder)
    {
        if (!string.IsNullOrWhiteSpace(displayName)) DisplayName = displayName.Trim();
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        BadgeLabel = string.IsNullOrWhiteSpace(badgeLabel) ? null : badgeLabel.Trim();
        RecommendedTier = recommendedTier;
        SupportsToolCalling = supportsToolCalling;
        SupportsVision = supportsVision;
        IsEnabled = isEnabled;
        IsUserSelectable = isUserSelectable;
        SortOrder = sortOrder;
    }
}

public sealed class UserAiPreference : AuditableEntity
{
    public Guid UserId { get; private set; }
    public string AssistantName { get; private set; } = "Cú Trí Tuệ";
    public string? UserHonorific { get; private set; }
    public AiPersonaStyle PersonaStyle { get; private set; } = AiPersonaStyle.FRIENDLY;
    public AiAvatarSkin AvatarSkin { get; private set; } = AiAvatarSkin.CLASSIC_OWL;
    public Guid? PreferredModelProfileId { get; private set; }
    public string DockSide { get; private set; } = "RIGHT";
    public string BubbleScale { get; private set; } = "NORMAL";
    public AiProactiveFrequency ProactiveFrequency { get; private set; } = AiProactiveFrequency.BALANCED;
    public bool EnableActionCursorAnimation { get; private set; } = true;
    public bool EnableSelectionPopover { get; private set; } = true;
    public bool EnableVoiceAutoSpeak { get; private set; }
    public decimal VoiceSpeechRate { get; private set; } = 1.05m;
    public string PreferredLanguage { get; private set; } = "vi";
    public AiResponseLength ResponseLength { get; private set; } = AiResponseLength.BALANCED;
    public string? CustomInstructions { get; private set; }

    private UserAiPreference() { }

    public UserAiPreference(Guid userId) => UserId = userId;

    public void Update(
        string assistantName,
        string? userHonorific,
        AiPersonaStyle personaStyle,
        AiAvatarSkin avatarSkin,
        Guid? preferredModelProfileId,
        string dockSide,
        string bubbleScale,
        AiProactiveFrequency proactiveFrequency,
        bool enableActionCursorAnimation,
        bool enableSelectionPopover,
        bool enableVoiceAutoSpeak,
        decimal voiceSpeechRate,
        string preferredLanguage,
        AiResponseLength responseLength = AiResponseLength.BALANCED,
        string? customInstructions = null)
    {
        var cleanName = SanitizeSingleLinePromptText(assistantName, 60);
        AssistantName = string.IsNullOrWhiteSpace(cleanName) ? "Cú Trí Tuệ" : cleanName;
        var cleanHonorific = SanitizeSingleLinePromptText(userHonorific, 40);
        UserHonorific = string.IsNullOrWhiteSpace(cleanHonorific) ? null : cleanHonorific;
        PersonaStyle = personaStyle;
        AvatarSkin = avatarSkin;
        PreferredModelProfileId = preferredModelProfileId;
        DockSide = string.Equals(dockSide, "LEFT", StringComparison.OrdinalIgnoreCase) ? "LEFT" : "RIGHT";
        BubbleScale = string.Equals(bubbleScale, "COMPACT", StringComparison.OrdinalIgnoreCase) ? "COMPACT" : "NORMAL";
        ProactiveFrequency = proactiveFrequency;
        EnableActionCursorAnimation = enableActionCursorAnimation;
        EnableSelectionPopover = enableSelectionPopover;
        EnableVoiceAutoSpeak = enableVoiceAutoSpeak;
        VoiceSpeechRate = Math.Clamp(voiceSpeechRate, 0.7m, 1.6m);
        PreferredLanguage = string.IsNullOrWhiteSpace(preferredLanguage)
            ? "vi"
            : preferredLanguage.Trim().ToLowerInvariant() switch
            {
                "vi" or "vi-en" or "en" or "ja" or "ko" or "zh" or "fr" or "es" => preferredLanguage.Trim().ToLowerInvariant(),
                _ => "vi"
            };
        ResponseLength = Enum.IsDefined(responseLength) ? responseLength : AiResponseLength.BALANCED;
        CustomInstructions = SanitizeCustomInstructions(customInstructions, 500);
    }

    private static string SanitizeSingleLinePromptText(string? raw, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var sb = new System.Text.StringBuilder(Math.Min(raw.Length, maxLen));
        var prevSpace = false;
        foreach (var ch in raw.Trim())
        {
            if (ch is '\r' or '\n' or '\t' || char.IsControl(ch))
            {
                if (!prevSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
                continue;
            }

            if (ch is '*' or '#' or '`')
            {
                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                if (!prevSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
                continue;
            }

            sb.Append(ch);
            prevSpace = false;
            if (sb.Length >= maxLen)
            {
                break;
            }
        }

        return sb.ToString().Trim();
    }

    private static string? SanitizeCustomInstructions(string? raw, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var normalized = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var sb = new System.Text.StringBuilder(Math.Min(normalized.Length, maxLen));
        foreach (var ch in normalized.Trim())
        {
            if (ch != '\n' && char.IsControl(ch))
            {
                continue;
            }

            if (ch is '`')
            {
                continue;
            }

            sb.Append(ch);
            if (sb.Length >= maxLen)
            {
                break;
            }
        }

        var clean = sb.ToString().Trim();
        return string.IsNullOrWhiteSpace(clean) ? null : clean;
    }
}

public sealed class AiChatSession : AuditableEntity
{
    public Guid? UserId { get; private set; }
    public string? GuestSessionId { get; private set; }
    public string Title { get; private set; } = "Cuộc trò chuyện mới";
    public string ScopeType { get; private set; } = "GLOBAL";
    public Guid? ScopeEntityId { get; private set; }
    public Guid? ModelProfileId { get; private set; }
    public string? LastMessagePreview { get; private set; }
    public DateTimeOffset? LastMessageAt { get; private set; }
    public bool IsPinned { get; private set; }
    public bool IsArchived { get; private set; }

    public ICollection<AiChatMessage> Messages { get; } = [];

    private AiChatSession() { }

    public AiChatSession(Guid? userId, string? guestSessionId, string title, string scopeType = "GLOBAL", Guid? scopeEntityId = null, Guid? modelProfileId = null)
    {
        UserId = userId;
        GuestSessionId = string.IsNullOrWhiteSpace(guestSessionId) ? null : guestSessionId.Trim();
        Title = string.IsNullOrWhiteSpace(title) ? "Cuộc trò chuyện mới" : title.Trim()[..Math.Min(200, title.Trim().Length)];
        ScopeType = string.IsNullOrWhiteSpace(scopeType) ? "GLOBAL" : scopeType.Trim().ToUpperInvariant();
        ScopeEntityId = scopeEntityId;
        ModelProfileId = modelProfileId;
    }

    public void TouchMessage(string preview, DateTimeOffset at, string? autoTitle = null)
    {
        LastMessagePreview = preview.Length > 240 ? preview[..240] : preview;
        LastMessageAt = at;
        if (!string.IsNullOrWhiteSpace(autoTitle) && Title == "Cuộc trò chuyện mới")
        {
            Title = autoTitle.Trim()[..Math.Min(120, autoTitle.Trim().Length)];
        }
    }

    public void SetTitle(string title)
    {
        if (!string.IsNullOrWhiteSpace(title))
        {
            Title = title.Trim()[..Math.Min(200, title.Trim().Length)];
        }
    }

    public void AssignModel(Guid? modelProfileId) => ModelProfileId = modelProfileId;

    public void AttachToUser(Guid userId)
    {
        UserId = userId;
        GuestSessionId = null;
    }

    public void SetArchived(bool archived) => IsArchived = archived;
    public void SetPinned(bool pinned) => IsPinned = pinned;
}

public sealed class AiChatMessage : AuditableEntity
{
    public Guid SessionId { get; private set; }
    public AiMessageRole Role { get; private set; }
    public string Content { get; private set; } = string.Empty;
    public string? MascotMood { get; private set; }
    public string? ProviderUsed { get; private set; }
    public string? ModelUsed { get; private set; }
    public int PromptTokens { get; private set; }
    public int CompletionTokens { get; private set; }
    public int LatencyMs { get; private set; }
    public string? ToolCallsJson { get; private set; }
    public string? InteractiveCardsJson { get; private set; }
    public string? UiActionsJson { get; private set; }
    public string? SuggestionsJson { get; private set; }
    public string? AttachmentsJson { get; private set; }
    public string? ToolTraceJson { get; private set; }
    public int? FeedbackRating { get; private set; }

    public AiChatSession Session { get; private set; } = null!;

    private AiChatMessage() { }

    public AiChatMessage(
        Guid sessionId,
        AiMessageRole role,
        string content,
        string? mascotMood = null,
        string? providerUsed = null,
        string? modelUsed = null,
        int promptTokens = 0,
        int completionTokens = 0,
        int latencyMs = 0,
        string? toolCallsJson = null,
        string? interactiveCardsJson = null,
        string? uiActionsJson = null,
        string? suggestionsJson = null,
        string? attachmentsJson = null,
        string? toolTraceJson = null)
    {
        SessionId = sessionId;
        Role = role;
        Content = content;
        MascotMood = mascotMood;
        ProviderUsed = providerUsed;
        ModelUsed = modelUsed;
        PromptTokens = promptTokens;
        CompletionTokens = completionTokens;
        LatencyMs = latencyMs;
        ToolCallsJson = toolCallsJson;
        InteractiveCardsJson = interactiveCardsJson;
        UiActionsJson = uiActionsJson;
        SuggestionsJson = suggestionsJson;
        AttachmentsJson = attachmentsJson;
        ToolTraceJson = toolTraceJson;
    }

    public void SetFeedback(int? rating) => FeedbackRating = rating is -1 or 1 ? rating : null;
}

public sealed class AiPendingAction : AuditableEntity
{
    public Guid SessionId { get; private set; }
    public Guid UserId { get; private set; }
    public string ToolName { get; private set; } = string.Empty;
    public string Title { get; private set; } = string.Empty;
    public string Summary { get; private set; } = string.Empty;
    public string ArgumentsJson { get; private set; } = "{}";
    public string DiffPreviewJson { get; private set; } = "{}";
    public string RiskLevel { get; private set; } = "MEDIUM";
    public AiPendingActionStatus Status { get; private set; } = AiPendingActionStatus.PENDING;
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? ResolvedAt { get; private set; }
    public string? ResultMessage { get; private set; }
    public Guid? AgentRunId { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    private AiPendingAction() { }

    public AiPendingAction(
        Guid sessionId,
        Guid userId,
        string toolName,
        string title,
        string summary,
        string argumentsJson,
        string diffPreviewJson,
        string riskLevel = "MEDIUM",
        TimeSpan? ttl = null,
        Guid? agentRunId = null)
    {
        SessionId = sessionId;
        UserId = userId;
        ToolName = toolName;
        Title = title.Length > 200 ? title[..200] : title;
        Summary = summary.Length > 1000 ? summary[..1000] : summary;
        ArgumentsJson = string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson;
        DiffPreviewJson = string.IsNullOrWhiteSpace(diffPreviewJson) ? "{}" : diffPreviewJson;
        RiskLevel = riskLevel;
        ExpiresAt = DateTimeOffset.UtcNow.Add(ttl ?? TimeSpan.FromMinutes(20));
        AgentRunId = agentRunId;
    }

    public bool IsActionable(DateTimeOffset now) => Status == AiPendingActionStatus.PENDING && ExpiresAt > now;

    public void MarkExecuting() => Status = AiPendingActionStatus.EXECUTING;

    public void MarkConfirmed(string? resultMessage = null)
    {
        Status = AiPendingActionStatus.CONFIRMED;
        ResolvedAt = DateTimeOffset.UtcNow;
        ResultMessage = resultMessage;
    }

    public void MarkCancelled()
    {
        Status = AiPendingActionStatus.CANCELLED;
        ResolvedAt = DateTimeOffset.UtcNow;
    }

    public void MarkFailed(string error)
    {
        Status = AiPendingActionStatus.FAILED;
        ResolvedAt = DateTimeOffset.UtcNow;
        ResultMessage = error;
    }

    public void MarkExpired()
    {
        if (Status == AiPendingActionStatus.PENDING)
        {
            Status = AiPendingActionStatus.EXPIRED;
            ResolvedAt = DateTimeOffset.UtcNow;
        }
    }
}

public sealed class AiUsageAndActionLog : BaseEntity
{
    public Guid? UserId { get; private set; }
    public string? GuestSessionId { get; private set; }
    public string ActorRole { get; private set; } = "GUEST";
    public Guid? SessionId { get; private set; }
    public Guid? ApiKeyId { get; private set; }
    public string Provider { get; private set; } = string.Empty;
    public string ModelId { get; private set; } = string.Empty;
    public int PromptTokens { get; private set; }
    public int CompletionTokens { get; private set; }
    public int LatencyMs { get; private set; }
    public bool WasGuardrailBlocked { get; private set; }
    public string? GuardrailReason { get; private set; }
    public string ToolsInvokedJson { get; private set; } = "[]";
    public bool MutatingActionExecuted { get; private set; }
    public string OutcomeStatus { get; private set; } = "SUCCESS";
    public string? ClientRoute { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private AiUsageAndActionLog() { }

    public AiUsageAndActionLog(
        Guid? userId,
        string? guestSessionId,
        string actorRole,
        Guid? sessionId,
        Guid? apiKeyId,
        string provider,
        string modelId,
        int promptTokens,
        int completionTokens,
        int latencyMs,
        bool wasGuardrailBlocked,
        string? guardrailReason,
        string toolsInvokedJson,
        bool mutatingActionExecuted,
        string outcomeStatus,
        string? clientRoute)
    {
        UserId = userId;
        var cleanGuest = string.IsNullOrWhiteSpace(guestSessionId) ? null : guestSessionId.Trim();
        GuestSessionId = cleanGuest is not null && cleanGuest.Length > 120 ? cleanGuest[..120] : cleanGuest;
        ActorRole = string.IsNullOrWhiteSpace(actorRole) ? "GUEST" : actorRole.Trim();
        SessionId = sessionId;
        ApiKeyId = apiKeyId;
        Provider = provider;
        ModelId = modelId;
        PromptTokens = Math.Max(0, promptTokens);
        CompletionTokens = Math.Max(0, completionTokens);
        LatencyMs = Math.Max(0, latencyMs);
        WasGuardrailBlocked = wasGuardrailBlocked;
        GuardrailReason = guardrailReason;
        ToolsInvokedJson = string.IsNullOrWhiteSpace(toolsInvokedJson) ? "[]" : toolsInvokedJson;
        MutatingActionExecuted = mutatingActionExecuted;
        OutcomeStatus = outcomeStatus;
        ClientRoute = clientRoute;
        CreatedAt = DateTimeOffset.UtcNow;
    }
}

public sealed class AiAgentRun : AuditableEntity
{
    public static readonly TimeSpan DefaultIdleTtl = TimeSpan.FromMinutes(10);

    public Guid SessionId { get; private set; }
    public Guid UserId { get; private set; }
    public Guid? ModelProfileId { get; private set; }
    public AiAgentRunStatus Status { get; private set; } = AiAgentRunStatus.RUNNING;
    public string TurnsJson { get; private set; } = "[]";
    public string PendingCallsJson { get; private set; } = "[]";
    public string ToolTraceJson { get; private set; } = "[]";
    public string? ClientRoute { get; private set; }
    public string? PageTitle { get; private set; }
    public string ClientApp { get; private set; } = "skillbridge";
    public int StepCount { get; private set; }
    public int PromptTokens { get; private set; }
    public int CompletionTokens { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public string? ErrorMessage { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    private AiAgentRun() { }

    public AiAgentRun(
        Guid sessionId,
        Guid userId,
        Guid? modelProfileId,
        string turnsJson,
        string? clientRoute = null,
        string? pageTitle = null,
        TimeSpan? ttl = null,
        string? clientApp = null)
    {
        SessionId = sessionId;
        UserId = userId;
        ModelProfileId = modelProfileId;
        Status = AiAgentRunStatus.RUNNING;
        TurnsJson = string.IsNullOrWhiteSpace(turnsJson) ? "[]" : turnsJson;
        PendingCallsJson = "[]";
        ToolTraceJson = "[]";
        ClientRoute = clientRoute;
        PageTitle = pageTitle;
        ClientApp = string.Equals(clientApp, "teamworkspace", StringComparison.OrdinalIgnoreCase) ? "teamworkspace" : "skillbridge";
        ExpiresAt = DateTimeOffset.UtcNow.Add(ttl ?? DefaultIdleTtl);
    }

    public int TotalTokens => PromptTokens + CompletionTokens;

    public bool IsExpired(DateTimeOffset now) => ExpiresAt <= now;

    public bool CanContinue(DateTimeOffset now) =>
        (Status == AiAgentRunStatus.AWAITING_CLIENT || Status == AiAgentRunStatus.AWAITING_CONFIRMATION)
        && !IsExpired(now);

    public bool IsActiveForGuard(DateTimeOffset now) =>
        (Status is AiAgentRunStatus.RUNNING or AiAgentRunStatus.AWAITING_CLIENT or AiAgentRunStatus.AWAITING_CONFIRMATION)
        && !IsExpired(now);

    public void UpdateRoute(string? clientRoute, string? pageTitle)
    {
        if (!string.IsNullOrWhiteSpace(clientRoute))
        {
            ClientRoute = clientRoute.Length > 300 ? clientRoute[..300] : clientRoute;
        }

        if (!string.IsNullOrWhiteSpace(pageTitle))
        {
            PageTitle = pageTitle.Length > 200 ? pageTitle[..200] : pageTitle;
        }
    }

    public void MarkRunning(string turnsJson, string? clientRoute = null, string? pageTitle = null, string? toolTraceJson = null)
    {
        if (Status is AiAgentRunStatus.COMPLETED or AiAgentRunStatus.CANCELLED or AiAgentRunStatus.FAILED or AiAgentRunStatus.EXPIRED)
        {
            throw new InvalidOperationException($"Cannot resume agent run in terminal status {Status}.");
        }

        Status = AiAgentRunStatus.RUNNING;
        TurnsJson = string.IsNullOrWhiteSpace(turnsJson) ? "[]" : turnsJson;
        if (!string.IsNullOrWhiteSpace(toolTraceJson))
        {
            ToolTraceJson = toolTraceJson;
        }
        PendingCallsJson = "[]";
        UpdateRoute(clientRoute, pageTitle);
        ExpiresAt = DateTimeOffset.UtcNow.Add(DefaultIdleTtl);
    }

    public void SetAwaitingClient(
        string turnsJson,
        string pendingCallsJson,
        string toolTraceJson,
        int stepCount,
        int promptTokens,
        int completionTokens,
        string? clientRoute = null,
        string? pageTitle = null)
    {
        Status = AiAgentRunStatus.AWAITING_CLIENT;
        TurnsJson = string.IsNullOrWhiteSpace(turnsJson) ? "[]" : turnsJson;
        PendingCallsJson = string.IsNullOrWhiteSpace(pendingCallsJson) ? "[]" : pendingCallsJson;
        ToolTraceJson = string.IsNullOrWhiteSpace(toolTraceJson) ? "[]" : toolTraceJson;
        StepCount = Math.Max(0, stepCount);
        PromptTokens = Math.Max(0, promptTokens);
        CompletionTokens = Math.Max(0, completionTokens);
        UpdateRoute(clientRoute, pageTitle);
        ExpiresAt = DateTimeOffset.UtcNow.Add(DefaultIdleTtl);
    }

    public void SetAwaitingConfirmation(
        string turnsJson,
        string pendingCallsJson,
        string toolTraceJson,
        int stepCount,
        int promptTokens,
        int completionTokens,
        string? clientRoute = null,
        string? pageTitle = null)
    {
        Status = AiAgentRunStatus.AWAITING_CONFIRMATION;
        TurnsJson = string.IsNullOrWhiteSpace(turnsJson) ? "[]" : turnsJson;
        PendingCallsJson = string.IsNullOrWhiteSpace(pendingCallsJson) ? "[]" : pendingCallsJson;
        ToolTraceJson = string.IsNullOrWhiteSpace(toolTraceJson) ? "[]" : toolTraceJson;
        StepCount = Math.Max(0, stepCount);
        PromptTokens = Math.Max(0, promptTokens);
        CompletionTokens = Math.Max(0, completionTokens);
        UpdateRoute(clientRoute, pageTitle);
        ExpiresAt = DateTimeOffset.UtcNow.Add(TimeSpan.FromMinutes(20));
    }

    public void MarkCompleted(
        string turnsJson,
        string toolTraceJson,
        int stepCount,
        int promptTokens,
        int completionTokens)
    {
        Status = AiAgentRunStatus.COMPLETED;
        TurnsJson = string.IsNullOrWhiteSpace(turnsJson) ? "[]" : turnsJson;
        PendingCallsJson = "[]";
        ToolTraceJson = string.IsNullOrWhiteSpace(toolTraceJson) ? "[]" : toolTraceJson;
        StepCount = Math.Max(0, stepCount);
        PromptTokens = Math.Max(0, promptTokens);
        CompletionTokens = Math.Max(0, completionTokens);
        CompletedAt = DateTimeOffset.UtcNow;
    }

    public void MarkCancelled(string? reason = null)
    {
        if (Status == AiAgentRunStatus.COMPLETED)
        {
            return;
        }

        Status = AiAgentRunStatus.CANCELLED;
        PendingCallsJson = "[]";
        CompletedAt = DateTimeOffset.UtcNow;
        if (!string.IsNullOrWhiteSpace(reason))
        {
            ErrorMessage = reason.Length > 1000 ? reason[..1000] : reason;
        }
    }

    public void MarkFailed(string error)
    {
        Status = AiAgentRunStatus.FAILED;
        PendingCallsJson = "[]";
        CompletedAt = DateTimeOffset.UtcNow;
        ErrorMessage = string.IsNullOrWhiteSpace(error) ? "Unknown error" : (error.Length > 1000 ? error[..1000] : error);
    }

    public void MarkExpired()
    {
        if (Status is AiAgentRunStatus.RUNNING or AiAgentRunStatus.AWAITING_CLIENT or AiAgentRunStatus.AWAITING_CONFIRMATION)
        {
            Status = AiAgentRunStatus.EXPIRED;
            PendingCallsJson = "[]";
            CompletedAt = DateTimeOffset.UtcNow;
        }
    }
}
