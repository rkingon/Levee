using System.Runtime.CompilerServices;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// Work as the database's owner, outside any operation: a Tool's migrations and role bootstrap. Everything else reaches the
/// database only inside an operation's unit of work (LEVEE018 holds this to Tools and tests).
/// </summary>
public static class LeveeOwner
{
    // A count, not a flag: runs may nest and end in any order, and owner work lasts until the last has ended.
    private static readonly AsyncLocal<StrongBox<int>> Depth = new();

    internal static bool IsActive => Depth.Value is { Value: > 0 };

    /// <summary>
    /// Holds <paramref name="transaction"/>, the owner's own, across every scope until it ends, as a platform operation's is.
    /// Levee forces row-level security, so its policies bind the tables' owner too: a Tool's bootstrap write (the first
    /// operator, seeded before any exists to add one through the platform) is refused without it. A Tool's alone (LEVEE018).
    /// </summary>
    public static Task AcrossScopesAsync(System.Data.Common.DbTransaction transaction, CancellationToken ct) => AcrossScopesAsync(transaction, "public", ct);

    /// <summary>As <see cref="AcrossScopesAsync(System.Data.Common.DbTransaction, CancellationToken)"/>, where Levee's objects are in <paramref name="schema"/>.</summary>
    public static async Task AcrossScopesAsync(System.Data.Common.DbTransaction transaction, string schema, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(schema);
        if (!System.Text.RegularExpressions.Regex.IsMatch(schema, "^[a-z_][a-z0-9_]{0,62}$"))
        {
            throw new ArgumentException(PostgresChecks.NotAnIdentifier.Format(schema, nameof(schema)), nameof(schema));
        }
        var connection = transaction.Connection
            ?? throw new InvalidOperationException("The transaction has ended: hold an open one across scopes, before its first write.");
        // The owner's is the most privileged connection there is; the Tool's environment was judged where its data source was made.
        if (!DatabaseTls.Relaxed.ContainsKey(DatabaseTls.Key(connection.ConnectionString)) && DatabaseTls.Weakness(connection.ConnectionString) is { } weak)
        {
            throw new InvalidOperationException(DataSourceChecks.OwnerUnverified.Format(weak));
        }
        await using var platform = connection.CreateCommand();
        platform.Transaction = transaction;
        // The owner's alone, by name: a runtime role's transaction across scopes would be a platform operation no access policy
        // decided, and a member of the owner's role may hold it without its rights (granted with neither inherit nor set).
        // Local to the transaction: its commit or rollback ends it, so nothing after runs across scopes unasked.
        platform.CommandText = $"""
            select set_config('levee.platform', 'on', true), current_user::text
            from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
            where n.nspname = '{schema}' and c.relname = 'levee_audit' and c.relowner = (select oid from pg_catalog.pg_roles where rolname = current_user)
            """;
        if (await platform.ExecuteScalarAsync(ct) is null)
        {
            throw new InvalidOperationException(PostgresChecks.AcrossScopesNotOwner.Format(schema));
        }
        // What the owner writes across scopes is no operation's, so no audit record moves a partition's generation: the one
        // every kept read is under moves instead, as this transaction commits.
        await using var moved = connection.CreateCommand();
        moved.Transaction = transaction;
        moved.CommandText = $"""
            do $levee$ begin
              if to_regprocedure('{schema}.levee_read_generation_count(text)') is not null then
                perform {schema}.levee_read_generation_count(null);
              end if;
            end $levee$
            """;
        await moved.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Claims <paramref name="key"/> for <paramref name="partition"/> under the parent the partition is mapped to, in the owner's
    /// transaction held across scopes (<see cref="AcrossScopesAsync(System.Data.Common.DbTransaction, CancellationToken)"/>):
    /// a Tool's backfill of what was written before claims were (a conversation's route, an event already written), so that
    /// routing that reads them finds them. A claim made already, live or by an earlier run, is kept, never moved; a partition
    /// with no parent claims nothing. The partition's mapping row is held for share, so a move waits for the backfill's commit.
    /// </summary>
    /// <returns>Whether it made the claim.</returns>
    public static Task<bool> BackfillClaimAsync(System.Data.Common.DbTransaction transaction, ClaimKind kind, string key, string partition, CancellationToken ct) =>
        BackfillClaimAsync(transaction, kind, key, partition, "public", ct);

    /// <summary>As <see cref="BackfillClaimAsync(System.Data.Common.DbTransaction, ClaimKind, string, string, CancellationToken)"/>, where Levee's objects are in <paramref name="schema"/>.</summary>
    public static async Task<bool> BackfillClaimAsync(System.Data.Common.DbTransaction transaction, ClaimKind kind, string key, string partition, string schema,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(partition);
        ArgumentNullException.ThrowIfNull(schema);
        LeveeSchema.Identifier(schema, nameof(schema));
        var connection = transaction.Connection
            ?? throw new InvalidOperationException("The transaction has ended: hold an open one across scopes, before its first claim.");
        if (await PlatformAsync(transaction, schema, ct) is false)
        {
            throw new InvalidOperationException(PostgresChecks.BackfillNotAcrossScopes.Format(schema));
        }
        await using var claim = connection.CreateCommand();
        claim.Transaction = transaction;
        // Across scopes, as only the owner's transaction is by AcrossScopesAsync: the claim names a partition no scope chose.
        claim.CommandText = $"""
            with mapped as (
              select m.parent, m.partition from {schema}.{LeveeSchema.ScopeParentTable} m
              where m.partition = $3 and {schema}.levee_platform() for share
            )
            insert into {schema}.{LeveeSchema.PartitionClaimTable} (parent, kind, key, partition)
              select mapped.parent, $1, $2, mapped.partition from mapped
              on conflict do nothing
            returning 1
            """;
        foreach (var value in new object[] { ClaimKinds.Text(kind), key, partition })
        {
            var parameter = claim.CreateParameter();
            parameter.Value = value;
            claim.Parameters.Add(parameter);
        }
        return await claim.ExecuteScalarAsync(ct) is not null;
    }

    /// <summary>
    /// Makes <paramref name="subject"/> a member of <paramref name="partition"/> as <paramref name="role"/>, in the owner's own
    /// transaction: a Tool's bootstrap of a partition's first member (its owner, the top role), before anyone is there to grant
    /// it through an operation. A membership there already is kept as it is, so a rerun never demotes anyone. Its partition's
    /// kept reads are dropped as it commits. A Tool's alone (LEVEE018).
    /// </summary>
    /// <returns>Whether it made the membership.</returns>
    public static Task<bool> GrantMembershipAsync(System.Data.Common.DbTransaction transaction, string partition, string subject, string role, CancellationToken ct) =>
        GrantMembershipAsync(transaction, partition, subject, role, "public", ct);

    /// <summary>As <see cref="GrantMembershipAsync(System.Data.Common.DbTransaction, string, string, string, CancellationToken)"/>, where Levee's objects are in <paramref name="schema"/>.</summary>
    public static async Task<bool> GrantMembershipAsync(System.Data.Common.DbTransaction transaction, string partition, string subject, string role, string schema,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentException.ThrowIfNullOrWhiteSpace(partition);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        ArgumentNullException.ThrowIfNull(schema);
        LeveeSchema.Identifier(schema, nameof(schema));
        if (partition.Contains(WorkScope.PartitionSeparator, StringComparison.Ordinal))
        {
            throw new ArgumentException($"A membership is a partition's, what's before a scope key's first '{WorkScope.PartitionSeparator}': '{partition}' isn't one.", nameof(partition));
        }
        var connection = transaction.Connection
            ?? throw new InvalidOperationException("The transaction has ended: grant in an open one.");
        // The partition's turn first, as every change of an operation's takes it.
        await using (var turn = connection.CreateCommand())
        {
            turn.Transaction = transaction;
            turn.CommandText = $"select {schema}.levee_membership_turn($1)::text";
            var parameter = turn.CreateParameter();
            parameter.Value = partition;
            turn.Parameters.Add(parameter);
            await turn.ExecuteScalarAsync(ct);
        }
        await using var grant = connection.CreateCommand();
        grant.Transaction = transaction;
        grant.CommandText = $"""
            with made as (
              insert into {schema}.{LeveeSchema.MembershipTable} (partition, subject, role) values ($1, $2, $3)
              on conflict do nothing returning partition
            )
            select {schema}.levee_read_generation_count(made.partition)::text from made
            """;
        foreach (var value in new object[] { partition, subject, role })
        {
            var parameter = grant.CreateParameter();
            parameter.Value = value;
            grant.Parameters.Add(parameter);
        }
        return await grant.ExecuteScalarAsync(ct) is not null;
    }

    /// <summary>
    /// Makes <paramref name="subject"/> a member of <paramref name="parent"/> (an organization) as <paramref name="role"/>, in the
    /// owner's own transaction: a Tool's import of an existing installation's members into Levee's, as
    /// <see cref="GrantMembershipAsync(System.Data.Common.DbTransaction, string, string, string, CancellationToken)"/> is a
    /// partition's. A membership there already is kept as it is, so a rerun never demotes anyone; the parent's key is the one its
    /// column spells. The memberships it leaves at commit must include a holder of the top role, which nothing here checks (the
    /// Tool knows no roles): import the owner too, and a subject already a member keeps their role. Every kept read is dropped as
    /// it commits, since the role reaches every partition under the parent. A Tool's alone (LEVEE018).
    /// </summary>
    /// <returns>Whether it made the membership.</returns>
    public static Task<bool> GrantParentMembershipAsync(System.Data.Common.DbTransaction transaction, string parent, string subject, string role, CancellationToken ct) =>
        GrantParentMembershipAsync(transaction, parent, subject, role, "public", ct);

    /// <summary>As <see cref="GrantParentMembershipAsync(System.Data.Common.DbTransaction, string, string, string, CancellationToken)"/>, where Levee's objects are in <paramref name="schema"/>.</summary>
    public static async Task<bool> GrantParentMembershipAsync(System.Data.Common.DbTransaction transaction, string parent, string subject, string role, string schema,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentException.ThrowIfNullOrWhiteSpace(parent);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        ArgumentNullException.ThrowIfNull(schema);
        LeveeSchema.Identifier(schema, nameof(schema));
        var connection = transaction.Connection
            ?? throw new InvalidOperationException("The transaction has ended: grant in an open one.");
        // The parent's turn first, under the key its column spells, as every change of an operation's takes it.
        string spelled;
        await using (var turn = connection.CreateCommand())
        {
            turn.Transaction = transaction;
            turn.CommandText = $"select k.parent, {schema}.levee_parent_membership_turn(k.parent)::text from (select {schema}.levee_parent_key($1) as parent) k";
            var parameter = turn.CreateParameter();
            parameter.Value = parent;
            turn.Parameters.Add(parameter);
            await using var read = await turn.ExecuteReaderAsync(ct);
            await read.ReadAsync(ct);
            spelled = read.GetString(0);
        }
        await using var grant = connection.CreateCommand();
        grant.Transaction = transaction;
        // A parent's role reaches every partition under it, so the generation every kept read holds moves, not one partition's.
        grant.CommandText = $"""
            with made as (
              insert into {schema}.{LeveeSchema.ParentMembershipTable} (parent, subject, role) values ($1, $2, $3)
              on conflict do nothing returning parent
            )
            select {schema}.levee_read_generation_count(null)::text from made
            """;
        foreach (var value in new object[] { spelled, subject, role })
        {
            var parameter = grant.CreateParameter();
            parameter.Value = value;
            grant.Parameters.Add(parameter);
        }
        return await grant.ExecuteScalarAsync(ct) is not null;
    }

    private static async Task<bool> PlatformAsync(System.Data.Common.DbTransaction transaction, string schema, CancellationToken ct)
    {
        await using var platform = transaction.Connection!.CreateCommand();
        platform.Transaction = transaction;
        platform.CommandText = $"select {schema}.levee_platform()";
        return await platform.ExecuteScalarAsync(ct) is true;
    }

    /// <summary>Lets the context run commands outside an operation until disposed.</summary>
    public static IDisposable Run()
    {
        var depth = Depth.Value ??= new StrongBox<int>();
        depth.Value++;
        return new Scope(depth);
    }

    private sealed class Scope(StrongBox<int> depth) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                depth.Value--;
            }
        }
    }
}
