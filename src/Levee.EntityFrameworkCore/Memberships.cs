using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// Memberships through Levee's functions, in the operation's own transaction: the runtime role reaches the table not at all,
/// so a partition's operation learns only its own partition's members, and a member only its own partitions.
/// </summary>
internal sealed class PostgresMemberships<TContext>(TContext db, CurrentOperation current, LeveeOptions options) : IMemberships
    where TContext : DbContext
{
    private string Schema => db.LeveeSchemaName();

    public async Task<IReadOnlyList<PartitionMember>> ListAsync(CancellationToken ct)
    {
        InPartition("list members", write: false);
        return await db.Database.SqlQuery<PartitionMember>(FormattableStringFactory.Create(
            $"select subject as \"Subject\", role as \"Role\" from {Schema}.levee_membership_list()")).ToListAsync(ct);
    }

    public async Task GrantAsync(string subject, string role, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        var context = InPartition($"grant {role}", write: true);
        if (!options.Roles.Declares(role))
        {
            throw new InvalidOperationException(MembershipChecks.UndeclaredRole.Format(context.Descriptor.Name, role, string.Join(", ", options.Roles.Names)));
        }
        await db.Database.SqlQuery<int>(FormattableStringFactory.Create(
            $"select 1 as \"Value\" from {Schema}.levee_membership_grant({{0}}, {{1}}, {{2}})", subject, role, Top(context))).SingleAsync(ct);
    }

    public async Task<bool> RevokeAsync(string subject, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        var context = InPartition("revoke a membership", write: true);
        return await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
            $"select {Schema}.levee_membership_revoke({{0}}, {{1}}) as \"Value\"", subject, Top(context))).SingleAsync(ct);
    }

    public async Task<IReadOnlyList<Membership>> MineAsync(CancellationToken ct)
    {
        var context = Running("list its own memberships");
        if (context.Principal is not IMemberPrincipal)
        {
            throw new InvalidOperationException(MembershipChecks.MineUnmembered.Format(context.Descriptor.Name, context.Principal.GetType().Name));
        }
        if (!context.Scope.Unscoped || context.Scope.Key is not null)
        {
            throw new InvalidOperationException(MembershipChecks.MineScoped.Format(context.Descriptor.Name));
        }
        // No generation covers every partition a member is in, so nothing keeps what this answers.
        if (context.Descriptor.Cached is not null)
        {
            throw new InvalidOperationException(MembershipChecks.MineCached.Format(context.Descriptor.Name));
        }
        context.ReadsBeyondEveryPartition();
        return await db.Database.SqlQuery<Membership>(FormattableStringFactory.Create(
            $"select partition as \"Partition\", role as \"Role\" from {Schema}.levee_membership_mine()")).ToListAsync(ct);
    }

    private OperationContext InPartition(string what, bool write)
    {
        var context = Running(what);
        if (context.Scope.Key is null || (write && context.Scope.ReadOnly))
        {
            throw new InvalidOperationException(MembershipChecks.OutsidePartition.Format(context.Descriptor.Name, what,
                context.Scope.Key is null ? "in no partition" : "in a read, which commits nothing",
                write ? "change memberships in a partition's write (IScopedOperation, Effects.Write)" : "list members from an operation in the partition (IScopedOperation)"));
        }
        return context;
    }

    private string Top(OperationContext context) => options.Roles.Top
        ?? throw new InvalidOperationException(MembershipChecks.Undeclared.Format(context.Descriptor.Name, context.Principal.GetType().Name));

    private OperationContext Running(string what) =>
        AmbientOperation.Current is OperationContext running && ReferenceEquals(running, current.Context)
            ? running
            : throw new InvalidOperationException(MembershipChecks.OutsideHandler.Format(what));
}

/// <summary>A person's own partitions, in their unscoped unit, through Levee's function: for Levee.Identity's consent page.</summary>
internal sealed class PostgresMemberPartitions<TContext>(TContext db) : IMemberPartitions
    where TContext : DbContext
{
    public async Task<IReadOnlyList<Membership>> MineAsync(CancellationToken ct) =>
        await db.Database.SqlQuery<Membership>(FormattableStringFactory.Create(
            $"select partition as \"Partition\", role as \"Role\" from {db.LeveeSchemaName()}.levee_membership_mine()")).ToListAsync(ct);
}
