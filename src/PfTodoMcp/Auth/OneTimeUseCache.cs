using Microsoft.Extensions.Caching.Memory;

namespace PfTodoMcp.Auth;

/// <summary>
/// Marca códigos de autorización y refresh tokens ya usados, para rechazar repeticiones.
/// Vive en memoria: pensado para una sola instancia del servidor.
/// </summary>
internal sealed class OneTimeUseCache(IMemoryCache cache, TimeProvider time)
{
    private readonly Lock _gate = new();

    /// <summary>Devuelve true la primera vez que se ve el id; false si ya se usó.</summary>
    public bool TryUse(string kind, string id, DateTimeOffset expiresAt)
    {
        var key = $"used:{kind}:{id}";
        lock (_gate)
        {
            if (cache.TryGetValue(key, out _))
                return false;
            // Se guarda al menos hasta que el código o token vence (con margen), medido con el reloj de la app.
            var ttl = expiresAt - time.GetUtcNow();
            cache.Set(key, true, ttl < TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : ttl + TimeSpan.FromMinutes(1));
            return true;
        }
    }
}
