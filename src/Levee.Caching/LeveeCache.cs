using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Levee.Caching;

/// <summary>
/// <see cref="ICache"/> over HybridCache, which only stores: Levee runs every factory itself, in the operation that reads, and
/// decides what's published and where. One per process, so an adapter of any lifetime takes it: which operation is asking is
/// read from the handler running, never held.
/// </summary>
internal sealed partial class LeveeCache(HybridCache hybrid, IOptions<HybridCacheOptions> options, TimeProvider time, ILoggerFactory? logs = null) : ICache
{
    private const string Hit = "hit";
    private const string Miss = "miss";

    /// <summary>
    /// How far apart two nodes' clocks may be: a generation an invalidation made this close to an operation's start may have
    /// followed a read the operation made before it began caching, so what it read isn't published. The generation in the
    /// entry's key holds the race whatever the clocks say; this covers what a factory answers from a read made earlier.
    /// </summary>
    private static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(2);

    private readonly ILogger _log = (logs ?? NullLoggerFactory.Instance).CreateLogger<LeveeCache>();

    private readonly ConditionalWeakTable<OperationContext, Pending> _pending = [];

    public async Task<Result<TValue>> GetOrCreateAsync<TValue>(ICacheKey<TValue> key, Func<CancellationToken, Task<Result<TValue>>> factory, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(factory);
        var operation = Running(key.GetType(), "read from");
        var declared = KeyType.Of(key.GetType());
        var holder = declared.Holder(Target(operation), operation.Scope);
        var members = declared.Members(key);
        var typeGeneration = declared.TypeGeneration(holder);
        var entryGeneration = declared.EntryGeneration(holder, members);
        if (_pending.TryGetValue(operation, out var pending) && pending.Covers(typeGeneration, entryGeneration))
        {
            // Invalidated by this operation already: what's kept is what it changed.
            Telemetry.Cached(declared.Name, Miss, _log);
            return await factory(ct);
        }
        // Read before the factory runs, so an invalidation that lands while it runs moves the entry somewhere else.
        var type = await GenerationAsync(typeGeneration, declared, ct);
        var entry = await GenerationAsync(entryGeneration, declared, ct);
        var at = declared.Entry(holder, members, type, entry);
        if (await KeptAsync(at, declared, ct) is { } kept)
        {
            Telemetry.Cached(declared.Name, Hit, _log);
            return Result<TValue>.Success(JsonSerializer.Deserialize<TValue>(kept, LeveeJson.Options)!);
        }
        Telemetry.Cached(declared.Name, Miss, _log);
        var made = await factory(ct);
        // A write's transaction sees its own rows before they commit: what it reads is kept by no one.
        if (!made.IsSuccess || !operation.Scope.ReadOnly)
        {
            return made;
        }
        var payload = Payload(declared, made.Value);
        if (payload.Length > options.Value.MaximumPayloadBytes)
        {
            LogTooLarge(_log, declared.Name, payload.Length, options.Value.MaximumPayloadBytes);
            return made;
        }
        // Published once the read commits: one COMMIT refuses (a change it flushed that a read may not make) is never kept.
        operation.AfterCommit(() => PublishAsync(operation, declared, at, payload, (typeGeneration, type), (entryGeneration, entry)), unconfirmed: false);
        return made;
    }

    public async Task<TValue> GetOrCreateAsync<TValue>(ICacheKey<TValue> key, Func<CancellationToken, Task<TValue>> factory, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(factory);
        var got = await GetOrCreateAsync(key, async c => Result<TValue>.Success(await factory(c)), ct);
        return got.Value;
    }

    public void Invalidate(ICacheKey key, string? inScope = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        var declared = KeyType.Of(key.GetType());
        var (operation, holders) = Changing(declared, inScope);
        var members = declared.Members(key);
        Invalidating(operation, declared, holders.Select(h => declared.EntryGeneration(h, members)));
    }

    public void InvalidateAll<TKey>(string? inScope = null)
        where TKey : ICacheKey
    {
        var declared = KeyType.Of(typeof(TKey));
        var (operation, holders) = Changing(declared, inScope);
        Invalidating(operation, declared, holders.Select(declared.TypeGeneration));
    }

    /// <summary>The operation whose handler is running, which every read and invalidation is held to; refused anywhere else.</summary>
    private static OperationContext Running(Type key, string doing) => AmbientOperation.Current switch
    {
        OperationContext operation => operation,
        { } stream => throw new InvalidOperationException(CacheChecks.InStream.Format(key.Name, doing, stream.Descriptor.Name)),
        null => throw new InvalidOperationException(CacheChecks.OutsideHandler.Format(key.Name, doing,
            AmbientOperation.Checking ? "in an access policy or an admission"
            : AmbientOperation.Expired ? "from a task its handler left running"
            : "outside any operation")),
    };

    private static string Target(OperationContext operation) => operation.Unit?.Target ?? "";

