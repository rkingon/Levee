namespace Levee.Caching;

/// <summary>What the cache refuses as the app runs: each a bug in the code that reads or invalidates it, thrown with its fix.</summary>
internal static class CacheChecks
{
    public static readonly RunTimeCheck OutsideHandler = new("Caching",
        "{0} was {1} the cache {2}, where no operation's scope holds it: an entry made there would be no tenant's, so any "
        + "tenant's. Fix: read and invalidate the cache in an operation's handler, or an adapter its handler calls, which runs in "
        + "the operation's scope; a check reads what it decides by through its port, uncached.");

    public static readonly RunTimeCheck InStream = new("Caching",
        "{0} was {1} the cache in {2}, a subscription, which holds no transaction: nothing commits to publish what it read or "
        + "invalidate after. Fix: cache in the handler of the operation the subscription reads through, and invalidate in the "
        + "handler of the write that changes what it holds.");

    public static readonly RunTimeCheck CachedSecret = new("Caching",
        "{0} caches {1}, whose {2} is a [Secret], shown once: the cache answers it to every read of the key until it expires, "
        + "kept in plain text in this process and in the distributed store. Fix: cache a value without the secret (a view holding "
        + "a reference to it), and read the secret through its port where it's needed.");

    public static readonly RunTimeCheck PersonalWithoutExpiry = new("Caching",
        "{0} caches {1}, whose {2} is [Personal], with no expiry of its own: the cache's default keeps it, in plain text in the "
        + "distributed store, for as long as a setting no reader of the key sees. Fix: declare how long it may be kept on the key, "
        + "[CacheKey(ExpirySeconds = <YourSeconds>)] on {0}.");

    public static readonly RunTimeCheck PersonalWrittenWithoutExpiry = new("Caching",
        "{0} cached a {1} that holds [Personal] data as it's written (a member's own type marks it), with no expiry of its own: the "
        + "cache's default keeps it, in plain text in the distributed store, for as long as a setting no reader of the key sees. "
        + "Fix: declare how long it may be kept on the key, [CacheKey(ExpirySeconds = <YourSeconds>)] on {0}, or cache a value "
        + "whose types say what it holds.");

    public static readonly RunTimeCheck KeyOutsideLanguage = new("Caching",
        "{0} is a cache key, whose members are written as the contract wire writes them, so one the wire drops (a tuple's fields) "
        + "or can't read back would make two keys one: {1} Fix: make it a positional record of what the value depends on, each "
        + "member a value, a list or a record the contract language holds.");

    public static readonly RunTimeCheck KeyOfOneValue = new("Caching",
        "{0} is the key of {1}, but a key names one value. Fix: declare a key of each value's own, each implementing ICacheKey<TValue> once.");

    public static readonly RunTimeCheck ExpiryRefused = new("Caching",
        "{0}'s [CacheKey] keeps an entry {1} seconds in all and {2} in this process: neither may be below 0, and what this process "
        + "keeps is at most the whole. Fix: [CacheKey(ExpirySeconds = <YourSeconds>, LocalExpirySeconds = <YourLocalSeconds>)], "
        + "the local at most the whole, or either left out for the cache's default.");

    public static readonly RunTimeCheck SharedByPartition = new("Caching",
        "{0}'s [CacheKey] is both Shared, one entry for every scope, and ByPartition, one for each partition's subscopes. Fix: "
        + "Shared for what no tenant owns, ByPartition for what a tenant's modes share, and neither for a value read from a "
        + "scope's own rows.");

    public static readonly RunTimeCheck ElsewhereFromScope = new("Caching",
        "{0} invalidated {1} in the scope {2}, but runs in {3}: only a platform operation reaches another scope's entries, as only "
        + "it reaches another scope's rows. Fix: invalidate in the operation's own scope, naming none; an operator's edit of a "
        + "tenant's data is a Platform = true operation, which names the scope it changed (inScope: <yourScopeKey>).");

    public static readonly RunTimeCheck SharedInScope = new("Caching",
        "{0} invalidated {1} in the scope {2}, but {1} is Shared, one entry for every scope, which no scope names. Fix: invalidate "
        + "it naming no scope.");
}
