using System.Text.Json;
using DNTU.SkillBridge.Domain.AiAssistant;

namespace DNTU.SkillBridge.Application.AiAssistant.Abstractions;

public interface IAiAssistantRepository
{
    Task<AiSystemConfig?> GetSystemConfigAsync(CancellationToken cancellationToken);
    Task<AiSystemConfig> GetOrCreateSystemConfigAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<AiApiKey>> ListApiKeysAsync(bool activeOnly, CancellationToken cancellationToken);
    Task<AiApiKey?> GetApiKeyAsync(Guid id, CancellationToken cancellationToken);
    Task AddApiKeyAsync(AiApiKey key, CancellationToken cancellationToken);
    void RemoveApiKey(AiApiKey key);

    Task<IReadOnlyList<AiModelProfile>> ListModelProfilesAsync(bool enabledOnly, CancellationToken cancellationToken);
    Task<AiModelProfile?> GetModelProfileAsync(Guid id, CancellationToken cancellationToken);
    Task<AiModelProfile?> FindModelProfileByProviderAndIdAsync(AiProviderKind provider, string modelId, CancellationToken cancellationToken);
    Task AddModelProfileAsync(AiModelProfile profile, CancellationToken cancellationToken);
    void RemoveModelProfile(AiModelProfile profile);

    Task<UserAiPreference?> GetUserPreferenceAsync(Guid userId, CancellationToken cancellationToken);
    Task<UserAiPreference> GetOrCreateUserPreferenceAsync(Guid userId, CancellationToken cancellationToken);
    Task<bool> UserExistsAsync(Guid userId, CancellationToken cancellationToken);

    Task<IReadOnlyList<AiChatSession>> ListUserSessionsAsync(Guid userId, int take, CancellationToken cancellationToken);
    Task<IReadOnlyList<AiChatSession>> ListGuestSessionsAsync(string guestSessionId, int take, CancellationToken cancellationToken);
    Task<AiChatSession?> GetSessionAsync(Guid sessionId, bool includeMessages, CancellationToken cancellationToken);
    Task<AiChatSession?> GetSessionAsync(Guid sessionId, bool includeMessages, int? recentMessageLimit, CancellationToken cancellationToken) =>
        GetSessionAsync(sessionId, includeMessages, cancellationToken);
    Task AddSessionAsync(AiChatSession session, CancellationToken cancellationToken);
    Task AddMessageAsync(AiChatMessage message, CancellationToken cancellationToken);
    Task<AiChatMessage?> GetMessageAsync(Guid messageId, CancellationToken cancellationToken);
    Task<int> ImportGuestSessionsToUserAsync(string guestSessionId, Guid userId, CancellationToken cancellationToken);

    Task AddPendingActionAsync(AiPendingAction pendingAction, CancellationToken cancellationToken);
    Task<AiPendingAction?> GetPendingActionAsync(Guid pendingActionId, CancellationToken cancellationToken);
    Task<IReadOnlyList<AiPendingAction>> ListPendingActionsForSessionAsync(Guid sessionId, Guid userId, CancellationToken cancellationToken);

    Task AddAgentRunAsync(AiAgentRun run, CancellationToken cancellationToken);
    Task<AiAgentRun?> GetAgentRunAsync(Guid runId, CancellationToken cancellationToken);
    Task<AiAgentRun?> GetLatestActiveAgentRunForUserAsync(Guid userId, CancellationToken cancellationToken);
    Task<int> MarkExpiredAgentRunsAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken);

    Task AddUsageLogAsync(AiUsageAndActionLog log, CancellationToken cancellationToken);
    Task<int> CountUserRequestsSinceAsync(Guid userId, DateTimeOffset sinceUtc, CancellationToken cancellationToken);
    Task<long> SumUserTokensSinceAsync(Guid userId, DateTimeOffset sinceUtc, CancellationToken cancellationToken);
    Task<int> CountGuestRequestsSinceAsync(string guestSessionId, DateTimeOffset sinceUtc, CancellationToken cancellationToken);
    Task<IReadOnlyList<AiUsageAndActionLog>> ListUsageLogsSinceAsync(DateTimeOffset sinceUtc, int take, CancellationToken cancellationToken);
    Task<AiUsageAnalyticsAggregate> GetUsageAnalyticsAggregateAsync(DateTimeOffset weekStartUtc, CancellationToken cancellationToken);

    Task SaveChangesAsync(CancellationToken cancellationToken);
    Task<bool> TrySaveChangesAsync(CancellationToken cancellationToken);
}

public sealed record LlmToolDefinition(
    string Name,
    string Description,
    JsonElement ParameterSchema);

public sealed record LlmImageAttachment(
    string MimeType,
    string Base64Data,
    string? FileName = null);

public sealed record LlmConversationTurn(
    string Role, // "user" | "assistant" | "tool"
    string Content,
    string? ToolCallId = null,
    string? ToolName = null,
    IReadOnlyCollection<LlmToolCallRequest>? ToolCalls = null,
    IReadOnlyCollection<LlmImageAttachment>? Attachments = null);

public interface IAiAttachmentReader
{
    Task<string?> ReadBase64Async(string storageKey, CancellationToken cancellationToken);
}

public sealed record LlmToolCallRequest(
    string CallId,
    string Name,
    JsonElement Arguments,
    string? ThoughtSignature = null);

public sealed record LlmCompletionRequest(
    AiModelProfile Model,
    string SystemInstruction,
    IReadOnlyList<LlmConversationTurn> Messages,
    IReadOnlyList<LlmToolDefinition> Tools,
    decimal Temperature,
    int MaxOutputTokens);

public sealed record LlmStreamChunk(
    string? TextDelta = null,
    IReadOnlyCollection<LlmToolCallRequest>? ToolCalls = null,
    int PromptTokens = 0,
    int CompletionTokens = 0,
    bool IsCompleted = false,
    Guid? UsedApiKeyId = null);

public sealed record AiKeySecretInfo(
    Guid? ApiKeyId,
    AiProviderKind Provider,
    string RawKey,
    string? BaseUrl);

public interface ILlmGateway
{
    IAsyncEnumerable<LlmStreamChunk> StreamCompletionAsync(
        LlmCompletionRequest request,
        CancellationToken cancellationToken);

    Task<AdminAiApiKeyTestResponse> TestKeyAsync(
        AiApiKey keyEntity,
        string rawApiKey,
        string? preferredModelId,
        CancellationToken cancellationToken);

    Task<IReadOnlyCollection<DiscoveredProviderModelResponse>> DiscoverProviderModelsAsync(
        AiApiKey keyEntity,
        string rawApiKey,
        IReadOnlySet<string> existingModelIds,
        CancellationToken cancellationToken);

    Task<string?> TranscribeAudioAsync(
        byte[] audioBytes,
        string mimeType,
        string language,
        CancellationToken cancellationToken);
}

public interface IAiSecretEncryptionService
{
    string Encrypt(string plainText);
    string Decrypt(string cipherText);
    string Mask(string plainText);
}

public sealed record AiUsageDailyAggregate(
    int Year,
    int Month,
    int Day,
    int Requests,
    long Tokens,
    int GuardrailBlocked,
    int MutatingActions);

public sealed record AiUsageAnalyticsAggregate(
    IReadOnlyList<AiUsageDailyAggregate> DailyBuckets,
    IReadOnlyList<AiRoleUsagePoint> ByRole,
    IReadOnlyList<AiProviderUsagePoint> ByModel,
    IReadOnlyList<AiUsageAndActionLog> RecentLogs);
