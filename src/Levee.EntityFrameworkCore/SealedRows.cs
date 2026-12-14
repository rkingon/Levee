using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// One sealed column of one row, read for a long step's handover in Levee's own unit, as the step's caller: the table held for
/// share first, so no change to its policies commits before this transaction ends, then proven where its slots were sealed and
/// isolated by Levee's own policies, here rather than once per Host. Row-level security then shows the caller its own rows alone.
/// </summary>
internal sealed class PostgresSealedRows<TContext>(TContext db) : ISealedRows
    where TContext : DbContext
{
    public async Task<SealedRead> ReadAsync(Type root, string column, Guid key, CancellationToken ct, string? owner = null, bool held = false)
    {
        var sealing = Aggregates.SealingOf(db) ?? throw new InvalidOperationException($"{root.Name}'s credential is read for a handover only in Levee's own unit of work.");
        if (Mapped(root, column) is not { } mapping || !sealing.Schemas.TryGetValue(mapping.Type, out var schema))
        {
            throw new RepeatedBugException(SealedChecks.HandedRootUnmapped.Format(root.Name, typeof(TContext).Name, column));
        }
        var (type, table, name) = mapping;
        var mapped = type.GetSchema() is { } declared ? $"{Identifiers.Quote(declared)}.{Identifiers.Quote(table)}" : Identifiers.Quote(table);
        var relation = $"{Identifiers.Quote(schema)}.{Identifiers.Quote(table)}";
        await ExecuteAsync($"lock table {mapped} in access share mode", ct);
        // A table of the same name ahead on the search path since its slots were sealed is read in its place: nothing of it is proven.
        if (await db.Database.SqlQuery<string>($"""
                select n.nspname::text as "Value" from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
                where c.oid = pg_catalog.to_regclass({mapped})
                """).SingleOrDefaultAsync(ct) != schema)
        {
            throw new RepeatedBugException(SealedChecks.HandedTableUnisolated.Format(root.Name, relation, "the name resolves elsewhere than where its slots were sealed"));
        }
        // A held table's row only for a reader that opens it as its holder (a long step's, its process's holder).
        var (isolation, problem) = await InboundRootIsolation.ProveAsync(db, relation, ct, platformOnly: true, held: held);
        if (isolation is null)
        {
            throw new RepeatedBugException(SealedChecks.HandedTableUnisolated.Format(root.Name, relation, problem));
        }
        var byScope = isolation.Level is RootLevel.Scope or RootLevel.Partition;
        var keyColumn = Column(type, type.FindPrimaryKey()!.Properties[0]);
        var endpoint = SealedColumns.EndpointsOf(type) is [var endpointColumn] ? $"{Identifiers.Quote(Column(type, endpointColumn))}::text" : "null::text";
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        var owned = owner is null ? "" : byScope ? $" and {Identifiers.Quote(isolation.Column!)}::text collate pg_catalog.\"C\" = @levee_owner" : " and false";
        var holder = isolation.Holder is { } holderColumn ? $"{Identifiers.Quote(holderColumn)}::text" : "null::text";
        command.CommandText = $"select {Identifiers.Quote(name)}, {endpoint}, {holder} from {relation} where {Identifiers.Quote(keyColumn)} = @levee_key{owned}";
        command.Parameters.Add(new NpgsqlParameter<Guid>("levee_key", key));
        if (owner is not null)
        {
            command.Parameters.Add(new NpgsqlParameter<string>("levee_owner", owner));
        }
        byte[]? ciphertext = null;
        string? origin = null;
        string? rowHolder = null;
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            if (await reader.ReadAsync(ct))
            {
                ciphertext = await reader.IsDBNullAsync(0, ct) ? null : reader.GetFieldValue<byte[]>(0);
                origin = await reader.IsDBNullAsync(1, ct) ? null : SealedColumns.OriginOf(reader.GetString(1));
                rowHolder = await reader.IsDBNullAsync(2, ct) ? null : reader.GetString(2);
            }
        }
        return new SealedRead(root, new SealedSlot(sealing.Database, schema, table, name, key), ciphertext, origin, byScope, rowHolder);
    }

    public string? Unmapped(Type root, string column) =>
        Mapped(root, column) is null ? typeof(TContext).Name : null;

    // A table of its own: a split or inherited mapping's column may be in another table than the one read here.
    private (IEntityType Type, string Table, string Column)? Mapped(Type root, string column) =>
        db.Model.FindEntityType(root) is { } type && type.FindProperty(column) is { } property && SealedColumns.IsSealed(property.ClrType)
        && type.GetTableName() is { } table && !type.IsAbstract() && !type.GetMappingFragments(StoreObjectType.Table).Any()
        && property.GetColumnName(StoreObjectIdentifier.Table(table, type.GetSchema())) is { } name
            ? (type, table, name)
            : null;

    private async Task ExecuteAsync(string sql, CancellationToken ct)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct);
    }

    private static string Column(IEntityType type, IProperty property) =>
        property.GetColumnName(StoreObjectIdentifier.Table(type.GetTableName()!, type.GetSchema())) ?? property.Name;
}

/// <summary>Data Protection's key ring, as a sealed credential's slot opens under it.</summary>
internal sealed class DataProtectionSealedKeyRing(IDataProtectionProvider? protection) : ISealedKeyRing
{
    public bool Present => protection is not null;

    public (SealedOutcome Outcome, IReadOnlyDictionary<string, string?>? Payload, Exception? Failure) Open(string[] purposes, byte[] ciphertext) =>
        SealedOpen.Open(bytes => protection!.CreateProtector(purposes).Unprotect(bytes), ciphertext);
}
