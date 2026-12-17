namespace Levee;

/// <summary>
/// Why an operation can't run at a parent's level, and its fix: one definition, compiled into the generator (LEVEE124) and
/// the catalog, so the build and the catalog made from an assembly the build didn't judge refuse alike.
/// </summary>
internal static class ParentLevel
{
    public static (string Why, string Fix)? Refusal(bool streams, bool writes, bool cached, bool namesParent, bool external) =>
        (streams, writes, cached, namesParent, external) switch
        {
            (true, _, _, _, _) => ("streams, and a subscription opens no transaction for the database to hold to the parent",
                "subscribe in one partition (IScopedOperation), and read the parent's rows with a parent-level read the stream sends"),
            (_, true, _, false, _) => ("writes, and its input names no parent: a caller held to a parent by its credentials reads at its level, and a write there is a member's, of the parent its input names",
                "name the parent in its input (IParentScopedOperation) for a member's write of its own rows, or keep this a read; work in one of its partitions is that partition's write (IScopedOperation), which the database holds to the caller's parent"),
            (_, true, _, true, true) => ("acts on a vendor (Effects.External), and a send is kept under a partition's scope, which a write at a parent's level has none of",
                "do the vendor's work in a partition's write, and declare this Effects = Effects.Write"),
            (_, _, true, _, _) => ("is [Cached], and a kept read is counted by partition, which a parent's read has none of",
                "remove [Cached]; a parent's read is answered each time it's asked"),
            _ => null,
        };
}
