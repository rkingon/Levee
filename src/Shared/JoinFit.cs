namespace Levee;

/// <summary>
/// Why an operation can't join its caller to a partition or a parent, and its fix: one definition, compiled into the generator
/// (LEVEE129) and the catalog, so the build and the catalog made from an assembly the build didn't judge refuse alike.
/// </summary>
internal static class JoinFit
{
    public static (string Why, string Fix)? Refusal(bool streams, bool writes, bool inputScoped, bool parentNamed, bool found) =>
        (streams, writes, inputScoped, parentNamed, found) switch
        {
            (true, _, _, _, _) => ("streams, and a subscription commits no membership",
                "join in the partition's write (IScopedOperation, Effects = Effects.Write), then subscribe as a member"),
            (_, false, _, _, _) => ("only reads, and a membership is written",
                "declare it Effects = Effects.Write, Idempotency = Idempotency.Idempotent: the join commits with the write"),
            (_, _, _, true, true) => ("founds a parent, whose first member is made by the platform's write that makes its row",
                "make the parent's first owner with IMemberships.FoundParentAsync in that platform write; a person joins a parent by an invitation (Joins = Join.Invited)"),
            (_, _, false, false, _) => ("runs in no partition its input names, and a person joins the partition their write is in",
                "make its input an IScopedOperation whose ScopeKey is the partition joined, with no CallerScoped, Unscoped, Platform or Level; an invitation to a parent is accepted at its level (Level = ScopeLevel.Parent, IParentScopedOperation)"),
            _ => null,
        };
}
