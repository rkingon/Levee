using System.Data.Common;
using System.Linq.Expressions;
using Levee.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Levee.Inbound;

/// <summary>
/// How each connection root's (and child's) table is isolated, proven once per model and target, the Host's own: a policy
/// changes only with a migration, so it's proven afresh only where a read reaches every holder, holds its table, or is asked to.
/// </summary>
internal sealed class InboundRootProofs
{
    public System.Collections.Concurrent.ConcurrentDictionary<(IEntityType, IsolationTarget), RootIsolation> Proven { get; } = new();
}

/// <summary>
/// A connection root read by Levee, in a read-only unit <see cref="InboundConnections.ConnectAsync"/> opens as the platform, one snapshot
/// throughout: whether the app's <c>where</c> takes it, then its owner, its holder, its account and its keys' ciphertext straight from
/// its row, by its key. The binding is the owner (and holder) its table's isolation names; the keys open only under that row's own
/// slots, only where the unit may open the row's (never reaching every holder), and only their bytes leave.
/// </summary>
internal sealed partial class PostgresInboundRoots(DbContext db, InboundRootProofs isolated, ILogger<PostgresInboundRoots> log,
    CredentialOpeningsTold? openings = null) : IInboundRoots
{
    public async Task<bool> HeldAsync(string source, InboundRoot root, bool fresh, CancellationToken ct) =>
        (await TableAsync(source, root, ct, fresh)).Isolation.Holder is not null;

    public async Task<Connected?> ReadAsync(string source, InboundRoot root, Guid key, bool accepting, bool keyed, bool locking, CancellationToken ct,
        InboundBinding? expected = null)
    {
        var (sealing, type, schema, table, relation, isolation) = await TableAsync(source, root, ct, locking: locking);
        var keyColumn = Column(type, type.FindPrimaryKey()!.Properties[0]);
        // Held first, so what follows reads the row as it stays until the transaction ends: a change waits, or is what's read.
        if (locking && !await LockAsync(relation, keyColumn, key, ct))
        {
            return null;
        }
        // The mapped query decides whether the row is a connection (its query filters, and where when given), as listing does.
        if (!await RootQuery.Of(root.Type).TakesAsync(db, relation, keyColumn, key, root.Where, ct))
        {
            return null;
        }
        var slots = root.Slots.Select(s => Column(type, type.FindProperty(s)
            ?? throw new RepeatedBugException(InboundRootChecks.RootColumnUnmapped.Format(source, root.Type.Name, s)))).ToList();
        // Only what opens its keys reads them, and what's beside them: finding a connection reads where it is and whether it's keyed.
        var account = accepting && root.Account is { } named
            ? Column(type, type.FindProperty(named) ?? throw new RepeatedBugException(InboundRootChecks.RootColumnUnmapped.Format(source, root.Type.Name, named)))
            : null;
        var endpoint = accepting && SealedColumns.EndpointsOf(type) is [var held] ? Column(type, held) : null;
        var row = await RowAsync(relation, keyColumn, key, isolation.Column, isolation.Holder, account, endpoint, slots, accepting, ct);
        if (row is null || (keyed && !row.Value.Keyed))
        {
            return null;
        }
        if (Bind(source, schema, table, isolation, key, row.Value.Owner, row.Value.Holder) is not var (caller, binding) || (expected is not null && binding != expected))
        {
            return null;
        }
        var grant = await GrantAsync(type, relation, schema, table, keyColumn, key, ct);
        if (!accepting)
        {
            return new Connected(caller, binding, null, Owned: false) { Grant = grant };
        }
        // Manage isn't use: a unit reaching every holder finds a held row, and never opens what's sealed on it.
        if (HeldOpen.Refusal(((IUnitOfWork)sealing.Work).Scope, row.Value.Holder) is { } refused)
        {
            throw new InvalidOperationException($"{source}'s connection {schema}.{table}/{key:D} is read with its keys where they aren't opened: {refused}.");
        }
        var keys = Open(source, root, sealing, schema, table, key, slots, row.Value.Keys, SealedColumns.OriginOf(row.Value.Endpoint), row.Value.Holder, caller);
        return new Connected(caller, binding, keys.Count == 0 ? null : new InboundMaterial(keys) { Account = row.Value.Account }, Owned: true) { Grant = grant };
    }

    public async Task<IReadOnlyList<(Guid Key, InboundBinding Binding, RootGrant? Grant)>> StandingAsync(string source, InboundRoot root, IReadOnlyCollection<Guid> keys,
        CancellationToken ct)
    {
        if (keys.Count == 0)
        {
            return [];
        }
        var (_, type, schema, table, relation, isolation) = await TableAsync(source, root, ct);
        var keyColumn = Column(type, type.FindPrimaryKey()!.Properties[0]);
        var grantColumn = SealedColumns.GrantsOf(type) is [var held] ? Column(type, held) : null;
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandText = $"select {Identifiers.Quote(keyColumn)}, {Text(isolation.Column)}, {Text(isolation.Holder)}, "
            + $"{(grantColumn is null ? "null::uuid" : Identifiers.Quote(grantColumn))} from {relation} where {Identifiers.Quote(keyColumn)} = any(@levee_keys)";
        command.Parameters.Add(new NpgsqlParameter<Guid[]>("levee_keys", [.. keys]));
        var standing = new List<(Guid, InboundBinding, RootGrant?)>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var row = reader.GetGuid(0);
            if (Bind(source, schema, table, isolation, row, await reader.IsDBNullAsync(1, ct) ? null : reader.GetString(1),
                    await reader.IsDBNullAsync(2, ct) ? null : reader.GetString(2)) is var (_, binding))
            {
                standing.Add((row, binding, grantColumn is null ? null : new RootGrant(GrantRow(schema, table, row), await reader.IsDBNullAsync(3, ct) ? null : reader.GetGuid(3))));
            }
        }
        return standing;
    }

    /// <summary>The row's grant as the store names it (its table as the model maps it), read as the row is; null where its type keeps none.</summary>
    private async Task<RootGrant?> GrantAsync(IEntityType type, string relation, string schema, string table, string keyColumn, Guid key, CancellationToken ct)
    {
        if (SealedColumns.GrantsOf(type) is not [var held])
        {
            return null;
        }
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandText = $"select {Identifiers.Quote(Column(type, held))} from {relation} where {Identifiers.Quote(keyColumn)} = @levee_key";
        command.Parameters.Add(new NpgsqlParameter<Guid>("levee_key", key));
        return new RootGrant(GrantRow(schema, table, key), await command.ExecuteScalarAsync(ct) is Guid grant ? grant : null);
    }

    private static string GrantRow(string schema, string table, Guid key) => $"{schema}.{table}/{key:D}";

    public async Task<IReadOnlyList<(Guid Key, InboundBinding Binding)>> ListAsync(string source, InboundRoot root, CancellationToken ct)
    {
        var (_, type, schema, table, relation, isolation) = await TableAsync(source, root, ct);
        var key = type.FindPrimaryKey()!.Properties[0];
        var keyColumn = Column(type, key);
        var taken = await RootQuery.Of(root.Type).KeysAsync(db, relation, key, root.Where, ct);
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandText = $"select {Identifiers.Quote(keyColumn)}, {Text(isolation.Column)}, {Text(isolation.Holder)} "
            + $"from {relation} where {Identifiers.Quote(keyColumn)} = any(@levee_keys)";
        command.Parameters.Add(new NpgsqlParameter<Guid[]>("levee_keys", [.. taken]));
        var listed = new List<(Guid, InboundBinding)>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var row = reader.GetGuid(0);
            if (Bind(source, schema, table, isolation, row, await reader.IsDBNullAsync(1, ct) ? null : reader.GetString(1),
                    await reader.IsDBNullAsync(2, ct) ? null : reader.GetString(2)) is var (_, binding))
            {
                listed.Add((row, binding));
            }
        }
        return listed;
    }

    /// <summary>A column's text as the database holds it, the policies' own comparison; null where there's none.</summary>
    private static string Text(string? column) => column is null ? "null::text" : $"{Identifiers.Quote(column)}::text";

    /// <summary>
    /// The root's mapping, where its rows are, and its table's isolation, proven once per database: in each transaction instead where
    /// it reaches every holder, or is asked <paramref name="fresh"/>, since a table held by holder since it was proven would otherwise
    /// be read across holders as one that isn't. When <paramref name="locking"/>, the table is held against a change to its
    /// policies and proven afresh under that hold, so the row then locked is read under what's proven: a holder moved to another
    /// column since waits, or is what's read.
    /// </summary>
    private async Task<(SealedUnit Sealing, IEntityType Type, string Schema, string Table, string Relation, RootIsolation Isolation)> TableAsync(string source,
        InboundRoot root, CancellationToken ct, bool fresh = false, bool locking = false)
    {
        var sealing = Aggregates.SealingOf(db) ?? throw new InvalidOperationException($"{root.Type.Name} is read for a delivery only in Levee's own unit of work.");
        var type = db.Model.FindEntityType(root.Type) ?? throw new RepeatedBugException(InboundRootChecks.RootUnmapped.Format(source, root.Type.Name, db.GetType().Name));
        var (schema, table, relation) = await WhereAsync(sealing, type, source, root.Type, ct);
        if (locking)
        {
            await HoldTableAsync(relation, ct);
        }
        if (fresh || locking || ((IUnitOfWork)sealing.Work).Scope.EveryHolder || !isolated.Proven.TryGetValue((type, sealing.Target), out var isolation))
        {
            var (proven, problem) = await TableIsolation.ProveAsync(db, relation, ct, held: true);
            isolation = proven ?? throw new RepeatedBugException(InboundRootChecks.RootUnisolated.Format(source, root.Type.Name, relation, problem));
            isolated.Proven[(type, sealing.Target)] = isolation;
        }
        // A held caller acts in its own scope's key alone, so a partition's delivery held by one could write in none of its subscopes.
        if (isolation is { Holder: { } holder, Level: RootLevel.Partition })
        {
            throw new RepeatedBugException(InboundRootChecks.RootHeldInPartition.Format(source, root.Type.Name, relation, holder));
        }
        return (sealing, type, schema, table, relation, isolation);
    }

    /// <summary>
    /// The schema a mapped table resolves to here, as its slots were sealed under, or as Postgres finds its name for a table that
    /// seals nothing (a root polled alone), and its relation so named.
    /// </summary>
    private async Task<(string Schema, string Table, string Relation)> WhereAsync(SealedUnit sealing, IEntityType type, string source, Type named, CancellationToken ct)
    {
        var table = type.GetTableName()!;
        var schema = sealing.Schemas.TryGetValue(type, out var resolved) ? resolved
            : await db.Database.SqlQuery<string>($"""
                select n.nspname::text as "Value" from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
                where c.oid = pg_catalog.to_regclass({AuditedAggregate.RelationOf(type)})
                """).SingleOrDefaultAsync(ct)
              ?? throw new RepeatedBugException(InboundRootChecks.RootUnmapped.Format(source, named.Name, db.GetType().Name));
        return (schema, table, $"{Identifiers.Quote(schema)}.{Identifiers.Quote(table)}");
    }

    public async Task<string> RowAsync(string source, InboundRoot root, CancellationToken ct)
    {
        var (_, _, schema, table, _, _) = await TableAsync(source, root, ct);
        return RowName(schema, table);
    }

    public async Task<IReadOnlyList<PolledChild>> ChildrenAsync(string source, InboundRoot root, IReadOnlyList<(Guid Key, InboundBinding Binding)> roots, CancellationToken ct)
    {
        var bindings = roots.ToDictionary(r => r.Key, r => r.Binding);
        return await ChildRowsAsync(source, root, bindings, null, locking: false, ct);
    }

    public async Task<PolledChild?> ChildAsync(string source, InboundRoot root, Guid key, InboundBinding binding, string child, bool locking, CancellationToken ct) =>
        (await ChildRowsAsync(source, root, new Dictionary<Guid, InboundBinding> { [key] = binding }, child, locking, ct)) is [var found] ? found : null;

    /// <summary>
    /// The children of <paramref name="roots"/> (each by its key, with the binding it reads to now) the child's mapped query takes,
    /// whose owner fits that binding, each name once at its youngest row's age. When <paramref name="locking"/>, every row of
    /// <paramref name="child"/> under them is held for share until the transaction ends before the query judges any, and only
    /// those rows are taken. Nothing of a row is read as the model maps it until the query has taken it and its owner fits, so a
    /// row left out holding a value its mapping can't read holds back no sibling.
    /// </summary>
    private async Task<IReadOnlyList<PolledChild>> ChildRowsAsync(string source, InboundRoot root, IReadOnlyDictionary<Guid, InboundBinding> roots, string? child,
        bool locking, CancellationToken ct)
    {
        var children = root.Children!;
        var sealing = Aggregates.SealingOf(db) ?? throw new InvalidOperationException($"{children.Type.Name} is read for a poll only in Levee's own unit of work.");
        var type = db.Model.FindEntityType(children.Type)
            ?? throw new RepeatedBugException(InboundRootChecks.ChildUnmapped.Format(source, children.Type.Name, db.GetType().Name));
        var (_, _, relation) = await WhereAsync(sealing, type, source, children.Type, ct);
        // Held against a change to its policies before it's proven, as the rows it then holds are read under what's proven.
        if (locking)
        {
            await HoldTableAsync(relation, ct);
        }
        // Under a held root, or reaching every holder, proven here: a child table held since would otherwise be read across holders.
        if (((IUnitOfWork)sealing.Work).Scope.EveryHolder || roots.Values.Any(b => b.Holder is not null)
            || !isolated.Proven.TryGetValue((type, sealing.Target), out var isolation))
        {
            var (proven, problem) = await TableIsolation.ProveAsync(db, relation, ct, held: true);
            isolation = proven ?? throw new RepeatedBugException(InboundRootChecks.ChildUnisolated.Format(source, children.Type.Name, relation, problem));
            isolated.Proven[(type, sealing.Target)] = isolation;
        }
        IProperty PropertyOf(string property) => type.FindProperty(property)
            ?? throw new RepeatedBugException(InboundRootChecks.RootColumnUnmapped.Format(source, children.Type.Name, property));
        string ColumnOf(string property) => Identifiers.Quote(Column(type, PropertyOf(property)));
        var key = type.FindPrimaryKey()!.Properties[0];
        var name = PropertyOf(children.Name);
        var age = children.Age is { } aged ? PropertyOf(aged) : null;
        var (keyColumn, nameColumn, ageColumn, rootKey) = (Identifiers.Quote(Column(type, key)), ColumnOf(children.Name),
            age is null ? null : Identifiers.Quote(Column(type, age)), ColumnOf(children.RootKey));
        string[]? held = null;
        if (locking)
        {
            // Only the rows that may fit its one root's binding, so a sibling's or another owner's row, however it's held, holds back
            // no poll.
            if (roots.Values.Single() is var binding && FitsWhere(binding, isolation) is not { } fits)
            {
                return [];
            }
            // Held before the query judges them, and named by their place alone (a partition's table and the row's place in it): a
            // change racing this is waited for, then read.
            await using var hold = db.Database.GetDbConnection().CreateCommand();
            hold.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
            hold.CommandText = $"select tableoid::text || ':' || ctid::text from {relation} where {rootKey} = any(@levee_roots)"
                + (child is null ? "" : $" and {nameColumn} = @levee_child") + fits.Sql + " order by tableoid, ctid for share";
            hold.Parameters.Add(new NpgsqlParameter<Guid[]>("levee_roots", [.. roots.Keys]));
            foreach (var (parameter, value) in fits.Parameters)
            {
                hold.Parameters.Add(new NpgsqlParameter<string>(parameter, value));
            }
            if (child is not null)
            {
                hold.Parameters.Add(name.GetRelationalTypeMapping().CreateParameter(hold, "levee_child", child));
            }
            var places = new List<string>();
            await using (var reader = await hold.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                {
                    places.Add(reader.GetString(0));
                }
            }
            if (places.Count == 0)
            {
                return [];
            }
            held = [.. places];
        }
        // Which rows are children is the mapped query's answer alone (its query filters, and where when given), so leaving where
        // out never lists a row the model hides; it's matched to the table by the key as it's stored, in the database.
        await using var command = ChildQuery.Of(children.Type).Taken(db, relation, rootKey, [.. roots.Keys], key, child is null ? null : (name, child), children.Where);
        command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        // The owner as the database holds it, what the table's policies compare; the key as text, only for a log.
        command.CommandText = $"select c.{rootKey}, {(isolation.Column is { } owner ? $"c.{Identifiers.Quote(owner)}::text" : "null::text")}, c.{keyColumn}::text, "
            + $"c.{nameColumn}, {(ageColumn is null ? "null" : $"c.{ageColumn}")}, {(isolation.Holder is { } holder ? $"c.{Identifiers.Quote(holder)}::text" : "null::text")} "
            + $"from {relation} c "
            + $"where c.{keyColumn} in ({command.CommandText})" + (held is null ? "" : " and c.tableoid::text || ':' || c.ctid::text = any(@levee_held)")
            + $" order by c.{keyColumn}";
        if (held is not null)
        {
            command.Parameters.Add(new NpgsqlParameter<string[]>("levee_held", held));
        }
        var (readName, readAge) = (Mapped.Reader(name), age is null ? null : Mapped.Reader(age));
        var fitting = new List<PolledChild>();
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var at = reader.GetGuid(0);
                if (!Fits(roots[at], isolation, await reader.IsDBNullAsync(1, ct) ? null : reader.GetString(1), await reader.IsDBNullAsync(5, ct) ? null : reader.GetString(5)))
                {
                    LogChildUnfit(log, source, reader.GetString(2), relation);
                    continue;
                }
                if ((string?)readName(reader, 3) is { Length: > 0 } named)
                {
                    fitting.Add(new PolledChild(at, named, (DateTimeOffset?)readAge?.Invoke(reader, 4)));
                }
            }
        }
        // A name twice under one root is one child, polled at its youngest row's age.
        return [.. fitting.GroupBy(c => (c.Root, c.Name)).Select(g => g.OrderByDescending(c => c.Age).First())];
    }

    /// <summary>
    /// Whether a child's owner, as its table's isolation names it, is where its root's deliveries are bound, and, where its table
    /// is held by holder, its holder exactly its root's (none for none): so no tenant's row, nor a sibling holder's, names another's
    /// connection to be polled for it.
    /// </summary>
    internal static bool Fits(InboundBinding root, RootIsolation child, string? owner, string? holder = null) =>
        (child.Holder is null || holder == root.Holder) && (root.Scope is { } scope ? child.Level == RootLevel.Scope && owner == scope
        : root.Partition is { } partition ? (child.Level == RootLevel.Partition && owner == partition)
            || (child.Level == RootLevel.Scope && owner is not null && owner.Split(WorkScope.PartitionSeparator)[0] == partition)
        : root.Parent is { } parent ? child.Level == RootLevel.Parent && owner == parent
        : child.Level == RootLevel.Platform);

    /// <summary>What follows a held connection's row and key in its namespace, before its holder's digest; an unheld one's has none.</summary>
    internal const string HolderMark = "holder:";

    /// <summary>
    /// A holder as its connection's namespace names it: a digest, since the namespace keys the inbox's, cursors' and claims'
    /// unique indexes, which a holder of any length would overflow. The receipt keeps the holder itself, what's compared.
    /// </summary>
    internal static string HolderDigest(string holder) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(holder)));

    /// <summary>
    /// <see cref="Fits"/> as a predicate on a child's row, its columns as the database holds them as text and compared bytewise as
    /// it compares them; null where none of the table's rows could fit <paramref name="root"/>.
    /// </summary>
    internal static (string Sql, List<(string Name, string Value)> Parameters)? FitsWhere(InboundBinding root, RootIsolation child)
    {
        var parameters = new List<(string, string)>();
        string Compared(string column, string name, string value, string? read = null)
        {
            parameters.Add((name, value));
            return $" and {read ?? $"{Identifiers.Quote(column)}::text"} collate pg_catalog.\"C\" = @{name}";
        }
        var holder = child.Holder is not { } held ? "" : root.Holder is { } holding ? Compared(held, "levee_holder", holding) : $" and {Identifiers.Quote(held)} is null";
        var owner = root.Scope is { } scope ? child.Level == RootLevel.Scope ? Compared(child.Column!, "levee_owner", scope) : null
            : root.Partition is { } partition ? child.Level == RootLevel.Partition ? Compared(child.Column!, "levee_owner", partition)
                : child.Level == RootLevel.Scope
                    ? Compared(child.Column!, "levee_owner", partition, $"split_part({Identifiers.Quote(child.Column!)}::text, '{WorkScope.PartitionSeparator}', 1)")
                    : null
            : root.Parent is { } parent ? child.Level == RootLevel.Parent ? Compared(child.Column!, "levee_owner", parent) : null
            : child.Level == RootLevel.Platform ? "" : null;
        return owner is null ? null : (owner + holder, parameters);
    }

    private static string RowName(string schema, string table) => $"{Uri.EscapeDataString(schema)}.{Uri.EscapeDataString(table)}";

    /// <summary>
    /// Who the row's deliveries run as and where, from the owner its table's isolation names, and the holder where it's held by one,
    /// as the database holds them; null when that owner is no scope the isolation admits, or that holder is blank, which no caller holds.
    /// </summary>
    private (Principal Caller, InboundBinding Binding)? Bind(string source, string schema, string table, RootIsolation isolation, Guid key, string? owner,
        string? holder)
    {
        // A partition's key reads as everything before its first ':', so one holding ':' would bind a subscope the row's policy never admits.
        if (isolation.Level != RootLevel.Platform && (string.IsNullOrWhiteSpace(owner) || (isolation.Level == RootLevel.Partition && owner.Contains(WorkScope.PartitionSeparator))))
        {
            LogOwnerUnusable(log, source, $"{Identifiers.Quote(schema)}.{Identifiers.Quote(table)}/{key:D}", isolation.Column!);
            return null;
        }
        if (holder is not null && string.IsNullOrWhiteSpace(holder))
        {
            LogOwnerUnusable(log, source, $"{Identifiers.Quote(schema)}.{Identifiers.Quote(table)}/{key:D}", isolation.Holder!);
            return null;
        }
        var rowName = RowName(schema, table);
        if (holder is not null)
        {
            return (new ConnectionInScope(source, rowName, key, owner!, holder),
                InboundBinding.InScope($"{rowName}/{key:D}@{HolderMark}{HolderDigest(holder)}@scope:{owner}", owner!) with { Holder = holder });
        }
        return isolation.Level switch
        {
            RootLevel.Platform => (new SystemPrincipal(ConnectionSubject.Of(source, rowName, key)), InboundBinding.Platform($"{rowName}/{key:D}@platform")),
            RootLevel.Parent => (new ConnectionUnderParent(source, rowName, key, owner!), InboundBinding.UnderParent($"{rowName}/{key:D}@parent:{owner}", owner!)),
            // Named as a scope's owner is, as it was before a partition was bound whole: its deliveries' keys and its poll's cursor carry over.
            RootLevel.Partition => (new ConnectionInScope(source, rowName, key, owner!), InboundBinding.InPartition($"{rowName}/{key:D}@scope:{owner}", owner!)),
            _ => (new ConnectionInScope(source, rowName, key, owner!), InboundBinding.InScope($"{rowName}/{key:D}@scope:{owner}", owner!)),
        };
    }

    /// <summary>
    /// The table held against a change to its policies until the transaction ends (as a sealed row's handover holds its own): a
    /// change committed before this is what's proven next, and one after waits.
    /// </summary>
    private async Task HoldTableAsync(string relation, CancellationToken ct)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandText = $"lock table {relation} in access share mode";
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>The row held for share until the transaction ends; false when there's none.</summary>
    private async Task<bool> LockAsync(string relation, string keyColumn, Guid key, CancellationToken ct)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandText = $"select 1 from {relation} where {Identifiers.Quote(keyColumn)} = @levee_key for share";
        command.Parameters.Add(new NpgsqlParameter<Guid>("levee_key", key));
        return await command.ExecuteScalarAsync(ct) is not null;
    }

    /// <summary>
    /// Each key set, opened under its own row's slot: one the ring can't reach now fails the whole read (it may be the one that
    /// signed, so the vendor is answered 503 and tries again); one that won't open, or holds no key, is left out. Each tried is
    /// told to the app's <see cref="ICredentialOpenings"/> as the connection's caller, before the delivery's signature is verified.
    /// </summary>
    private List<byte[]> Open(string source, InboundRoot root, SealedUnit sealing, string schema, string table, Guid key, List<string> slots, byte[]?[] ciphertexts,
        string? origin, string? holder, Principal caller)
    {
        var protection = sealing.Protection ?? throw new RepeatedBugException(SealedChecks.NoKeyRingForSealedCredentials.Format(db.GetType().Name));
        var keys = new List<byte[]>();
        Exception? unreachable = null;
        for (var i = 0; i < slots.Count; i++)
        {
            if (ciphertexts[i] is not { } ciphertext)
            {
                continue;
            }
            var slot = new SealedSlot(sealing.Database, schema, table, slots[i], key);
            var (outcome, payload, failure) = SealedOpen.Open(bytes => protection.CreateProtector(slot.PurposesHeldTo(origin, holder)).Unprotect(bytes), ciphertext);
            var told = CredentialOpened.Unreadable;
            switch (outcome)
            {
                case SealedOutcome.Unreachable:
                    unreachable ??= failure;
                    told = CredentialOpened.Unavailable;
                    break;
                case SealedOutcome.Unreadable:
                    LogUnreadable(log, source, slot.Connection, slots[i]);
                    break;
                default:
                    if (InboundRoot.Bytes(payload!.GetValueOrDefault(root.Secret), root.Text) is { Length: > 0 } bytes)
                    {
                        keys.Add(bytes);
                        told = CredentialOpened.Opened;
                    }
                    else
                    {
                        LogNoKey(log, source, slot.Connection, slots[i]);
                    }
                    break;
            }
            openings?.Tell(new CredentialOpening(root.Type, schema, table, key, slots[i], told, openings.Time.GetUtcNow()) { Caller = caller, Source = source });
        }
        if (unreachable is not null)
        {
            foreach (var opened in keys)
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(opened);
            }
            throw new InvalidOperationException(InboxChecks.KeyUnreachable.Format(source, $"{schema}.{table}/{key:D}"), unreachable);
        }
        return keys;
    }

    /// <summary>
    /// The row's owner, holder and account as the database holds them (as text, whatever the model makes of them), its endpoint's
    /// text, which its keys are held to, and, when <paramref name="opening"/>, its keys' ciphertext; otherwise only whether any is set.
    /// </summary>
    private async Task<(string? Owner, string? Holder, string? Account, string? Endpoint, byte[]?[] Keys, bool Keyed)?> RowAsync(string relation, string keyColumn,
        Guid key, string? owner, string? holder, string? account, string? endpoint, List<string> slots, bool opening, CancellationToken ct)
    {
        var columns = new List<string> { Text(owner), Text(holder), Text(account), Text(endpoint) };
        columns.AddRange(opening ? slots.Select(Identifiers.Quote) : [slots.Count == 0 ? "false" : string.Join(" or ", slots.Select(s => $"{Identifiers.Quote(s)} is not null"))]);
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandText = $"select {string.Join(", ", columns)} from {relation} where {Identifiers.Quote(keyColumn)} = @levee_key";
        command.Parameters.Add(new NpgsqlParameter<Guid>("levee_key", key));
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }
        var keys = new byte[]?[opening ? slots.Count : 0];
        for (var i = 0; i < keys.Length; i++)
        {
            keys[i] = await reader.IsDBNullAsync(i + 4, ct) ? null : reader.GetFieldValue<byte[]>(i + 4);
        }
        var keyed = opening ? keys.Any(k => k is not null) : reader.GetBoolean(4);
        return (await Read(reader, 0, ct), await Read(reader, 1, ct), await Read(reader, 2, ct), await Read(reader, 3, ct), keys, keyed);

        static async Task<string?> Read(DbDataReader reader, int at, CancellationToken ct) => await reader.IsDBNullAsync(at, ct) ? null : reader.GetString(at);
    }

    private static string Column(IEntityType type, IProperty property) =>
        property.GetColumnName(StoreObjectIdentifier.Table(type.GetTableName()!, type.GetSchema())) ?? property.Name;

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}'s connection {Connection} has a webhook key in {Slot} that doesn't open (its ciphertext changed or copied from another row, its key gone from the ring, or its database restored or renamed); it's left out")]
    private static partial void LogUnreadable(ILogger logger, string source, string connection, string slot);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}'s connection {Connection} has a webhook key in {Slot} that holds no key as its text is registered to read; it's left out")]
    private static partial void LogNoKey(ILogger logger, string source, string connection, string slot);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}'s child {Child} in {Table} names an owner its root's connection isn't bound to; it isn't polled")]
    private static partial void LogChildUnfit(ILogger logger, string source, string child, string table);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}'s connection {Connection} names no owner its table's isolation admits in {Column}; it's no connection")]
    private static partial void LogOwnerUnusable(ILogger logger, string source, string connection, string column);
}

