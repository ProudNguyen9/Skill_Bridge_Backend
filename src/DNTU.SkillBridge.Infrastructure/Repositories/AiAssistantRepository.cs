using DNTU.SkillBridge.Application.AiAssistant.Abstractions;
using DNTU.SkillBridge.Domain.AiAssistant;
using DNTU.SkillBridge.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DNTU.SkillBridge.Infrastructure.Repositories;

public sealed class AiAssistantRepository(AppDbContext dbContext) : IAiAssistantRepository
{
    public async Task<AiSystemConfig> GetOrCreateSystemConfigAsync(CancellationToken cancellationToken)
    {
        var config = await dbContext.AiSystemConfigs.FirstOrDefaultAsync(cancellationToken);
        if (config is not null) return config;

        config = AiSystemConfig.CreateDefault();
        dbContext.AiSystemConfigs.Add(config);
        await dbContext.SaveChangesAsync(cancellationToken);
        return config;
    }

    public async Task<IReadOnlyList<AiApiKey>> ListApiKeysAsync(bool activeOnly, CancellationToken cancellationToken)
    {
        var query = dbContext.AiApiKeys.AsQueryable();
        if (activeOnly) query = query.Where(x => x.IsActive);
        return await query.OrderBy(x => x.Provider).ThenBy(x => x.Priority).ThenBy(x => x.CreatedAt).ToListAsync(cancellationToken);
    }

    public Task<AiApiKey?> GetApiKeyAsync(Guid id, CancellationToken cancellationToken) =>
        dbContext.AiApiKeys.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task AddApiKeyAsync(AiApiKey key, CancellationToken cancellationToken)
    {
        dbContext.AiApiKeys.Add(key);
        return Task.CompletedTask;
    }

    public void RemoveApiKey(AiApiKey key) => dbContext.AiApiKeys.Remove(key);

    public async Task<IReadOnlyList<AiModelProfile>> ListModelProfilesAsync(bool enabledOnly, CancellationToken cancellationToken)
    {
        var query = dbContext.AiModelProfiles.AsNoTracking();
        if (enabledOnly) query = query.Where(x => x.IsEnabled);
        return await query.OrderBy(x => x.SortOrder).ThenBy(x => x.DisplayName).ToListAsync(cancellationToken);
    }

    public Task<AiModelProfile?> GetModelProfileAsync(Guid id, CancellationToken cancellationToken) =>
        dbContext.AiModelProfiles.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<AiModelProfile?> FindModelProfileByProviderAndIdAsync(AiProviderKind provider, string modelId, CancellationToken cancellationToken) =>
        dbContext.AiModelProfiles.FirstOrDefaultAsync(x => x.Provider == provider && x.ModelId == modelId, cancellationToken);

    public Task AddModelProfileAsync(AiModelProfile profile, CancellationToken cancellationToken)
    {
        dbContext.AiModelProfiles.Add(profile);
        return Task.CompletedTask;
    }

    public void RemoveModelProfile(AiModelProfile profile) => dbContext.AiModelProfiles.Remove(profile);

    public async Task<UserAiPreference> GetOrCreateUserPreferenceAsync(Guid userId, CancellationToken cancellationToken)
    {
        var pref = await dbContext.UserAiPreferences.FirstOrDefaultAsync(x => x.UserId == userId, cancellationToken);
        if (pref is not null) return pref;

        pref = new UserAiPreference(userId);
        dbContext.UserAiPreferences.Add(pref);
        await dbContext.SaveChangesAsync(cancellationToken);
        return pref;
    }

    public async Task<IReadOnlyList<AiChatSession>> ListUserSessionsAsync(Guid userId, int take, CancellationToken cancellationToken) =>
        await dbContext.AiChatSessions.AsNoTracking()
            .Where(s => s.UserId == userId && !s.IsArchived)
            .OrderByDescending(s => s.IsPinned)
            .ThenByDescending(s => s.LastMessageAt ?? s.CreatedAt)
            .Take(take)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<AiChatSession>> ListGuestSessionsAsync(string guestSessionId, int take, CancellationToken cancellationToken) =>
        await dbContext.AiChatSessions.AsNoTracking()
            .Where(s => s.GuestSessionId == guestSessionId && s.UserId == null && !s.IsArchived)
            .OrderByDescending(s => s.LastMessageAt ?? s.CreatedAt)
            .Take(take)
            .ToListAsync(cancellationToken);

