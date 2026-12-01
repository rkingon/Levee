namespace Levee;

/// <summary>A key of a cached value: <see cref="ICacheKey{TValue}"/> says which value, and this alone is what an invalidation takes.</summary>
public interface ICacheKey;

/// <summary>
/// The key of a cached <typeparamref name="TValue"/>: a record whose members are what the value depends on, written as the
/// contract wire writes them, so every call site makes one key one way and a member's type renamed fails the build where it's
/// made. Its entry is held to the scope of the operation that reads it, unless it's <see cref="CacheKeyAttribute.Shared"/>.
/// What else the value depends on (the caller, when a handler filters by them) is a member of the key.
/// </summary>
public interface ICacheKey<TValue> : ICacheKey;

/// <summary>How long a key's entries are kept, and who shares them. A key without it is its operation's whole scope key's alone, kept as the cache's defaults say.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
public sealed class CacheKeyAttribute : Attribute
{
    /// <summary>Seconds an entry is kept, in this process and in the distributed store; 0 for the cache's default. Required when the value holds <see cref="PersonalAttribute"/> data (LEVEE121).</summary>
    public int ExpirySeconds { get; set; }

    /// <summary>
    /// Seconds this process keeps what it read of the key's (an entry, and the generations that say whether it still stands),
    /// at most <see cref="ExpirySeconds"/>; 0 for the cache's default. An invalidation reaches the distributed store and this
    /// process, not another process's memory, so this bounds how long another process may answer what was invalidated.
    /// </summary>
    public int LocalExpirySeconds { get; set; }

    /// <summary>
    /// One entry for every scope: what no tenant owns (a vendor's answer, a row every scope shares), declared, never the
    /// default. What a scope's own read made, cached under a shared key, is answered to every other scope.
    /// </summary>
    public bool Shared { get; set; }

    /// <summary>
    /// One entry for every subscope of the operation's partition (<see cref="WorkScope.Partition"/>): a value read from tables
    /// isolated by partition (<c>EnableScopePartitionIsolation</c>), which a tenant's modes share, so a write in one mode drops
    /// what every mode reads. Declared, as the table is: a value read from a subscope's own rows, kept by partition, is answered
    /// to its partition's other subscopes.
    /// </summary>
    public bool ByPartition { get; set; }
}

/// <summary>
/// The app's cache: entries keyed by a declared <see cref="ICacheKey{TValue}"/> and held to the running operation's scope and
/// database, read in an operation's handler, published and invalidated as operations commit. Levee.Caching serves it, with
/// .NET's <c>HybridCache</c> as its store.
/// </summary>
[Brief("A value read often and changed rarely (a vendor's answer, a tenant's settings), kept between operations",
    Shape = "A key declared as a record of what the value depends on, ICacheKey<TValue> ([CacheKey(ExpirySeconds = 300)] for how long), read through ICache.GetOrCreateAsync in the handler, so its entry is the operation's scope's; a write that changes it calls ICache.Invalidate, applied once it commits. Levee.Caching's AddLeveeCaching where the app composes. Never HybridCache, IDistributedCache or IMemoryCache in Application or an Adapter.",
    Index = "an `ICacheKey<TValue>` record, read through `ICache.GetOrCreateAsync`",
    Doc = "docs/caching.md")]
public interface ICache
{
    /// <summary>
    /// The value <paramref name="key"/> holds in the running operation's scope and database, or what <paramref name="factory"/>
    /// answers, run in this operation. What a read's factory answers is kept once the read commits, unless the key was
    /// invalidated since the factory began; a failure isn't kept, nor a write's miss, since its transaction sees rows that may
    /// never commit. Concurrent misses each run their own factory: none answers another transaction's read.
    /// </summary>
    Task<Result<TValue>> GetOrCreateAsync<TValue>(ICacheKey<TValue> key, Func<CancellationToken, Task<Result<TValue>>> factory, CancellationToken ct);

    /// <summary>As the overload taking a <see cref="Result{T}"/>, for a factory that can't fail but by a bug.</summary>
    Task<TValue> GetOrCreateAsync<TValue>(ICacheKey<TValue> key, Func<CancellationToken, Task<TValue>> factory, CancellationToken ct);

    /// <summary>
    /// Removes <paramref name="key"/>'s entry once the operation commits, and nothing if it rolls back; read again in the
    /// operation, it reads through to its factory. <paramref name="inScope"/> names another scope's entry, from a platform
    /// operation alone (an operator's edit of a tenant's data).
    /// </summary>
    void Invalidate(ICacheKey key, string? inScope = null);

    /// <summary>As <see cref="Invalidate"/>, for every entry of <typeparamref name="TKey"/> in the scope.</summary>
    void InvalidateAll<TKey>(string? inScope = null)
        where TKey : ICacheKey;
}
