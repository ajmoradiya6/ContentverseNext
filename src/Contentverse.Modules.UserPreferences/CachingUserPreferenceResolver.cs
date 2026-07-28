using System.Collections.Concurrent;
using Contentverse.Modules.Identity;

namespace Contentverse.Modules.UserPreferences;

public sealed class CachingUserPreferenceResolver(IUserPreferenceRepository repository, TimeSpan cacheDuration)
    : IUserPreferenceResolver
{
    private readonly ConcurrentDictionary<CacheKey, CacheEntry> cache = new();

    public async ValueTask<UserPreferenceSet> ResolveAllAsync(
        ApplicationUser user,
        Guid? roomId,
        CancellationToken cancellationToken = default)
    {
        var key = new CacheKey(user.TenantId, user.UserId, roomId);
        var now = DateTimeOffset.UtcNow;

        if (cache.TryGetValue(key, out var cached) && cached.ExpiresAt > now)
        {
            return cached.Value;
        }

        var value = await repository.ResolveAllAsync(user, roomId, cancellationToken);
        cache[key] = new CacheEntry(value, now.Add(cacheDuration));
        return value;
    }

    public void InvalidateUser(string tenantId, string externalUserId)
    {
        foreach (var key in cache.Keys.Where(key =>
                     string.Equals(key.TenantId, tenantId, StringComparison.OrdinalIgnoreCase) &&
                     string.Equals(key.ExternalUserId, externalUserId, StringComparison.Ordinal)))
        {
            cache.TryRemove(key, out _);
        }
    }

    public void InvalidateTenant(string tenantId)
    {
        foreach (var key in cache.Keys.Where(key =>
                     string.Equals(key.TenantId, tenantId, StringComparison.OrdinalIgnoreCase)))
        {
            cache.TryRemove(key, out _);
        }
    }

    private sealed record CacheKey(string TenantId, string ExternalUserId, Guid? RoomId);
    private sealed record CacheEntry(UserPreferenceSet Value, DateTimeOffset ExpiresAt);
}
