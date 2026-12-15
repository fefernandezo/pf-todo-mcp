using Microsoft.Extensions.Caching.Memory;

namespace PfTodoMcp.Auth;

/// <summary>
/// Tracks authorization codes and refresh tokens that were already used, to reject replays.
/// Lives in memory: meant for a single server instance.
/// </summary>
internal sealed class OneTimeUseCache(IMemoryCache cache, TimeProvider time)
{
    private readonly Lock _gate = new();

    /// <summary>Returns true the first time the id is seen; false if it was already used.</summary>
    public bool TryUse(string kind, string id, DateTimeOffset expiresAt)
    {
        var key = $"used:{kind}:{id}";
        lock (_gate)
        {
            if (cache.TryGetValue(key, out _))
                return false;
            // Kept at least until the code or token expires (plus a margin), measured with the app's clock.
            var ttl = expiresAt - time.GetUtcNow();
            cache.Set(key, true, ttl < TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : ttl + TimeSpan.FromMinutes(1));
            return true;
        }
    }
}
