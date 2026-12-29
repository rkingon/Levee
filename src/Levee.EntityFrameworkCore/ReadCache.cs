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
/// registers one HybridCache keeps in, since a copy in each process's memory would outlive a later answer another process kept;
/// this process's memory where it registers none, or only .NET's in-memory one.
/// </summary>
internal sealed partial class HybridKeptStore(HybridCache cache, ILogger<HybridKeptStore> log, IServiceProvider services,
    Microsoft.Extensions.Options.IOptions<HybridCacheOptions> options) : IKeptStore
{
    // Logged once a process: every kept action whose answer is that large is asked of the vendor each time.
    private int _oversizeLogged;

    private static readonly HybridCacheEntryOptions Lookup = new()
    {
        Flags = HybridCacheEntryFlags.DisableLocalCacheWrite | HybridCacheEntryFlags.DisableDistributedCacheWrite,
    };

    // HybridCache takes no MemoryDistributedCache of exactly that type as its second level (what a web Host registers by
    // default): an entry kept "in the shared store alone" there would be kept nowhere.
    private readonly Lazy<bool> _shared = new(() => services.GetService(typeof(Microsoft.Extensions.Caching.Distributed.IDistributedCache)) is { } shared
        && shared.GetType() != typeof(Microsoft.Extensions.Caching.Distributed.MemoryDistributedCache));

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

    public ValueTask SetAsync(string key, string sealedAnswer, TimeSpan expiry, CancellationToken ct)
    {
        // HybridCache drops an entry over its largest from the shared store without a word (this process's memory keeps it).
        if (_shared.Value && System.Text.Encoding.UTF8.GetByteCount(sealedAnswer) is var bytes && bytes > options.Value.MaximumPayloadBytes)
        {
            if (Interlocked.Exchange(ref _oversizeLogged, 1) == 0)
            {
                LogOversize(log, bytes, options.Value.MaximumPayloadBytes);
            }
            return ValueTask.CompletedTask;
        }
        return cache.SetAsync(key, sealedAnswer, new HybridCacheEntryOptions
        {
            Expiration = expiry,
            LocalCacheExpiration = expiry,
            Flags = _shared.Value ? HybridCacheEntryFlags.DisableLocalCache : HybridCacheEntryFlags.DisableDistributedCache,
        }, cancellationToken: ct);
    }

    public ValueTask RemoveAsync(string key, CancellationToken ct) => cache.RemoveAsync(key, ct);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A vendor's kept answer couldn't be looked up ({Failure}), so it was asked again")]
    private static partial void LogUnreachable(ILogger logger, string failure);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A vendor's kept answer of {Bytes} bytes sealed is over the store's largest entry (HybridCacheOptions.MaximumPayloadBytes, {Largest}), so it isn't kept and is asked of the vendor each time; told once a process")]
    private static partial void LogOversize(ILogger logger, int bytes, long largest);
}
