using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Logging;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// A <see cref="CachedAttribute"/> read's results over .NET's <see cref="HybridCache"/>: this process's memory, and the app's
/// <c>IDistributedCache</c> where it registers one (Redis, Valkey). Levee runs the read itself, so HybridCache only stores:
/// a lookup never runs a factory, and a result is kept once its transaction ended.
/// </summary>
internal sealed partial class HybridReadCache(HybridCache cache, ILogger<HybridReadCache> log) : IReadCache
{
    private static readonly HybridCacheEntryOptions Lookup = new()
    {
        Flags = HybridCacheEntryFlags.DisableLocalCacheWrite | HybridCacheEntryFlags.DisableDistributedCacheWrite,
    };

    public async ValueTask<string?> GetAsync(string key, CancellationToken ct)
    {
        try
        {
            return await cache.GetOrCreateAsync<string?>(key, static _ => ValueTask.FromResult<string?>(null), Lookup, cancellationToken: ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogUnreachable(log, e);
            return null;
        }
    }

    public ValueTask SetAsync(string key, string result, TimeSpan expiry, bool local, CancellationToken ct) =>
        cache.SetAsync(key, result, new HybridCacheEntryOptions
        {
            Expiration = expiry,
            LocalCacheExpiration = expiry,
            Flags = local ? HybridCacheEntryFlags.DisableDistributedCache : HybridCacheEntryFlags.None,
        }, cancellationToken: ct);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A kept read couldn't be looked up, so it was read again")]
    private static partial void LogUnreachable(ILogger logger, Exception exception);
}