/// <summary>Whether a root's model takes the row: its own query, query filters and all, over the row its key names.</summary>
internal abstract class RootQuery
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, RootQuery> Made = new();

    public static RootQuery Of(Type root) => Made.GetOrAdd(root, r => (RootQuery)Activator.CreateInstance(typeof(RootQuery<>).MakeGenericType(r))!);

    /// <summary>Whether the root's mapped query, and <paramref name="where"/> when given, takes the row <paramref name="key"/> names.</summary>
    public abstract Task<bool> TakesAsync(DbContext db, string relation, string keyColumn, Guid key, LambdaExpression? where, CancellationToken ct);

    /// <summary>
    /// The key of every row the root's mapped query, and <paramref name="where"/> when given, takes, as the database holds it (a
    /// typed id's Guid).
    /// </summary>
    public abstract Task<IReadOnlyList<Guid>> KeysAsync(DbContext db, string relation, IProperty key, LambdaExpression? where, CancellationToken ct);
}

internal sealed class RootQuery<TRoot> : RootQuery
    where TRoot : class
{
    // Names the model holds, quoted; the key is a parameter.
    private static string Sql(string relation, string keyColumn) => All(relation) + " where " + Identifiers.Quote(keyColumn) + " = @levee_key";

    private static string All(string relation) => "select * from " + relation;

    public override Task<bool> TakesAsync(DbContext db, string relation, string keyColumn, Guid key, LambdaExpression? where, CancellationToken ct) =>
        Taken(db, Sql(relation, keyColumn), where, new NpgsqlParameter<Guid>("levee_key", key)).AnyAsync(ct);

    public override async Task<IReadOnlyList<Guid>> KeysAsync(DbContext db, string relation, IProperty key, LambdaExpression? where, CancellationToken ct)
    {
        var rows = Taken(db, All(relation), where);
        var read = typeof(RootQuery<TRoot>).GetMethod(nameof(Keys), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .MakeGenericMethod(key.ClrType);
        var keys = await (Task<List<object?>>)read.Invoke(null, [rows, key.Name, ct])!;
        var converter = key.GetTypeMapping().Converter;
        return [.. keys.Select(k => (Guid)(converter is null ? k : converter.ConvertToProvider(k))!)];
    }

    /// <summary>The rows the root's model takes, query filters and all, and <paramref name="where"/> when given: one query for a row and for all.</summary>
    private static IQueryable<TRoot> Taken(DbContext db, string sql, LambdaExpression? where, params object[] parameters)
    {
        var rows = db.Set<TRoot>().FromSqlRaw(sql, parameters).AsNoTracking();
        return where is null ? rows : rows.Where((Expression<Func<TRoot, bool>>)where);
    }

    private static async Task<List<object?>> Keys<TKey>(IQueryable<TRoot> rows, string name, CancellationToken ct) =>
        [.. (await rows.Select(r => EF.Property<TKey>(r, name)).ToListAsync(ct)).Select(k => (object?)k)];
}

/// <summary>Which of a child's rows its model takes: its own query, query filters and all, as the database runs it.</summary>
internal abstract class ChildQuery
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, ChildQuery> Made = new();

    public static ChildQuery Of(Type child) => Made.GetOrAdd(child, c => (ChildQuery)Activator.CreateInstance(typeof(ChildQuery<>).MakeGenericType(c))!);

    /// <summary>
    /// The command, unrun, that selects the stored key of each child of <paramref name="roots"/> (of those, the one
    /// <paramref name="named"/> names, when given) the child's mapped query takes, and <paramref name="where"/> when given: what
    /// the model would select, never read through it.
    /// </summary>
    public abstract DbCommand Taken(DbContext db, string relation, string rootKeyColumn, Guid[] roots, IProperty key, (IProperty Property, string Value)? named,
        LambdaExpression? where);
}

