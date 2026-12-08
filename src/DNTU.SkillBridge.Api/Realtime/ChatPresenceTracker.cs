using System.Collections.Concurrent;
using System.Collections.Immutable;
using DNTU.SkillBridge.Application.Chat;

namespace DNTU.SkillBridge.Api.Realtime;

/// <summary>PresenceTracker in-memory thread-safe (single-node). Sẵn sàng thay Redis backplane khi scale-out.</summary>
public sealed class ChatPresenceTracker : IChatPresenceTracker
{
    private readonly ConcurrentDictionary<Guid, ImmutableHashSet<string>> connections = new();

    public bool Connect(Guid userId, string connectionId)
    {
        var becameOnline = false;
        connections.AddOrUpdate(
            userId,
            _ =>
            {
                becameOnline = true;
                return ImmutableHashSet.Create(StringComparer.Ordinal, connectionId);
            },
            (_, existing) =>
            {
                becameOnline = existing.IsEmpty;
                return existing.Add(connectionId);
            });
        return becameOnline;
    }

    public bool Disconnect(Guid userId, string connectionId)
    {
        var wentOffline = false;
        while (connections.TryGetValue(userId, out var existing))
        {
            var updated = existing.Remove(connectionId);
            if (updated.IsEmpty)
            {
                if (connections.TryRemove(new KeyValuePair<Guid, ImmutableHashSet<string>>(userId, existing)))
                {
                    wentOffline = true;
                    break;
                }
            }
            else if (connections.TryUpdate(userId, updated, existing))
            {
                wentOffline = false;
                break;
            }
        }

        return wentOffline;
    }

    public bool IsOnline(Guid userId) =>
        connections.TryGetValue(userId, out var set) && !set.IsEmpty;

    public IReadOnlyCollection<Guid> GetOnlineUserIds(IReadOnlyCollection<Guid> userIds) =>
        userIds.Where(IsOnline).ToList();

    public IReadOnlyCollection<Guid> GetAllOnlineUserIds() =>
        connections.Where(kv => !kv.Value.IsEmpty).Select(kv => kv.Key).ToList();
}