    /// <summary>
    /// Where an invalidation reaches: the entry in its operation's scope, or in the one a platform operation names; and the
    /// platform's own, whose entries read every scope's rows, so a scope's write drops what a platform read of it kept.
    /// </summary>
    private static (OperationContext Operation, IReadOnlyList<string> Holders) Changing(KeyType declared, string? inScope)
    {
        var operation = Running(declared.Key, "invalidated in");
        var target = Target(operation);
        WorkScope scope;
        if (inScope is null || (!declared.Shared && inScope == operation.Scope.Key))
        {
            scope = operation.Scope;
        }
        else
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(inScope);
            if (declared.Shared)
            {
                throw new InvalidOperationException(CacheChecks.SharedInScope.Format(operation.Descriptor.Name, declared.Key.Name, inScope));
            }
            if (!operation.Scope.Platform)
            {
                throw new InvalidOperationException(CacheChecks.ElsewhereFromScope.Format(operation.Descriptor.Name, declared.Key.Name, inScope,
                    operation.Scope.Key is { } key ? $"the scope {key}" : "no one's scope"));
            }
            scope = new WorkScope(inScope, ReadOnly: false);
        }
        var holder = declared.Holder(target, scope);
        var platform = KeyType.PlatformHolder(target);
        return (operation, holder == platform || declared.Shared ? [holder] : [holder, platform]);
    }

    /// <summary>Each generation moved on once the operation commits, each on its own, so one the store refuses leaves the rest.</summary>
    private void Invalidating(OperationContext operation, KeyType declared, IEnumerable<string> generations)
    {
        var pending = _pending.GetOrCreateValue(operation);
        foreach (var generation in generations)
        {
            if (pending.Add(generation))
            {
                // A commit whose answer was lost may have committed: moving on for nothing costs a read.
                operation.AfterCommit(() => hybrid.SetAsync(generation, Generation.Invalidated(time.GetUtcNow()).ToString(), Generations(declared), null,
                    CancellationToken.None).AsTask(), unconfirmed: true);
            }
        }
    }

    /// <summary>
    /// Kept only if nothing invalidated it since its fill began (its generations are the ones it read), and nothing did since
    /// shortly before the operation began, which a read before the fill could have predated. Under the generations it read in
    /// any case, so a race between this check and the write lands where no reader looks.
    /// </summary>
    private async Task PublishAsync(OperationContext operation, KeyType declared, string at, byte[] payload,
        (string Key, Generation Read) type, (string Key, Generation Read) entry)
    {
        var since = (operation.Now - ClockSkew).ToUnixTimeMilliseconds();
        foreach (var (key, read) in new[] { type, entry })
        {
            if (read.At >= since || await GenerationAsync(key, declared, CancellationToken.None) != read)
            {
                return;
            }
        }
        await hybrid.SetAsync(at, payload, declared.Fill, null, CancellationToken.None);
    }

    /// <summary>
    /// What's kept at <paramref name="at"/>, from this process's memory or the distributed store (which this process then keeps
    /// until the key's local expiry), or null. Never a factory of HybridCache's: one that throws keeps nothing, where one that
    /// answered null would keep the miss, hiding what another process publishes there.
    /// </summary>
    private async Task<byte[]?> KeptAsync(string at, KeyType declared, CancellationToken ct)
    {
        try
        {
            return await hybrid.GetOrCreateAsync<byte[]>(at, static _ => throw new Absent(), declared.Fill, null, ct);
        }
        catch (Absent)
        {
            return null;
        }
    }

    /// <summary>
    /// A generation as this process last read it, or a new one where there's none anywhere: never one used before, so an entry
    /// made under a generation that's gone is never read again.
    /// </summary>
    private async Task<Generation> GenerationAsync(string key, KeyType declared, CancellationToken ct) =>
        Generation.Parse(await hybrid.GetOrCreateAsync(key, static _ => ValueTask.FromResult(Generation.Made().ToString()), Generations(declared), null, ct))
            ?? throw new InvalidOperationException($"{key} holds no generation Levee wrote.");

    /// <summary>
    /// A generation outlives the entries made under it, and this process rereads it after the key's local expiry, which is how
    /// long another process may answer what was invalidated here.
    /// </summary>
    private HybridCacheEntryOptions Generations(KeyType declared) => new()
    {
        Expiration = declared.Fill.Expiration is { } kept && kept > TimeSpan.FromDays(1) ? kept : TimeSpan.FromDays(1),
        LocalCacheExpiration = declared.Local ?? options.Value.DefaultEntryOptions?.LocalCacheExpiration ?? options.Value.DefaultEntryOptions?.Expiration
            ?? TimeSpan.FromMinutes(5),
    };

    /// <summary>
    /// The value as the contract wire writes it: what's stored, so every read is a copy of its own. What it holds as it's
    /// written is held to the marks, its members' own types included, not only what its declared type says.
    /// </summary>
    private static byte[] Payload<TValue>(KeyType declared, TValue value)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(value, LeveeJson.Options);
        if (value is null)
        {
            return payload;
        }
        if (LeveeJson.FindSecretIn(value, typeof(TValue)) is { } secret)
        {
            throw new InvalidOperationException(CacheChecks.CachedSecret.Format(declared.Key.Name, typeof(TValue).Name, secret));
        }
        if (!declared.Expires && LeveeJson.Redact(value, typeof(TValue)) != System.Text.Encoding.UTF8.GetString(payload))
        {
            throw new InvalidOperationException(CacheChecks.PersonalWrittenWithoutExpiry.Format(declared.Key.Name, typeof(TValue).Name));
        }
        return payload;
    }

    /// <summary>What an operation invalidated: each generation once, and read through to its factory for the rest of it.</summary>
    private sealed class Pending
    {
        private readonly HashSet<string> _generations = new(StringComparer.Ordinal);

        public bool Add(string generation)
        {
            lock (_generations)
            {
                return _generations.Add(generation);
            }
        }

        public bool Covers(string type, string entry)
        {
            lock (_generations)
            {
                return _generations.Contains(type) || _generations.Contains(entry);
            }
        }
    }

    private sealed class Absent : Exception;

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Key}'s value was {Bytes} bytes, over HybridCache's MaximumPayloadBytes ({Limit}): answered, not kept")]
    private static partial void LogTooLarge(ILogger logger, string key, int bytes, long limit);
}
