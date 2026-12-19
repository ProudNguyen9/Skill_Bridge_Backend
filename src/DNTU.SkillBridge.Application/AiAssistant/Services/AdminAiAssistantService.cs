using System.Text.Json;
using DNTU.SkillBridge.Application.Abstractions;
using DNTU.SkillBridge.Application.Administration;
using DNTU.SkillBridge.Application.AiAssistant.Abstractions;
using DNTU.SkillBridge.Domain.Administration;
using DNTU.SkillBridge.Domain.AiAssistant;

namespace DNTU.SkillBridge.Application.AiAssistant.Services;

public interface IAdminAiAssistantService
{
    Task<AdminAiSystemConfigResponse> GetConfigAsync(CancellationToken cancellationToken);
    Task<AdminAiSystemConfigResponse> UpdateConfigAsync(Guid actorUserId, UpdateAdminAiSystemConfigRequest request, CancellationToken cancellationToken);

    Task<IReadOnlyCollection<AdminAiApiKeyResponse>> ListKeysAsync(CancellationToken cancellationToken);
    Task<AdminAiApiKeyResponse> CreateKeyAsync(Guid actorUserId, CreateAdminAiApiKeyRequest request, CancellationToken cancellationToken);
    Task<AdminAiApiKeyResponse?> UpdateKeyAsync(Guid actorUserId, Guid keyId, UpdateAdminAiApiKeyRequest request, CancellationToken cancellationToken);
    Task<bool> DeleteKeyAsync(Guid actorUserId, Guid keyId, CancellationToken cancellationToken);
    Task<AdminAiApiKeyTestResponse?> TestKeyAsync(Guid keyId, string? modelId, CancellationToken cancellationToken);
    Task<IReadOnlyCollection<DiscoveredProviderModelResponse>?> DiscoverModelsForKeyAsync(Guid keyId, CancellationToken cancellationToken);

    Task<IReadOnlyCollection<AdminAiModelProfileResponse>> ListModelsAsync(CancellationToken cancellationToken);
    Task<AdminAiModelProfileResponse> UpsertModelAsync(Guid actorUserId, Guid? id, UpsertAdminAiModelProfileRequest request, CancellationToken cancellationToken);
    Task<bool> DeleteModelAsync(Guid actorUserId, Guid id, CancellationToken cancellationToken);

    Task<AdminAiAnalyticsResponse> GetAnalyticsAsync(CancellationToken cancellationToken);
}

