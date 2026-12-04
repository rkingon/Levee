using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// Claims across a parent's partitions, through Levee's functions in the operation's own transaction: the runtime role reaches
/// the claims themselves not at all, so a partition learns only who holds a key it claims or a parent-level read finds.
/// </summary>
internal sealed class PostgresPartitionClaims<TContext>(TContext db, CurrentOperation current) : IPartitionClaims
    where TContext : DbContext
{
    private string Schema => db.LeveeSchemaName();

    public async Task<PartitionClaim> ClaimAsync(ClaimKind kind, string key, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var context = Running("claim " + key);
        if (context.Principal is not IParentScopedPrincipal)
        {
            throw new InvalidOperationException(PartitionClaimChecks.ClaimedByUnheld.Format(context.Descriptor.Name, key, context.Principal.GetType().Name));
        }
        if (context.Scope.Key is null || context.Scope.ReadOnly)
        {
            throw new InvalidOperationException(PartitionClaimChecks.ClaimedOutsidePartition.Format(context.Descriptor.Name, key,
                context.Scope.Key is null ? "in no partition" : "in a read, which commits nothing"));
        }
        var claimed = await db.Database.SqlQuery<Claimed>(FormattableStringFactory.Create(
            $"select acquired as \"Acquired\", holder as \"Holder\" from {Schema}.levee_partition_claim({{0}}, {{1}})",
            ClaimKinds.Text(kind), key)).SingleAsync(ct);
        return new PartitionClaim(claimed.Acquired, claimed.Holder);
    }

    public async Task<string?> FindAsync(string key, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var context = Running("find route " + key);
        if (context.Scope.Parent is null)
        {
            throw new InvalidOperationException(PartitionClaimChecks.FoundOutsideParentLevel.Format(context.Descriptor.Name, key,
                context.Scope.Key is { } partition ? $"in {partition}" : "outside a parent's level"));
        }
        return await db.Database.SqlQuery<string?>(FormattableStringFactory.Create(
            $"select {Schema}.levee_partition_route({{0}}) as \"Value\"", key)).SingleAsync(ct);
    }

    private OperationContext Running(string what) =>
        AmbientOperation.Current is OperationContext running && ReferenceEquals(running, current.Context)
            ? running
            : throw new InvalidOperationException(PartitionClaimChecks.ClaimedOutsideHandler.Format(what));

    private sealed record Claimed(bool Acquired, string Holder);
}

internal static class ClaimKinds
{
    /// <summary>The kind as <c>levee_partition_claim</c> stores it.</summary>
    public static string Text(ClaimKind kind) => kind == ClaimKind.Route ? "route" : "dedup";
}
