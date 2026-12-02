namespace Levee;

/// <summary>
/// Why a [Cached] operation's result can't be kept, and its fix: one definition, compiled into the generator (LEVEE121) and
/// the catalog, so the build and the catalog made from an assembly the build didn't judge refuse alike, in the same words.
/// </summary>
internal static class Uncacheable
{
    public static (string Why, string Fix)? Of(bool streams, bool writes, bool platform, int seconds) => (streams, writes, platform, seconds) switch
    {
        (true, _, _, _) => ("it streams, and a stream holds no one result to keep", "remove [Cached]; a subscription's items follow what changes"),
        (_, true, _, _) => ("it writes, and a write's result is its own act's", "remove [Cached]; cache the read that answers what it wrote"),
        (_, _, true, _) => ("it reads every scope's rows, so any write anywhere would drop it",
            "remove [Cached], or make it a read of one scope's (CallerScoped, IScopedOperation) or of what every scope shares (Unscoped)"),
        (_, _, _, < 1 or > 86400) => ($"it keeps its result {seconds} seconds, and that's 1 to 86400 (a day)", "[Cached(Seconds = <YourSeconds>)], from 1 to 86400"),
        _ => null,
    };
}
