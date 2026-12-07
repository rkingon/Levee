namespace Levee;

/// <summary>
/// Why a [Cached] operation's result can't be kept, and its fix: one definition, compiled into the generator (LEVEE121) and
/// the catalog, so the build and the catalog made from an assembly the build didn't judge refuse alike, in the same words.
/// </summary>
internal static class Uncacheable
{
    public static (string Why, string Fix)? Of(bool streams, bool writes, bool platform, int seconds, string? secret, bool acrossScopes, bool unscoped,
        bool shared) => (streams, writes, platform, seconds, secret) switch
    {
        (true, _, _, _, _) => ("it streams, and a stream holds no one result to keep", "remove [Cached]; a subscription's items follow what changes"),
        (_, true, _, _, _) => ("it writes, and a write's result is its own act's", "remove [Cached]; cache the read that answers what it wrote"),
        (_, _, true, _, _) => ("it reads every scope's rows, so any write anywhere would drop it",
            "remove [Cached], or make it a read of one scope's (CallerScoped, IScopedOperation) or of what every scope shares (Unscoped)"),
        _ when acrossScopes && !(unscoped && shared) => (
            $"it's kept AcrossScopes, one result for every caller in every scope, and it's {(unscoped ? "" : "a scope's read")}{(unscoped || shared ? "" : " and ")}{(shared ? "" : "each caller's own")}",
            "remove AcrossScopes; or, for a read of what no tenant owns, make it Unscoped = true on its [Operation] and [Cached(Seconds = <YourSeconds>, Shared = true, AcrossScopes = true)]"),
        (_, _, _, < 1 or > 86400, _) => ($"it keeps its result {seconds} seconds, and that's 1 to 86400 (a day)", "[Cached(Seconds = <YourSeconds>)], from 1 to 86400"),
        (_, _, _, _, { } held) => ($"its input's {held} is a [Secret], and a kept result is found by its input: a key holding a secret's digest gives it away to whoever tries each value",
            "remove [Cached]; a read found by a secret is answered each time it's asked"),
        _ => null,
    };
}
