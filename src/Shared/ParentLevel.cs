namespace Levee;

/// <summary>
/// Why an operation can't run at its caller's parent's level, and its fix: one definition, compiled into the generator
/// (LEVEE124) and the catalog, so the build and the catalog made from an assembly the build didn't judge refuse alike.
/// </summary>
internal static class ParentLevel
{
    public static (string Why, string Fix)? Refusal(bool streams, bool writes, bool cached) => (streams, writes, cached) switch
    {
        (true, _, _) => ("streams, and a subscription opens no transaction for the database to hold to the parent",
            "subscribe in one partition (IScopedOperation), and read the parent's rows with a parent-level read the stream sends"),
        (_, true, _) => ("writes, and a write at a parent's level has no partition its audit, keys and jobs are kept under",
            "write in the partition the work goes to (IScopedOperation), which the database holds to the caller's parent, and keep this a read"),
        (_, _, true) => ("is [Cached], and a kept read is counted by partition, which a parent's read has none of",
            "remove [Cached]; a parent's routing read is answered each time it's asked"),
        _ => null,
    };
}
