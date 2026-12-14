using System.Data.Common;
using System.Linq.Expressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Levee.EntityFrameworkCore;

/// <summary>Where a connection root's table holds its rows, as Levee's own policies on it say.</summary>
internal enum RootLevel
{
    Scope,

    /// <summary>By the scope's partition (<c>EnableScopePartitionIsolation</c>): bound to the partition, any of its subscopes.</summary>
    Partition,
    Parent,
    Platform,
}

/// <summary>
/// A root's table's isolation, proven from its policies: the level, the column that names the owner (none for the platform's)
/// and its type, and whether only platform operations write its rows, so the caller a row binds can read it and never write it.
/// </summary>
/// <param name="Holder">The column its rows' holder is in, where its scope's isolation is narrowed by holder (<c>levee_holder</c>).</param>
internal sealed record RootIsolation(RootLevel Level, string? Column, bool OnlyPlatformWrites, string? Type = null, string? Holder = null);

/// <summary>
/// A connection root read by Levee, in the read-only unit <see cref="InboundSource.ConnectAsync"/> opens as the platform, one
/// snapshot throughout: whether the app's <c>where</c> takes it, then its owner, its account and its keys' ciphertext straight
/// from its row, by its key. The binding is the owner its table's isolation names; the keys open only under that row's own
/// slots, and only their bytes leave.
/// </summary>
internal sealed partial class PostgresInboundRoots<TContext>(TContext db, IsolationChecked isolated, ILogger<PostgresInboundRoots<TContext>> log,
    CredentialOpeningsTold? openings = null) : IInboundRoots
    where TContext : DbContext
{
    public async Task<Connected?> ReadAsync(string source, InboundRoot root, Guid key, bool accepting, bool keyed, bool locking, CancellationToken ct)
    {
        var (sealing, type, schema, table, relation, isolation) = await TableAsync(source, root, ct);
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
        var account = root.Account is { } named
            ? Column(type, type.FindProperty(named) ?? throw new RepeatedBugException(InboundRootChecks.RootColumnUnmapped.Format(source, root.Type.Name, named)))
            : null;
        var endpoint = SealedColumns.EndpointsOf(type) is [var held] ? Column(type, held) : null;
        var row = await RowAsync(relation, keyColumn, key, isolation.Column, account, endpoint, slots, ct);
        if (row is null || (keyed && row.Value.Keys.All(k => k is null)))
        {
            return null;
        }
        if (Bind(source, schema, table, isolation, key, row.Value.Owner) is not var (caller, binding))
        {
            return null;
        }
        if (!accepting)
        {
            return new Connected(caller, binding, null, Owned: false);
        }
        var keys = Open(source, root, sealing, schema, table, key, slots, row.Value.Keys, SealedColumns.OriginOf(row.Value.Endpoint), caller);
        return new Connected(caller, binding, keys.Count == 0 ? null : new InboundMaterial(keys) { Account = row.Value.Account }, Owned: true);
    }

    public async Task<IReadOnlyList<(Guid Key, InboundBinding Binding)>> ListAsync(string source, InboundRoot root, CancellationToken ct)
    {
        var (_, type, schema, table, relation, isolation) = await TableAsync(source, root, ct);
        var key = type.FindPrimaryKey()!.Properties[0];
        var keyColumn = Column(type, key);
        var taken = await RootQuery.Of(root.Type).KeysAsync(db, relation, key, root.Where, ct);
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandText = $"select {Identifiers.Quote(keyColumn)}, {(isolation.Column is { } owner ? $"{Identifiers.Quote(owner)}::text" : "null::text")} "
            + $"from {relation} where {Identifiers.Quote(keyColumn)} = any(@levee_keys)";
        command.Parameters.Add(new NpgsqlParameter<Guid[]>("levee_keys", [.. taken]));
        var listed = new List<(Guid, InboundBinding)>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var row = reader.GetGuid(0);
            if (Bind(source, schema, table, isolation, row, await reader.IsDBNullAsync(1, ct) ? null : reader.GetString(1)) is var (_, binding))
            {
                listed.Add((row, binding));
            }
        }
        return listed;
    }

    /// <summary>The root's mapping, where its rows are, and its table's isolation, proven once per database.</summary>
    private async Task<(SealedUnit Sealing, IEntityType Type, string Schema, string Table, string Relation, RootIsolation Isolation)> TableAsync(string source,
        InboundRoot root, CancellationToken ct)
    {
        var sealing = Aggregates.SealingOf(db) ?? throw new InvalidOperationException($"{root.Type.Name} is read for a delivery only in Levee's own unit of work.");
        var type = db.Model.FindEntityType(root.Type) ?? throw new RepeatedBugException(InboundRootChecks.RootUnmapped.Format(source, root.Type.Name, typeof(TContext).Name));
        var (schema, table, relation) = await WhereAsync(sealing, type, source, root.Type, ct);
        if (!isolated.Roots.TryGetValue((type, sealing.Target), out var isolation))
        {
            var (proven, problem) = await InboundRootIsolation.ProveAsync(db, relation, ct);
            isolation = proven ?? throw new RepeatedBugException(InboundRootChecks.RootUnisolated.Format(source, root.Type.Name, relation, problem));
            isolated.Roots.TryAdd((type, sealing.Target), isolation);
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
              ?? throw new RepeatedBugException(InboundRootChecks.RootUnmapped.Format(source, named.Name, typeof(TContext).Name));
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
            ?? throw new RepeatedBugException(InboundRootChecks.ChildUnmapped.Format(source, children.Type.Name, typeof(TContext).Name));
        var (_, _, relation) = await WhereAsync(sealing, type, source, children.Type, ct);
        if (!isolated.Roots.TryGetValue((type, sealing.Target), out var isolation))
        {
            var (proven, problem) = await InboundRootIsolation.ProveAsync(db, relation, ct);
            isolation = proven ?? throw new RepeatedBugException(InboundRootChecks.ChildUnisolated.Format(source, children.Type.Name, relation, problem));
            isolated.Roots.TryAdd((type, sealing.Target), isolation);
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
            // Held before the query judges them, and named by their place alone (a partition's table and the row's place in it): a
            // change racing this is waited for, then read.
            await using var hold = db.Database.GetDbConnection().CreateCommand();
            hold.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
            hold.CommandText = $"select tableoid::text || ':' || ctid::text from {relation} where {rootKey} = any(@levee_roots)"
                + (child is null ? "" : $" and {nameColumn} = @levee_child") + " order by tableoid, ctid for share";
            hold.Parameters.Add(new NpgsqlParameter<Guid[]>("levee_roots", [.. roots.Keys]));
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
            + $"c.{nameColumn}, {(ageColumn is null ? "null" : $"c.{ageColumn}")} from {relation} c "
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
                if (!Fits(roots[at], isolation, await reader.IsDBNullAsync(1, ct) ? null : reader.GetString(1)))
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
    /// Whether a child's owner, as its table's isolation names it, is where its root's deliveries are bound: so no tenant's row
    /// names another's connection to be polled for it.
    /// </summary>
    internal static bool Fits(InboundBinding root, RootIsolation child, string? owner) =>
        root.Scope is { } scope ? child.Level == RootLevel.Scope && owner == scope
        : root.Partition is { } partition ? (child.Level == RootLevel.Partition && owner == partition)
            || (child.Level == RootLevel.Scope && owner is not null && owner.Split(WorkScope.PartitionSeparator)[0] == partition)
        : root.Parent is { } parent ? child.Level == RootLevel.Parent && owner == parent
        : child.Level == RootLevel.Platform;

    private static string RowName(string schema, string table) => $"{Uri.EscapeDataString(schema)}.{Uri.EscapeDataString(table)}";

    /// <summary>
    /// Who the row's deliveries run as and where, from the owner its table's isolation names, as the database holds it; null
    /// when that owner is no scope the isolation admits.
    /// </summary>
    private (Principal Caller, InboundBinding Binding)? Bind(string source, string schema, string table, RootIsolation isolation, Guid key, string? owner)
    {
        // A partition's key reads as everything before its first ':', so one holding ':' would bind a subscope the row's policy never admits.
        if (isolation.Level != RootLevel.Platform && (string.IsNullOrWhiteSpace(owner) || (isolation.Level == RootLevel.Partition && owner.Contains(WorkScope.PartitionSeparator))))
        {
            LogOwnerUnusable(log, source, $"{Identifiers.Quote(schema)}.{Identifiers.Quote(table)}/{key:D}", isolation.Column!);
            return null;
        }
        var rowName = RowName(schema, table);
        return isolation.Level switch
        {
            RootLevel.Platform => (new SystemPrincipal(ConnectionSubject.Of(source, rowName, key)), InboundBinding.Platform($"{rowName}/{key:D}@platform")),
            RootLevel.Parent => (new ConnectionUnderParent(source, rowName, key, owner!), InboundBinding.UnderParent($"{rowName}/{key:D}@parent:{owner}", owner!)),
            // Named as a scope's owner is, as it was before a partition was bound whole: its deliveries' keys and its poll's cursor carry over.
            RootLevel.Partition => (new ConnectionInScope(source, rowName, key, owner!), InboundBinding.InPartition($"{rowName}/{key:D}@scope:{owner}", owner!)),
            _ => (new ConnectionInScope(source, rowName, key, owner!), InboundBinding.InScope($"{rowName}/{key:D}@scope:{owner}", owner!)),
        };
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
        string? origin, Principal caller)
    {
        var protection = sealing.Protection ?? throw new RepeatedBugException(SealedChecks.NoKeyRingForSealedCredentials.Format(typeof(TContext).Name));
        var keys = new List<byte[]>();
        Exception? unreachable = null;
        for (var i = 0; i < slots.Count; i++)
        {
            if (ciphertexts[i] is not { } ciphertext)
            {
                continue;
            }
            var slot = new SealedSlot(sealing.Database, schema, table, slots[i], key);
            var (outcome, payload, failure) = SealedOpen.Open(bytes => protection.CreateProtector(slot.PurposesHeldTo(origin)).Unprotect(bytes), ciphertext);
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
            throw new InvalidOperationException(InboundChecks.KeyUnreachable.Format(source, $"{schema}.{table}/{key:D}"), unreachable);
        }
        return keys;
    }

    /// <summary>
    /// The row's owner and account as the database holds them (as text, whatever the model makes of them), its endpoint's text,
    /// which its keys are held to, and its keys' ciphertext.
    /// </summary>
    private async Task<(string? Owner, string? Account, string? Endpoint, byte[]?[] Keys)?> RowAsync(string relation, string keyColumn, Guid key, string? owner,
        string? account, string? endpoint, List<string> slots, CancellationToken ct)
    {
        var columns = new List<string>
        {
            owner is null ? "null::text" : $"{Identifiers.Quote(owner)}::text", account is null ? "null::text" : $"{Identifiers.Quote(account)}::text",
            endpoint is null ? "null::text" : $"{Identifiers.Quote(endpoint)}::text",
        };
        columns.AddRange(slots.Select(Identifiers.Quote));
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandText = $"select {string.Join(", ", columns)} from {relation} where {Identifiers.Quote(keyColumn)} = @levee_key";
        command.Parameters.Add(new NpgsqlParameter<Guid>("levee_key", key));
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }
        var keys = new byte[]?[slots.Count];
        for (var i = 0; i < keys.Length; i++)
        {
            keys[i] = await reader.IsDBNullAsync(i + 3, ct) ? null : reader.GetFieldValue<byte[]>(i + 3);
        }
        return (await Text(reader, 0, ct), await Text(reader, 1, ct), await Text(reader, 2, ct), keys);

        static async Task<string?> Text(DbDataReader reader, int at, CancellationToken ct) => await reader.IsDBNullAsync(at, ct) ? null : reader.GetString(at);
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

/// <summary>A name the model holds, quoted as Postgres reads it whatever it is.</summary>
internal static class Identifiers
{
    public static string Quote(string name) => $"\"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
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

/// <summary>
/// Proves how a root's table is isolated from its policies, as Levee's installers write them: forced row-level security, exactly
/// one of their sets of policies, each for the command, roles and permissiveness they're made with, its predicates the text
/// Postgres prints for them, and its dependencies exactly Levee's own functions and the owner's column. Anything else is no
/// isolation Levee can bind a delivery to.
/// </summary>
internal static class InboundRootIsolation
{
    // Plain: the policy depends on nothing but Levee's functions and its own table: an operator, a cast, a type or a collation
    // of the app's, which can print as Postgres's own, makes it no isolation Levee wrote.
    private sealed record Policy(string Name, string Command, bool Permissive, bool Public, bool Plain, string? Using, string? Check, string[] Columns,
        string[] Printed, string[] Types, long[] Functions, bool[] Numbers);

    /// <param name="platformOnly">Whether <c>EnablePlatformOnly</c>'s policy is an isolation too: a credential handed in a long step's own read is
    /// read as its caller, whom that policy shows no row unless it's the platform; no delivery is bound to such a table.</param>
    /// <param name="held">Whether a holder's policy (<c>EnableScopeHolderIsolation</c>) over a scope's or a partition's isolation is one
    /// too: only where what reads the table reads it as its rows' holder, as a long step's handover does (its process's holder);
    /// binding a vendor's delivery doesn't yet.</param>
    /// <param name="oid">The table by its oid, where the role reaches it only through a view in a schema it can't name.</param>
    public static async Task<(RootIsolation? Isolation, string Problem)> ProveAsync(DbContext db, string relation, CancellationToken ct, bool platformOnly = false,
        bool held = false, long? oid = null)
    {
        var (problem, policies, platform, scope, parent) = await ReadAsync(db, relation, ct, oid);
        if (problem is not null)
        {
            return (null, problem);
        }
        if (policies.FirstOrDefault(p => p.Name == LeveeSchema.HolderPolicy) is not { } holder)
        {
            return Judge(policies, platform, scope, parent, platformOnly);
        }
        if (!held)
        {
            return (null, $"its rows are held by holder ({LeveeSchema.HolderPolicy}), which this doesn't read as their holder");
        }
        if (!IsHolder(holder, await HolderFunctionsAsync(db, ct)))
        {
            return (null, $"its {LeveeSchema.HolderPolicy} policy isn't the one EnableScopeHolderIsolation writes");
        }
        var (isolation, beneath) = Judge([.. policies.Where(p => p != holder)], platform, scope, parent, platformOnly: false);
        return isolation is { Level: RootLevel.Scope or RootLevel.Partition, OnlyPlatformWrites: false }
            ? (isolation with { Holder = holder.Columns[0] }, "")
            : (null, isolation is null ? beneath : "a holder is inside a scope's or a partition's isolation, and its other policies are another's");
    }

    /// <summary>The oids of this installation's holder functions, <c>levee_holder()</c> and <c>levee_holders_any()</c>; none where it predates them.</summary>
    private static async Task<long[]> HolderFunctionsAsync(DbContext db, CancellationToken ct)
    {
        var levee = db.LeveeSchemaName();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = """
            select coalesce(pg_catalog.to_regprocedure(pg_catalog.quote_ident(@levee) || '.levee_holder()')::oid::int8, 0),
              coalesce(pg_catalog.to_regprocedure(pg_catalog.quote_ident(@levee) || '.levee_holders_any()')::oid::int8, 0)
            """;
        command.Parameters.Add(new NpgsqlParameter<string>("levee", levee));
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return [reader.GetInt64(0), reader.GetInt64(1)];
    }

    // Restrictive, for every command, its check its using, over one column of a key's type, reading Levee's two holder functions alone.
    private static bool IsHolder(Policy p, long[] functions) =>
        functions.All(f => f != 0) && p is { Command: "*", Permissive: false, Public: true, Plain: true, Columns: [_], Printed: [var printed], Types: [var type] }
        && IsKeyType(type) && p.Using == Holder(printed, type) && p.Check == p.Using && p.Functions.Order().SequenceEqual(functions.Order());

    /// <summary>The predicate <see cref="LeveeSchema.HolderIsolation"/> writes for a holder column of <paramref name="type"/>, as Postgres prints it.</summary>
    private static string Holder(string column, string type) =>
        $"(levee_holders_any() OR ({column} IS NULL) OR ({(type == "text" ? column : $"({column})::text")} = (NULLIF(levee_holder(), ''::text) COLLATE \"C\")))";

    /// <summary>
    /// Each policy on the table <paramref name="oid"/> names that's named as one of Levee's comparing a key (its scope's, its
    /// partition's, its parent's), as it isn't what Levee's installer writes now, with its write policy beside a read one; a
    /// write policy whose read is gone, named with the installer that puts both back on <paramref name="relation"/>; and Levee's
    /// policies there together, where they're more than one installer's, since Postgres admits a row any one of them admits.
    /// Apart from those, a policy keyed by a column of no key's type, with the migration that moves it. None where all are.
    /// Policies of other names are the app's own, not judged here.
    /// </summary>
    public static async Task<(IReadOnlyList<string> Inexact, IReadOnlyList<string> Unkeyed)> KeysUnheldAsync(DbContext db, long oid, string relation,
        CancellationToken ct)
    {
        var (problem, policies, platform, scope, parent) = await ReadAsync(db, "", ct, oid);
        if (problem is not null)
        {
            return ([problem], []);
        }
        var table = relation.Replace("\"", "", StringComparison.Ordinal);
        var named = db.LeveeSchemaName() is "public" ? "" : $", schema: \"{db.LeveeSchemaName()}\"";
        var levees = policies.Select(p => p.Name).Where(LeveeSchema.LeveePolicies.Contains).Order(StringComparer.Ordinal).ToList();
        switch (levees)
        {
            case ["levee_partition_write"]:
                return ([$"levee_partition_write without its levee_partition_read: EnableScopePartitionReadOnly(\"{table}\", \"<YourPartitionColumn>\"{named}) again"], []);
            case ["levee_parent_write"]:
                return ([$"levee_parent_write without its levee_parent_read: EnableScopeParentIsolation(\"{table}\", \"<YourParentColumn>\"{named}) again"], []);
        }
        string[][] installed = [["levee_scope"], ["levee_partition_read", "levee_partition_write"], ["levee_parent_read", "levee_parent_write"]];
        if (!installed.Any(one => one.SequenceEqual(levees, StringComparer.Ordinal)))
        {
            return ([$"{string.Join(", ", levees)} together"], []);
        }
        var unkeyed = policies.Where(p => p is { Name: "levee_scope" or "levee_partition_read" or "levee_parent_read", Types: [var type] } && !IsKeyType(type)).ToList();
        if (unkeyed.Count > 0)
        {
            return ([], [.. unkeyed.Select(p => Unkeyed(p, relation, table, named))]);
        }
        bool Writes(string name) => policies.Any(p => p.Name == name && Is(p, "*", [WritesPredicate], [], platform));
        return ([.. policies.Where(p => p switch
        {
            { Name: "levee_scope", Columns: [var column], Printed: [var printed], Types: [var type] } =>
                !Is(p, "*", Keyed(printed, type, Scope), [column], platform, scope) && !Is(p, "*", Keyed(printed, type, Partition), [column], platform, scope),
            { Name: "levee_partition_read", Columns: [var column], Printed: [var printed], Types: [var type] } =>
                !Is(p, "r", Keyed(printed, type, Partition), [column], platform, scope) || !Writes("levee_partition_write"),
            { Name: "levee_parent_read", Columns: [var column], Printed: [var printed], Types: [var type] } =>
                !Is(p, "r", Keyed(printed, type, Parent), [column], platform, parent) || !Writes("levee_parent_write"),
            { Name: "levee_scope" or "levee_partition_read" or "levee_parent_read" } => true,
            _ => false,
        }).Select(p => p.Name)], []);
    }

    private static bool IsKeyType(string type) => LeveeSchema.KeyTypes.Contains(type.Split('(')[0], StringComparer.Ordinal);

    /// <summary>
    /// The migration that moves a policy keyed by a column of no key's type: Postgres alters no column a policy reads, and no
    /// installer takes the column until it's a key's. The installer is named only where the policy is the one it wrote before
    /// 0.15.0, the key cast to a type of the app's choosing.
    /// </summary>
    private static string Unkeyed(Policy p, string relation, string table, string named)
    {
        bool Was(string key, string command)
        {
            var cast = $"(levee_platform() OR ({p.Printed[0]} = (NULLIF({key}, ''::text))::";
            return p.Command == command && p.Using is { } u && p.Check == (command == "*" ? u : null) && u.StartsWith(cast, StringComparison.Ordinal)
                && System.Text.RegularExpressions.Regex.IsMatch(u[cast.Length..], @"^[a-z ]+(\([0-9, ]+\))?\)\)$");
        }
        var installer = p.Name switch
        {
            "levee_scope" when Was(Scope, "*") => "EnableScopeIsolation",
            "levee_scope" when Was(Partition, "*") => "EnableScopePartitionIsolation",
            "levee_partition_read" when Was(Partition, "r") => "EnableScopePartitionReadOnly",
            "levee_parent_read" when Was(Parent, "r") => "EnableScopeParentIsolation",
            _ => null,
        };
        // A type that keeps each owner one value: bigint only where a number is a whole one.
        var (to, where) = p.Numbers[0] ? ("bigint", " where every value is a whole number in its range (else text, one spelling per owner)")
            : ("text", " in one spelling per owner");
        // A parent's column has its mapping's type, so neither moves alone, and the mapping is made again in the type both moved to.
        var parent = p.Name == "levee_parent_read";
        return $"{table}.{p.Columns[0]} {p.Types[0]} ({p.Name}): drop policy if exists {p.Name} on {relation}; alter table {relation} alter column {p.Printed[0]} type {to} "
            + $"using {p.Printed[0]}::{to}{where}"
            + (parent ? ", and the parent mapping's parent column, where one is declared, to the same type, with every other table named here that reads it, "
                + "each policy dropped and each column moved before any installer runs" : "") + "; "
            + (installer is null ? "the installer it was isolated with" : $"migrationBuilder.{installer}(\"{table}\", \"{p.Columns[0]}\"{named})")
            + (parent ? $", then, once for them all, migrationBuilder.EnableScopeParents(\"<YourParentsTable>\", \"<YourPartitionColumn>\", \"<YourParentColumn>\"{named})" : "")
            + (parent ? ", each call" : ", the call") + " taken out of the migration that made it before";
    }

    private static async Task<(string? Problem, List<Policy> Policies, long Platform, long Scope, long Parent)> ReadAsync(DbContext db, string relation, CancellationToken ct,
        long? oid = null)
    {
        var levee = db.LeveeSchemaName();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        // Its first statement sets how names print for the rest of this transaction, or of this batch outside one, so a
        // session quoting every identifier prints the predicates as Levee's installers are compared with.
        command.CommandText = """
            select pg_catalog.set_config('quote_all_identifiers', 'off', true);
            select c.relrowsecurity and c.relforcerowsecurity, pg_catalog.quote_ident(@levee),
              coalesce(pg_catalog.to_regprocedure(pg_catalog.quote_ident(@levee) || '.levee_platform()')::oid::int8, 0),
              coalesce(pg_catalog.to_regprocedure(pg_catalog.quote_ident(@levee) || '.levee_scope()')::oid::int8, 0),
              coalesce(pg_catalog.to_regprocedure(pg_catalog.quote_ident(@levee) || '.levee_parent()')::oid::int8, 0)
            from pg_catalog.pg_class c where c.oid = coalesce(@oid, pg_catalog.to_regclass(@relation));
            select p.polname::text, p.polcmd::text, p.polpermissive, p.polroles = '{0}'::oid[],
              not exists (select 1 from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
                and not (d.refclassid = 'pg_catalog.pg_proc'::regclass or (d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjid = p.polrelid))),
              pg_catalog.pg_get_expr(p.polqual, p.polrelid), pg_catalog.pg_get_expr(p.polwithcheck, p.polrelid),
              -- Each dependency is recorded once per predicate: USING's and WITH CHECK's.
              coalesce(c.names, '{}'), coalesce(c.printed, '{}'), coalesce(c.types, '{}'),
              array(select distinct d.refobjid::int8 from pg_catalog.pg_depend d
                    where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid and d.refclassid = 'pg_catalog.pg_proc'::regclass order by 1),
              coalesce(c.numbers, '{}')
            from pg_catalog.pg_policy p
            left join lateral (
              select array_agg(a.attname::text order by a.attname) as names, array_agg(pg_catalog.quote_ident(a.attname) order by a.attname) as printed,
                array_agg(pg_catalog.format_type(a.atttypid, a.atttypmod) order by a.attname) as types,
                array_agg(t.typcategory = 'N' order by a.attname) as numbers
              from pg_catalog.pg_attribute a join pg_catalog.pg_type t on t.oid = a.atttypid
              where a.attrelid = p.polrelid and a.attnum in (select d.refobjsubid from pg_catalog.pg_depend d
                where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid and d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjsubid > 0)
            ) c on true
            where p.polrelid = coalesce(@oid, pg_catalog.to_regclass(@relation)) order by 1;
            """;
        command.Parameters.Add(new NpgsqlParameter<string>("levee", levee));
        command.Parameters.Add(new NpgsqlParameter<string>("relation", relation));
        // A table a view reaches in a schema the role can't name is found by its oid alone.
        command.Parameters.Add(new NpgsqlParameter("oid", NpgsqlTypes.NpgsqlDbType.Oid) { Value = oid is { } known ? (uint)known : DBNull.Value });
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.NextResultAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return ("it isn't found where the transaction resolves names", [], 0, 0, 0);
        }
        if (!reader.GetBoolean(0))
        {
            return ("its row-level security isn't on and forced", [], 0, 0, 0);
        }
        // As Postgres prints an identifier in an expression: quoted only where it must be.
        var quoted = reader.GetString(1);
        var (platform, scope, parent) = (reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4));
        await reader.NextResultAsync(ct);
        var policies = new List<Policy>();
        while (await reader.ReadAsync(ct))
        {
            policies.Add(new(reader.GetString(0), reader.GetString(1), reader.GetBoolean(2), reader.GetBoolean(3), reader.GetBoolean(4),
                await reader.IsDBNullAsync(5, ct) ? null : Unqualified(reader.GetString(5), quoted),
                await reader.IsDBNullAsync(6, ct) ? null : Unqualified(reader.GetString(6), quoted),
                reader.GetFieldValue<string[]>(7), reader.GetFieldValue<string[]>(8), reader.GetFieldValue<string[]>(9), reader.GetFieldValue<long[]>(10),
                reader.GetFieldValue<bool[]>(11)));
        }
        return (null, policies, platform, scope, parent);
    }

    private const string WritesPredicate = "levee_platform()";
    private const string Scope = "levee_scope()";
    private const string Partition = "split_part(levee_scope(), ':'::text, 1)";
    private const string Parent = "( SELECT levee_parent() AS levee_parent)";

    // A policy for every command checks a write as it reads (its WITH CHECK its USING); a read's has none.
    private static bool Is(Policy p, string command, IReadOnlyCollection<string> @using, string[] columns, params long[] functions) =>
        p.Command == command && p.Permissive && p.Public && p.Plain && p.Using is { } predicate && @using.Contains(predicate)
        && p.Check == (command == "*" ? predicate : null)
        && p.Columns.SequenceEqual(columns, StringComparer.Ordinal) && p.Functions.Order().SequenceEqual(functions.Order());

    private static (RootIsolation?, string) Judge(List<Policy> policies, long platform, long scope, long parent, bool platformOnly)
    {
        var names = string.Join(", ", policies.Select(p => p.Name));
        const string Before = " (one from before 0.15.0, comparing its key through a cast or its column's collation, is moved by UpgradeLeveeSchema)";
        switch (policies)
        {
            case [{ Name: "levee_scope", Columns: [var column], Printed: [var printed], Types: [var type] } only]:
                return Is(only, "*", Keyed(printed, type, Scope), [column], platform, scope) ? (new(RootLevel.Scope, column, false, type), "")
                    : Is(only, "*", Keyed(printed, type, Partition), [column], platform, scope) ? (new(RootLevel.Partition, column, false, type), "")
                    : (null, "its levee_scope policy isn't the one EnableScopeIsolation, EnableScopePartitionIsolation or EnableDeclaredIsolation writes" + Before);
            case [{ Name: "levee_parent_read", Columns: [var column], Printed: [var printed], Types: [var type] } read, { Name: "levee_parent_write" } write]:
                return Is(read, "r", Keyed(printed, type, Parent), [column], platform, parent) && Is(write, "*", [WritesPredicate], [], platform)
                    ? (new(RootLevel.Parent, column, true, type), "")
                    : (null, "its levee_parent_read and levee_parent_write policies aren't the ones EnableScopeParentIsolation writes" + Before);
            // Bound as a partition's root is, its writes the platform's: no fill kept for everyone takes it as the platform's.
            case [{ Name: "levee_partition_read", Columns: [var column], Printed: [var printed], Types: [var type] } read, { Name: "levee_partition_write" } write]:
                return Is(read, "r", Keyed(printed, type, Partition), [column], platform, scope) && Is(write, "*", [WritesPredicate], [], platform)
                    ? (new(RootLevel.Partition, column, true, type), "")
                    : (null, "its levee_partition_read and levee_partition_write policies aren't the ones EnableScopePartitionReadOnly writes" + Before);
            case [{ Name: "levee_shared_read" } read, { Name: "levee_shared_write" } write]:
                return Is(read, "r", ["true"], []) && Is(write, "*", [WritesPredicate], [], platform)
                    ? (new(RootLevel.Platform, null, true), "")
                    : (null, "its levee_shared_read and levee_shared_write policies aren't the ones ShareAcrossScopes writes");
            case [{ Name: "levee_platform_only" } only] when platformOnly:
                return Is(only, "*", [WritesPredicate], [], platform)
                    ? (new(RootLevel.Platform, null, true), "")
                    : (null, "its levee_platform_only policy isn't the one EnablePlatformOnly writes");
            default:
                return (null, policies.Count == 0 ? "it has no policy" : $"its policies ({names}) aren't one of Levee's isolations");
        }
    }

    /// <summary>
    /// The predicate <see cref="LeveeSchema.Keyed"/> writes for an owner column of <paramref name="type"/>, as Postgres prints it:
    /// the column's own text (a text column's needs no cast) equal to the key under "C". None for a type outside
    /// <see cref="LeveeSchema.KeyTypes"/>, whose text isn't one spelling of each value.
    /// </summary>
    private static string[] Keyed(string column, string type, string key) =>
        LeveeSchema.KeyTypes.Contains(type.Split('(')[0], StringComparer.Ordinal)
            ? [$"(levee_platform() OR ({(type == "text" ? column : $"({column})::text")} = (NULLIF({key}, ''::text) COLLATE \"C\")))"]
            : [];

    /// <summary>The predicate with Levee's schema left off its functions, as Postgres prints them when it's on the search path; the dependencies say which functions they are.</summary>
    private static string Unqualified(string predicate, string levee) => predicate.Replace($"{levee}.levee_", "levee_", StringComparison.Ordinal);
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

    public static readonly StartupCheck RootUnisolated = new(Area,
        "The inbound source {0} connects from {1}, but its table {2} isn't isolated as Levee's own policies isolate a table: {3}. A delivery is "
        + "bound where the row's isolation puts it, so it's proven before any delivery is. Fix: in the migration that creates the table, "
        + "migrationBuilder.EnableScopeIsolation(\"<your_table>\", \"<YourOwnerColumn>\") for a scope's connection, EnableScopePartitionIsolation or "
        + "EnableScopePartitionReadOnly for a partition's, EnableScopeParentIsolation for a parent's, or ShareAcrossScopes for the platform's, and no "
        + "policy of its own beside it.");
}
