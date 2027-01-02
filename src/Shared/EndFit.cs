namespace Levee;

/// <summary>
/// Why an operation can't end its partition, and its fix: one definition, compiled into the generator (LEVEE293) and the
/// catalog, so the build and the catalog made from an assembly the build didn't judge refuse alike.
/// </summary>
internal static class EndFit
{
    public static (string Why, string Fix)? Refusal(bool streams, bool writes, bool partitionScoped, bool joins) =>
        (streams, writes, partitionScoped, joins) switch
        {
            (true, _, _, _) => ("streams, and a subscription commits nothing it could end",
                "end the partition from its own write (IScopedOperation, Effects = Effects.Write)"),
            (_, false, _, _) => ("doesn't declare a write, and an ending is written",
                "declare it Effects = Effects.Write, Idempotency = Idempotency.Idempotent: the ending commits with the write"),
            (_, _, false, _) => ("runs in no partition its input or its caller names, and a write ends the partition it's in",
                "make its input an IScopedOperation whose ScopeKey is the partition ended, or declare it CallerScoped, with no Unscoped, Platform or Level"),
            (_, _, _, true) => ("joins its caller too, and a write that ends its partition makes no member of it",
                "take Joins off: a partition is joined by one write and ended by another"),
            _ => null,
        };
}
