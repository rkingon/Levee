namespace Levee;

/// <summary>
/// Keys claimed across a parent's partitions, by work its caller hands one of them (<see cref="IParentScopedPrincipal"/>): an
/// event's, so a delivery is written once whichever partition it's routed to, and a route's, so a conversation stays where
/// it began. Claimed in the write's own transaction, so a claim commits or rolls back with what it guards.
/// </summary>
[Brief("A webhook's delivery written once across an organization's projects, and its conversation kept in the project it began in",
    Shape = "IPartitionClaims, taken by the handler of the partition's write its IParentScopedPrincipal sends: ClaimAsync(ClaimKind.Dedup, \"event:<connection>:<id>\") not Acquired is a duplicate, answered without writing; ClaimAsync(ClaimKind.Route, \"conversation:<line>:<phone>\") held by another Partition fails the write with that partition, and the route sends it there. FindAsync(key) from the parent-level routing read.",
    Index = "`IPartitionClaims` in the partition's write, `FindAsync` in the parent-level read",
    Doc = "docs/security.md#Work handed from a parent to one of its partitions")]
public interface IPartitionClaims
{
    /// <summary>
    /// Claims <paramref name="key"/> under the transaction's parent for its partition, in the write's own transaction: the
    /// partition's mapping row is held from the unit's pin to its commit, so a move waits for it. Only from the handler of a
    /// write a caller held to a parent sends, in a partition under that parent.
    /// </summary>
    Task<PartitionClaim> ClaimAsync(ClaimKind kind, string key, CancellationToken ct);

    /// <summary>The partition holding <paramref name="key"/>'s route claim under the caller's parent; null when none does. Only from a parent-level read.</summary>
    Task<string?> FindAsync(string key, CancellationToken ct);
}

/// <summary>What a claim found.</summary>
/// <param name="Acquired">Whether this transaction made the claim: false when it was held already, by <paramref name="Partition"/>.</param>
/// <param name="Partition">The partition holding it: this one when <paramref name="Acquired"/>.</param>
public sealed record PartitionClaim(bool Acquired, string Partition);

/// <summary>Whose a claim is, and so how long it lasts.</summary>
public enum ClaimKind
{
    /// <summary>An event's: the parent's, kept when the partition that claimed it moves, so a redelivery after a move is still a duplicate.</summary>
    Dedup,

    /// <summary>A route's: the partition's, dropped as the partition moves to another parent, since the route is no longer that parent's to give.</summary>
    Route,
}

internal static class PartitionClaimChecks
{
    private const string Area = "Security";

    public static readonly RunTimeCheck ClaimedOutsideHandler = new(Area,
        "IPartitionClaims was asked to {0} outside an operation's handler (an access policy, an admission, a task left running), where no unit of work holds a claim to its write. "
        + "Fix: claim in the handler of the partition's write, awaited before it returns.");

    public static readonly RunTimeCheck ClaimedByUnheld = new(Area,
        "{0} claimed {1} as {2}, which isn't held to a parent (IParentScopedPrincipal): a claim is a parent's, made by work its caller hands one of its partitions. "
        + "Fix: send the write as the principal the Host made for the parent's credentials (an organization's webhook), in the partition it routes to.");

    public static readonly RunTimeCheck ClaimedOutsidePartition = new(Area,
        "{0} claimed {1} {2}: a claim is a partition's, made in one partition's write. "
        + "Fix: claim in the write the route sends to the partition (IScopedOperation, Effects.Write), and find a route from the parent-level read.");

    public static readonly RunTimeCheck FoundOutsideParentLevel = new(Area,
        "{0} looked up route {1} {2}: a route is found across the parent's partitions, by a read at the parent's level. "
        + "Fix: find it from an operation declared [Operation(..., Level = ScopeLevel.Parent)], which the route sends before the write.");
}
