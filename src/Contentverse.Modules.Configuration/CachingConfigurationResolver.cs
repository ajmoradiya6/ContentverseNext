using System.Collections.Concurrent;

namespace Contentverse.Modules.Configuration;

public sealed class CachingConfigurationResolver(
    IConfigurationRepository repository,
    TimeSpan cacheDuration) : IConfigurationResolver
{
    private readonly ConcurrentDictionary<CacheKey, CacheEntry> cache = new();

    public async ValueTask<ResolvedConfigurationValue?> ResolveAsync(
        string tenantId,
        string? deploymentId,
        Guid? roomId,
        string settingKey,
        CancellationToken cancellationToken = default)
    {
        var key = new CacheKey(tenantId, deploymentId, roomId, settingKey);
        var now = DateTimeOffset.UtcNow;

        if (cache.TryGetValue(key, out var cached) && cached.ExpiresAt > now)
        {
            return cached.Value;
        }

        var value = await repository.ResolveAsync(tenantId, deploymentId, roomId, settingKey, cancellationToken);
        cache[key] = new CacheEntry(value, now.Add(cacheDuration));
        return value;
    }

    public void InvalidateTenant(string tenantId)
    {
        foreach (var key in cache.Keys.Where(key => string.Equals(key.TenantId, tenantId, StringComparison.OrdinalIgnoreCase)))
        {
            cache.TryRemove(key, out _);
        }
    }

    private sealed record CacheKey(string TenantId, string? DeploymentId, Guid? RoomId, string SettingKey);
    private sealed record CacheEntry(ResolvedConfigurationValue? Value, DateTimeOffset ExpiresAt);
}
