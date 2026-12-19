using DNTU.SkillBridge.Application.AiAssistant;
using DNTU.SkillBridge.Application.AiAssistant.Abstractions;
using DNTU.SkillBridge.Domain.AiAssistant;
using DNTU.SkillBridge.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace DNTU.SkillBridge.Infrastructure.Repositories;

public sealed class AiAssistantRepository(AppDbContext dbContext) : IAiAssistantRepository
{
    public Task<AiSystemConfig?> GetSystemConfigAsync(CancellationToken cancellationToken) =>
        dbContext.AiSystemConfigs.AsNoTracking().FirstOrDefaultAsync(cancellationToken);

    public async Task<AiSystemConfig> GetOrCreateSystemConfigAsync(CancellationToken cancellationToken)
    {
        var config = await dbContext.AiSystemConfigs.FirstOrDefaultAsync(cancellationToken);
        if (config is not null) return config;

        config = AiSystemConfig.CreateDefault();
        dbContext.AiSystemConfigs.Add(config);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return config;
        }
        catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
        {
            dbContext.Entry(config).State = EntityState.Detached;
            return await dbContext.AiSystemConfigs.FirstOrDefaultAsync(cancellationToken)
                   ?? AiSystemConfig.CreateDefault();
        }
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

    public Task<UserAiPreference?> GetUserPreferenceAsync(Guid userId, CancellationToken cancellationToken) =>
        dbContext.UserAiPreferences.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == userId, cancellationToken);

    public Task<bool> UserExistsAsync(Guid userId, CancellationToken cancellationToken) =>
        dbContext.Users.AsNoTracking().AnyAsync(u => u.Id == userId, cancellationToken);

    public async Task<UserAiPreference> GetOrCreateUserPreferenceAsync(Guid userId, CancellationToken cancellationToken)
    {
        var pref = await dbContext.UserAiPreferences.FirstOrDefaultAsync(x => x.UserId == userId, cancellationToken);
        if (pref is not null) return pref;

        if (!await dbContext.Users.AsNoTracking().AnyAsync(u => u.Id == userId, cancellationToken))
        {
            throw new UnauthorizedAccessException("Tài khoản không tồn tại hoặc phiên đăng nhập đã hết hiệu lực.");
        }

        pref = new UserAiPreference(userId);
        dbContext.UserAiPreferences.Add(pref);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return pref;
        }
        catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
        {
            dbContext.Entry(pref).State = EntityState.Detached;
            return await dbContext.UserAiPreferences.FirstOrDefaultAsync(x => x.UserId == userId, cancellationToken)
                   ?? throw new InvalidOperationException("Không thể tải tùy chọn trợ lý AI của người dùng.");
        }
        catch (DbUpdateException ex) when (IsForeignKeyViolation(ex))
        {
            dbContext.Entry(pref).State = EntityState.Detached;
            throw new UnauthorizedAccessException("Tài khoản không tồn tại hoặc phiên đăng nhập đã hết hiệu lực.", ex);
        }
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

    public Task<AiChatSession?> GetSessionAsync(Guid sessionId, bool includeMessages, CancellationToken cancellationToken) =>
        GetSessionAsync(sessionId, includeMessages, null, cancellationToken);

    public async Task<AiChatSession?> GetSessionAsync(
        Guid sessionId,
        bool includeMessages,
        int? recentMessageLimit,
        CancellationToken cancellationToken)
    {
        IQueryable<AiChatSession> query = dbContext.AiChatSessions;
        if (includeMessages)
        {
            query = recentMessageLimit is > 0
                ? query.Include(s => s.Messages.OrderByDescending(m => m.CreatedAt).Take(recentMessageLimit.Value))
                : query.Include(s => s.Messages.OrderBy(m => m.CreatedAt));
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

    public Task AddAgentRunAsync(AiAgentRun run, CancellationToken cancellationToken)
    {
        dbContext.AiAgentRuns.Add(run);
        return Task.CompletedTask;
    }

    public Task<AiAgentRun?> GetAgentRunAsync(Guid runId, CancellationToken cancellationToken) =>
        dbContext.AiAgentRuns.FirstOrDefaultAsync(x => x.Id == runId, cancellationToken);

    public Task<AiAgentRun?> GetLatestActiveAgentRunForUserAsync(Guid userId, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        return dbContext.AiAgentRuns
            .Where(x =>
                x.UserId == userId
                && (x.Status == AiAgentRunStatus.RUNNING
                    || x.Status == AiAgentRunStatus.AWAITING_CLIENT
                    || x.Status == AiAgentRunStatus.AWAITING_CONFIRMATION)
                && x.ExpiresAt > now)
            .OrderByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<int> MarkExpiredAgentRunsAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        var expired = await dbContext.AiAgentRuns
            .Where(x =>
                (x.Status == AiAgentRunStatus.RUNNING
                    || x.Status == AiAgentRunStatus.AWAITING_CLIENT
                    || x.Status == AiAgentRunStatus.AWAITING_CONFIRMATION)
                && x.ExpiresAt <= nowUtc)
            .ToListAsync(cancellationToken);
        foreach (var run in expired)
        {
            run.MarkExpired();
        }

        return expired.Count;
    }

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

    public async Task<AiUsageAnalyticsAggregate> GetUsageAnalyticsAggregateAsync(DateTimeOffset weekStartUtc, CancellationToken cancellationToken)
    {
        // EF Core 10 cannot reliably translate the grouped aggregate shapes below for SQL Server,
        // so the raw rows are projected once and aggregated in memory. The window is bounded to 14 days.
        var baseQuery = dbContext.AiUsageAndActionLogs.AsNoTracking().Where(x => x.CreatedAt >= weekStartUtc);

        var rawRows = await baseQuery
            .Select(x => new
            {
                x.CreatedAt,
                x.ActorRole,
                x.Provider,
                x.ModelId,
                x.PromptTokens,
                x.CompletionTokens,
                x.WasGuardrailBlocked,
                x.MutatingActionExecuted,
            })
            .ToListAsync(cancellationToken);

        var dailyBuckets = rawRows
            .GroupBy(x => new { x.CreatedAt.Year, x.CreatedAt.Month, x.CreatedAt.Day })
            .Select(g => new AiUsageDailyAggregate(
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                g.Count(),
                g.Sum(i => (long)i.PromptTokens + i.CompletionTokens),
                g.Count(i => i.WasGuardrailBlocked),
                g.Count(i => i.MutatingActionExecuted)))
            .ToList();

        var byRole = rawRows
            .GroupBy(x => x.ActorRole)
            .Select(g => new AiRoleUsagePoint(
                g.Key,
                g.Count(),
                g.Sum(i => (long)i.PromptTokens + i.CompletionTokens)))
            .OrderByDescending(x => x.Requests)
            .ToList();

        var byModel = rawRows
            .Where(x => x.ModelId != string.Empty)
            .GroupBy(x => new { x.Provider, x.ModelId })
            .Select(g => new AiProviderUsagePoint(
                g.Key.Provider,
                g.Key.ModelId,
                g.Count(),
                g.Sum(i => (long)i.PromptTokens + i.CompletionTokens)))
            .OrderByDescending(x => x.Tokens)
            .Take(10)
            .ToList();

        var recentLogs = await baseQuery
            .OrderByDescending(x => x.CreatedAt)
            .Take(60)
            .ToListAsync(cancellationToken);

        return new AiUsageAnalyticsAggregate(dailyBuckets, byRole, byModel, recentLogs);
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken) => dbContext.SaveChangesAsync(cancellationToken);

    public async Task<bool> TrySaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException ex) =>
        FindSqlException(ex)?.Number is 2601 or 2627;

    private static bool IsForeignKeyViolation(DbUpdateException ex) =>
        FindSqlException(ex)?.Number == 547;

    private static SqlException? FindSqlException(Exception ex)
    {
        for (Exception? current = ex; current is not null; current = current.InnerException)
        {
            if (current is SqlException sqlEx)
            {
                return sqlEx;
            }
        }
        return null;
    }
}