public sealed class AdminAiAssistantService(
    IAiAssistantRepository aiRepository,
    IAdministrationRepository administrationRepository,
    IAiSecretEncryptionService secretProtector,
    ILlmGateway llmGateway,
    IUnitOfWork unitOfWork) : IAdminAiAssistantService
{
    public async Task<AdminAiSystemConfigResponse> GetConfigAsync(CancellationToken cancellationToken)
    {
        var config = await aiRepository.GetOrCreateSystemConfigAsync(cancellationToken);
        return MapConfig(config);
    }

    public async Task<AdminAiSystemConfigResponse> UpdateConfigAsync(Guid actorUserId, UpdateAdminAiSystemConfigRequest request, CancellationToken cancellationToken)
    {
        var config = await aiRepository.GetOrCreateSystemConfigAsync(cancellationToken);
        var blockedJson = JsonSerializer.Serialize(
            request.BlockedTopics.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().ToArray());

        config.Update(
            request.IsEnabled,
            request.AllowGuestAccess,
            request.AllowUserModelSwitch,
            request.EnableUiActionExecution,
            request.DefaultFastModelProfileId,
            request.DefaultDeepModelProfileId,
            request.Temperature,
            request.MaxOutputTokens,
            request.CustomSystemInstructions,
            blockedJson,
            request.ProactiveNudgesEnabled,
            request.NudgeCooldownMinutes,
            request.GuestHourlyMessageLimit,
            request.RoleQuotasJson,
            request.EnableAgentUiControl,
            request.MaxAgentSteps > 0 ? request.MaxAgentSteps : 15,
            request.AgentRunTokenBudget > 0 ? request.AgentRunTokenBudget : 120000);

        administrationRepository.AddAuditLog(new AuditLog(
            actorUserId,
            AuditActions.AiConfigUpdated,
            nameof(AiSystemConfig),
            config.Id.ToString(),
            null,
            null,
            null,
            null,
            null,
            JsonSerializer.Serialize(new { request.IsEnabled, request.AllowGuestAccess, request.AllowUserModelSwitch }),
            DateTimeOffset.UtcNow));

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return MapConfig(config);
    }

    public async Task<IReadOnlyCollection<AdminAiApiKeyResponse>> ListKeysAsync(CancellationToken cancellationToken)
    {
        var keys = await aiRepository.ListApiKeysAsync(activeOnly: false, cancellationToken);
        return keys.Select(MapKey).ToList();
    }

    public async Task<AdminAiApiKeyResponse> CreateKeyAsync(Guid actorUserId, CreateAdminAiApiKeyRequest request, CancellationToken cancellationToken)
    {
        var provider = ParseProvider(request.Provider);
        var encrypted = secretProtector.Encrypt(request.ApiKey);
        var mask = secretProtector.Mask(request.ApiKey);
        var entity = new AiApiKey(provider, request.Label, request.BaseUrl, encrypted, mask, request.Priority, request.IsActive);

        await aiRepository.AddApiKeyAsync(entity, cancellationToken);
        administrationRepository.AddAuditLog(new AuditLog(
            actorUserId,
            AuditActions.AiApiKeyUpdated,
            nameof(AiApiKey),
            entity.Id.ToString(),
            null,
            null,
            null,
            null,
            null,
            JsonSerializer.Serialize(new { action = "created", provider = provider.ToString(), label = entity.Label }),
            DateTimeOffset.UtcNow));

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return MapKey(entity);
    }

    public async Task<AdminAiApiKeyResponse?> UpdateKeyAsync(Guid actorUserId, Guid keyId, UpdateAdminAiApiKeyRequest request, CancellationToken cancellationToken)
    {
        var entity = await aiRepository.GetApiKeyAsync(keyId, cancellationToken);
        if (entity is null) return null;

        entity.UpdateMetadata(request.Label, request.BaseUrl, request.Priority, request.IsActive);
        if (!string.IsNullOrWhiteSpace(request.ApiKey))
        {
            entity.ReplaceSecret(secretProtector.Encrypt(request.ApiKey), secretProtector.Mask(request.ApiKey));
        }

        administrationRepository.AddAuditLog(new AuditLog(
            actorUserId,
            AuditActions.AiApiKeyUpdated,
            nameof(AiApiKey),
            entity.Id.ToString(),
            null,
            null,
            null,
            null,
            null,
            JsonSerializer.Serialize(new { action = "updated", entity.IsActive, entity.Priority }),
            DateTimeOffset.UtcNow));

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return MapKey(entity);
    }

    public async Task<bool> DeleteKeyAsync(Guid actorUserId, Guid keyId, CancellationToken cancellationToken)
    {
        var entity = await aiRepository.GetApiKeyAsync(keyId, cancellationToken);
        if (entity is null) return false;

        aiRepository.RemoveApiKey(entity);
        administrationRepository.AddAuditLog(new AuditLog(
            actorUserId,
            AuditActions.AiApiKeyUpdated,
            nameof(AiApiKey),
            keyId.ToString(),
            null,
            null,
            null,
            null,
            null,
            "{\"action\":\"deleted\"}",
            DateTimeOffset.UtcNow));

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<AdminAiApiKeyTestResponse?> TestKeyAsync(Guid keyId, string? modelId, CancellationToken cancellationToken)
    {
        var entity = await aiRepository.GetApiKeyAsync(keyId, cancellationToken);
        if (entity is null) return null;

        var rawKey = secretProtector.Decrypt(entity.EncryptedKey);
        var result = await llmGateway.TestKeyAsync(entity, rawKey, modelId, cancellationToken);
        if (result.Success)
        {
            entity.RecordSuccess(result.LatencyMs, 0);
        }
        else
        {
            entity.RecordFailure(result.Message, cooldownDuration: null);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return result;
    }

    public async Task<IReadOnlyCollection<DiscoveredProviderModelResponse>?> DiscoverModelsForKeyAsync(Guid keyId, CancellationToken cancellationToken)
    {
        var entity = await aiRepository.GetApiKeyAsync(keyId, cancellationToken);
        if (entity is null) return null;

        var rawKey = secretProtector.Decrypt(entity.EncryptedKey);
        var registered = (await aiRepository.ListModelProfilesAsync(enabledOnly: false, cancellationToken))
            .Where(m => m.Provider == entity.Provider)
            .Select(m => m.ModelId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return await llmGateway.DiscoverProviderModelsAsync(entity, rawKey, registered, cancellationToken);
    }

    public async Task<IReadOnlyCollection<AdminAiModelProfileResponse>> ListModelsAsync(CancellationToken cancellationToken)
    {
        var models = await aiRepository.ListModelProfilesAsync(enabledOnly: false, cancellationToken);
        return models.Select(MapModel).ToList();
    }

    public async Task<AdminAiModelProfileResponse> UpsertModelAsync(Guid actorUserId, Guid? id, UpsertAdminAiModelProfileRequest request, CancellationToken cancellationToken)
    {
        var provider = ParseProvider(request.Provider);
        var tier = Enum.TryParse<AiRoutingTier>(request.RecommendedTier, true, out var parsedTier)
            ? parsedTier
            : AiRoutingTier.FAST_INTERACTIVE;

        AiModelProfile? entity = null;
        if (id.HasValue)
        {
            entity = await aiRepository.GetModelProfileAsync(id.Value, cancellationToken);
        }
        entity ??= await aiRepository.FindModelProfileByProviderAndIdAsync(provider, request.ModelId.Trim(), cancellationToken);

        if (entity is null)
        {
            entity = new AiModelProfile(
                provider,
                request.ModelId,
                request.DisplayName,
                request.Description,
                request.BadgeLabel,
                tier,
                request.SupportsToolCalling,
                request.SupportsVision,
                request.IsEnabled,
                request.IsUserSelectable,
                request.SortOrder);
            await aiRepository.AddModelProfileAsync(entity, cancellationToken);
        }
        else
        {
            entity.Update(
                request.DisplayName,
                request.Description,
                request.BadgeLabel,
                tier,
                request.SupportsToolCalling,
                request.SupportsVision,
                request.IsEnabled,
                request.IsUserSelectable,
                request.SortOrder);
        }

        administrationRepository.AddAuditLog(new AuditLog(
            actorUserId,
            AuditActions.AiModelUpdated,
            nameof(AiModelProfile),
            entity.Id.ToString(),
            null,
            null,
            null,
            null,
            null,
            JsonSerializer.Serialize(new { provider = provider.ToString(), entity.ModelId, entity.IsEnabled }),
            DateTimeOffset.UtcNow));

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return MapModel(entity);
    }

    public async Task<bool> DeleteModelAsync(Guid actorUserId, Guid id, CancellationToken cancellationToken)
    {
        var entity = await aiRepository.GetModelProfileAsync(id, cancellationToken);
        if (entity is null) return false;

        aiRepository.RemoveModelProfile(entity);
        administrationRepository.AddAuditLog(new AuditLog(
            actorUserId,
            AuditActions.AiModelUpdated,
            nameof(AiModelProfile),
            id.ToString(),
            null,
            null,
            null,
            null,
            null,
            "{\"action\":\"deleted\"}",
            DateTimeOffset.UtcNow));

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<AdminAiAnalyticsResponse> GetAnalyticsAsync(CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var todayStart = new DateTimeOffset(now.Date, TimeSpan.Zero);
        var weekStart = todayStart.AddDays(-13);
        var sevenDaysAgo = todayStart.AddDays(-6);

        var agg = await aiRepository.GetUsageAnalyticsAggregateAsync(weekStart, cancellationToken);
        var keys = await aiRepository.ListApiKeysAsync(activeOnly: false, cancellationToken);
        var models = await aiRepository.ListModelProfilesAsync(enabledOnly: false, cancellationToken);

        var bucketByDay = agg.DailyBuckets.ToDictionary(b => (b.Year, b.Month, b.Day));
        bucketByDay.TryGetValue((todayStart.Year, todayStart.Month, todayStart.Day), out var todayBucket);

        var dailyTrend = Enumerable.Range(0, 14)
            .Select(offset => todayStart.AddDays(-13 + offset))
            .Select(day =>
            {
                bucketByDay.TryGetValue((day.Year, day.Month, day.Day), out var b);
                return new AiDailyUsagePoint(
                    day.ToString("dd/MM"),
                    b?.Requests ?? 0,
                    b?.Tokens ?? 0,
                    b?.GuardrailBlocked ?? 0);
            })
            .ToList();

        var last7Days = agg.DailyBuckets
            .Where(b => new DateTimeOffset(b.Year, b.Month, b.Day, 0, 0, 0, TimeSpan.Zero) >= sevenDaysAgo)
            .ToList();

        var recentLogs = agg.RecentLogs
            .Select(l => new AdminAiUsageLogItemResponse(
                l.Id,
                l.UserId,
                l.GuestSessionId,
                l.ActorRole,
                l.Provider,
                l.ModelId,
                l.PromptTokens,
                l.CompletionTokens,
                l.LatencyMs,
                l.WasGuardrailBlocked,
                l.GuardrailReason,
                l.ToolsInvokedJson,
                l.MutatingActionExecuted,
                l.OutcomeStatus,
                l.ClientRoute,
                l.CreatedAt))
            .ToList();

        return new AdminAiAnalyticsResponse(
            todayBucket?.Requests ?? 0,
            todayBucket?.Tokens ?? 0,
            keys.Count(k => k.IsActive && (k.CooldownUntil is null || k.CooldownUntil <= now)),
            keys.Count,
            models.Count(m => m.IsEnabled),
            last7Days.Sum(b => b.GuardrailBlocked),
            last7Days.Sum(b => b.MutatingActions),
            dailyTrend,
            agg.ByRole,
            agg.ByModel,
            recentLogs);
    }

    private static AiProviderKind ParseProvider(string provider) =>
        Enum.TryParse<AiProviderKind>(provider, true, out var parsed) ? parsed : AiProviderKind.GEMINI;

    private static AdminAiSystemConfigResponse MapConfig(AiSystemConfig config)
    {
        IReadOnlyCollection<string> blockedTopics;
        try
        {
            blockedTopics = JsonSerializer.Deserialize<string[]>(config.BlockedTopicsJson) ?? [];
        }
        catch (JsonException)
        {
            blockedTopics = [];
        }

        return new AdminAiSystemConfigResponse(
            config.IsEnabled,
            config.AllowGuestAccess,
            config.AllowUserModelSwitch,
            config.EnableUiActionExecution,
            config.DefaultFastModelProfileId,
            config.DefaultDeepModelProfileId,
            config.Temperature,
            config.MaxOutputTokens,
            config.CustomSystemInstructions,
            blockedTopics,
            config.ProactiveNudgesEnabled,
            config.NudgeCooldownMinutes,
            config.GuestHourlyMessageLimit,
            config.RoleQuotasJson,
            config.UpdatedAt,
            config.EnableAgentUiControl,
            config.MaxAgentSteps,
            config.AgentRunTokenBudget);
    }

    private static AdminAiApiKeyResponse MapKey(AiApiKey key) => new(
        key.Id,
        key.Provider.ToString(),
        key.Label,
        key.BaseUrl,
        key.KeyMask,
        key.Priority,
        key.IsActive,
        key.CooldownUntil,
        key.LastUsedAt,
        key.LastFailedAt,
        key.LastLatencyMs,
        key.LastErrorMessage,
        key.TotalTokensUsed,
        key.TotalRequests,
        key.FailedRequests,
        key.CreatedAt);

    public static AdminAiModelProfileResponse MapModel(AiModelProfile model) => new(
        model.Id,
        model.Provider.ToString(),
        model.ModelId,
        model.DisplayName,
        model.Description,
        model.BadgeLabel,
        model.RecommendedTier.ToString(),
        model.SupportsToolCalling,
        model.SupportsVision,
        model.IsEnabled,
        model.IsUserSelectable,
        model.SortOrder);
}