    public async Task<AiChatSession?> GetSessionAsync(Guid sessionId, bool includeMessages, CancellationToken cancellationToken)
    {
        IQueryable<AiChatSession> query = dbContext.AiChatSessions;
        if (includeMessages)
        {
            query = query.Include(s => s.Messages.OrderBy(m => m.CreatedAt));
        }

        return await query.FirstOrDefaultAsync(s => s.Id == sessionId, cancellationToken);
    }

    public Task AddSessionAsync(AiChatSession session, CancellationToken cancellationToken)
    {
        dbContext.AiChatSessions.Add(session);
        return Task.CompletedTask;
    }

    public Task AddMessageAsync(AiChatMessage message, CancellationToken cancellationToken)
    {
        dbContext.AiChatMessages.Add(message);
        return Task.CompletedTask;
    }

    public Task<AiChatMessage?> GetMessageAsync(Guid messageId, CancellationToken cancellationToken) =>
        dbContext.AiChatMessages.Include(m => m.Session).FirstOrDefaultAsync(m => m.Id == messageId, cancellationToken);

    public async Task<int> ImportGuestSessionsToUserAsync(string guestSessionId, Guid userId, CancellationToken cancellationToken)
    {
        var sessions = await dbContext.AiChatSessions
            .Where(s => s.GuestSessionId == guestSessionId && s.UserId == null)
            .ToListAsync(cancellationToken);
        foreach (var session in sessions)
        {
            session.AttachToUser(userId);
        }

        return sessions.Count;
    }

    public Task AddPendingActionAsync(AiPendingAction pendingAction, CancellationToken cancellationToken)
    {
        dbContext.AiPendingActions.Add(pendingAction);
        return Task.CompletedTask;
    }

    public Task<AiPendingAction?> GetPendingActionAsync(Guid pendingActionId, CancellationToken cancellationToken) =>
        dbContext.AiPendingActions.FirstOrDefaultAsync(x => x.Id == pendingActionId, cancellationToken);

    public async Task<IReadOnlyList<AiPendingAction>> ListPendingActionsForSessionAsync(Guid sessionId, Guid userId, CancellationToken cancellationToken) =>
        await dbContext.AiPendingActions.AsNoTracking()
            .Where(x => x.SessionId == sessionId && x.UserId == userId)
            .OrderByDescending(x => x.CreatedAt)
            .Take(20)
            .ToListAsync(cancellationToken);

    public Task AddUsageLogAsync(AiUsageAndActionLog log, CancellationToken cancellationToken)
    {
        dbContext.AiUsageAndActionLogs.Add(log);
        return Task.CompletedTask;
    }

    public Task<int> CountUserRequestsSinceAsync(Guid userId, DateTimeOffset sinceUtc, CancellationToken cancellationToken) =>
        dbContext.AiUsageAndActionLogs.AsNoTracking()
            .CountAsync(x => x.UserId == userId && x.CreatedAt >= sinceUtc && !x.WasGuardrailBlocked, cancellationToken);

    public async Task<long> SumUserTokensSinceAsync(Guid userId, DateTimeOffset sinceUtc, CancellationToken cancellationToken) =>
        await dbContext.AiUsageAndActionLogs.AsNoTracking()
            .Where(x => x.UserId == userId && x.CreatedAt >= sinceUtc)
            .SumAsync(x => (long)x.PromptTokens + x.CompletionTokens, cancellationToken);

    public Task<int> CountGuestRequestsSinceAsync(string guestSessionId, DateTimeOffset sinceUtc, CancellationToken cancellationToken) =>
        dbContext.AiUsageAndActionLogs.AsNoTracking()
            .CountAsync(x => x.GuestSessionId == guestSessionId && x.CreatedAt >= sinceUtc && !x.WasGuardrailBlocked, cancellationToken);

    public async Task<IReadOnlyList<AiUsageAndActionLog>> ListUsageLogsSinceAsync(DateTimeOffset sinceUtc, int take, CancellationToken cancellationToken) =>
        await dbContext.AiUsageAndActionLogs.AsNoTracking()
            .Where(x => x.CreatedAt >= sinceUtc)
            .OrderByDescending(x => x.CreatedAt)
            .Take(take)
            .ToListAsync(cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => dbContext.SaveChangesAsync(cancellationToken);
}
