namespace Levee;

/// <summary>
/// Why an operation can't join its caller to a partition, and its fix: one definition, compiled into the generator (LEVEE129)
/// and the catalog, so the build and the catalog made from an assembly the build didn't judge refuse alike.
/// </summary>
internal static class JoinFit
{
    public static (string Why, string Fix)? Refusal(bool streams, bool writes, bool inputScoped) => (streams, writes, inputScoped) switch
    {
        (true, _, _) => ("streams, and a subscription commits no membership",
            "join in the partition's write (IScopedOperation, Effects = Effects.Write), then subscribe as a member"),
        (_, false, _) => ("only reads, and a membership is written",
            "declare it Effects = Effects.Write, Idempotency = Idempotency.Idempotent: the join commits with the write"),
        (_, _, false) => ("runs in no partition its input names, and a person joins the partition their write is in",
            "make its input an IScopedOperation whose ScopeKey is the partition joined, with no CallerScoped, Unscoped, Platform or Level"),
        _ => null,
    };
}