internal sealed class ChildQuery<TChild> : ChildQuery
    where TChild : class
{
    public override DbCommand Taken(DbContext db, string relation, string rootKeyColumn, Guid[] roots, IProperty key, (IProperty Property, string Value)? named,
        LambdaExpression? where)
    {
        var rows = db.Set<TChild>().FromSqlRaw(Sql(relation, rootKeyColumn), new NpgsqlParameter<Guid[]>("levee_roots", roots)).AsNoTracking();
        if (where is not null)
        {
            rows = rows.Where((Expression<Func<TChild, bool>>)where);
        }
        if (named is ({ } property, { } value))
        {
            var name = property.Name;
            rows = rows.Where(r => EF.Property<string?>(r, name) == value);
        }
        return (DbCommand)typeof(ChildQuery<TChild>).GetMethod(nameof(Keys), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .MakeGenericMethod(key.ClrType).Invoke(null, [rows, key.Name])!;
    }

    // Names the model holds, quoted; the roots are a parameter. xmin too, which * leaves out: an aggregate's Version maps it, so
    // a where reading the version reads it.
    private static string Sql(string relation, string rootKeyColumn) => "select *, xmin from " + relation + " where " + rootKeyColumn + " = any(@levee_roots)";

    private static DbCommand Keys<TKey>(IQueryable<TChild> rows, string name) => rows.Select(r => EF.Property<TKey>(r, name)).CreateDbCommand();
}

/// <summary>
/// A column read as its property's mapping reads it: as the type the mapping takes from the store, through its converter where
/// it has one, so it's the value the app's model holds (a name stored otherwise, an age kept as Unix seconds, a key kept as
/// <c>timestamptz</c>) and compares as the model compares it.
/// </summary>
internal static class Mapped
{
    public static Func<DbDataReader, int, object?> Reader(IProperty property)
    {
        var mapping = property.GetTypeMapping();
        return (Func<DbDataReader, int, object?>)typeof(Mapped).GetMethod(nameof(Through), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .MakeGenericMethod(mapping.Converter?.ProviderClrType ?? mapping.ClrType).Invoke(null, [mapping.Converter])!;
    }

    private static Func<DbDataReader, int, object?> Through<TStored>(Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter? converter) =>
        (reader, ordinal) => reader.IsDBNull(ordinal) ? null
            : converter is null ? reader.GetFieldValue<TStored>(ordinal) : converter.ConvertFromProvider(reader.GetFieldValue<TStored>(ordinal));
}

internal static class InboundRootChecks
{
    private const string Area = "Inbound";

    public static readonly StartupCheck RootUnmapped = new(Area,
        "The inbound source {0} connects from {1}, which {2} doesn't map. Fix: map {1} in {2}, its own table, keyed by the Guid its sealed webhook keys are bound to.");

    public static readonly StartupCheck RootColumnUnmapped = new(Area,
        "The inbound source {0} reads {1}.{2}, which isn't a column the model maps: Levee reads it from the row. Fix: map {2} as a column of {1}'s table.");

    public static readonly StartupCheck HeldUnderParent = new(Area,
        "The inbound source {0} holds its connections open from {1}, whose table {2} is isolated under a parent: a holder's credential is read as the "
        + "connection, and a parent's level reads only in a transaction that can't hold the holder's claim. Fix: hold it from a scope's, a partition's or the "
        + "platform's root, its table isolated by migrationBuilder.EnableScopeIsolation, EnableScopePartitionIsolation or ShareAcrossScopes.");

    public static readonly StartupCheck ChildUnmapped = new(Area,
        "The inbound source {0} polls per child of {1}, which {2} doesn't map. Fix: map {1} in {2}, its own table, keyed by one column, with its root's key a column of it.");

    public static readonly StartupCheck ChildUnisolated = new(Area,
        "The inbound source {0} polls per child of {1}, but its table {2} isn't isolated as Levee's own policies isolate a table: {3}. A child is polled only "
        + "where its owner is its connection's, so it's proven before any is. Fix: in the migration that creates the table, "
        + "migrationBuilder.EnableScopeIsolation(\"<your_table>\", \"<YourOwnerColumn>\") (or EnableScopePartitionIsolation, EnableScopeParentIsolation, ShareAcrossScopes) "
        + "as its root's table is, and no policy of its own beside it.");

    public static readonly StartupCheck ChildNotItsRoots = new(Area,
        "The inbound source {0} polls {1} per child of {2} by {3}, but {1} is a part of {4}'s aggregate, held to it by its own key: a child named by another key "
        + "would be polled as a connection it isn't under. Fix: o.PolledPer<{4}, {1}>(c => c.{5}, c => c.<YourVendorName>), its root's own key.");

    public static readonly StartupCheck RootKeyNotUuid = new(Area,
        "The inbound source {0} connects from {1}, whose key isn't one Uuid as the database holds it: a connection is named, sealed and polled by its Guid. "
        + "Fix: key {1} by one Guid (or a typed id converted to one), public Guid Id {{ get; private set; }}.");

    public static readonly StartupCheck ChildKeyNotUuid = new(Area,
        "The inbound source {0} polls {1} per child of {3} by {2}, which isn't a Uuid as the database holds it: a child is listed by its root's key. "
        + "Fix: hold {3}'s key in {1}.{2} as its own Guid (or the typed id {3} is keyed by), public Guid {2} {{ get; private set; }}.");

    public static readonly StartupCheck RootsOneTable = new(Area,
        "The inbound source {0} connects from {1}, which share one table ({2}): a delivery is resolved to its root by the table its connection is a row of. "
        + "Fix: connect from each table's root once.");

    public static readonly StartupCheck RootHeldInPartition = new(Area,
        "The inbound source {0} connects from {1}, whose table {2} is isolated by partition and held by holder in {3}: a held row's delivery runs as its holder, "
        + "which acts only in its own scope's key, so it could write in none of the partition's subscopes it's bound to. Fix: hold a holder's connections in a "
        + "table isolated by scope, migrationBuilder.EnableScopeIsolation(\"<your_table>\", \"<YourOwnerColumn>\") then "
        + "EnableScopeHolderIsolation(\"<your_table>\", \"<YourHolderColumn>\"), or leave a partition's root unheld.");

    public static readonly StartupCheck RootUnisolated = new(Area,
        "The inbound source {0} connects from {1}, but its table {2} isn't isolated as Levee's own policies isolate a table: {3}. A delivery is "
        + "bound where the row's isolation puts it, so it's proven before any delivery is. Fix: in the migration that creates the table, "
        + "migrationBuilder.EnableScopeIsolation(\"<your_table>\", \"<YourOwnerColumn>\") for a scope's connection, EnableScopePartitionIsolation or "
        + "EnableScopePartitionReadOnly for a partition's, EnableScopeParentIsolation for a parent's, or ShareAcrossScopes for the platform's, and no "
        + "policy of its own beside it.");
}
