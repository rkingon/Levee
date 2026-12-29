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

/// <summary>
/// A provider action's sealed answers over .NET's <see cref="HybridCache"/>: the app's <c>IDistributedCache</c> alone where it
/// registers one, since a copy in each process's memory would outlive a later answer another process kept; this process's
/// memory where it registers none.
/// </summary>
internal sealed partial class HybridKeptStore(HybridCache cache, ILogger<HybridKeptStore> log, IServiceProvider services) : IKeptStore
{
    private static readonly HybridCacheEntryOptions Lookup = new()
    {
        Flags = HybridCacheEntryFlags.DisableLocalCacheWrite | HybridCacheEntryFlags.DisableDistributedCacheWrite,
    };

    private readonly Lazy<bool> _shared = new(() => services.GetService(typeof(Microsoft.Extensions.Caching.Distributed.IDistributedCache)) is not null);

    public async ValueTask<string?> GetAsync(string key, CancellationToken ct)
    {
        try
        {
            return await cache.GetOrCreateAsync<string?>(key, static _ => ValueTask.FromResult<string?>(null), Lookup, cancellationToken: ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Its type alone: what a store's failure says may quote what it was handed.
            LogUnreachable(log, e.GetType().Name);
            return null;
        }
    }

    public ValueTask SetAsync(string key, string sealedAnswer, TimeSpan expiry, CancellationToken ct) =>
        cache.SetAsync(key, sealedAnswer, new HybridCacheEntryOptions
        {
            Expiration = expiry,
            LocalCacheExpiration = expiry,
            Flags = _shared.Value ? HybridCacheEntryFlags.DisableLocalCache : HybridCacheEntryFlags.DisableDistributedCache,
        }, cancellationToken: ct);

    public ValueTask RemoveAsync(string key, CancellationToken ct) => cache.RemoveAsync(key, ct);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A vendor's kept answer couldn't be looked up ({Failure}), so it was asked again")]
    private static partial void LogUnreachable(ILogger logger, string failure);
}
