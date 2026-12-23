using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// The app's row a consent's attempt was begun for, as its finish reads it again: the table, key, grant and holder columns
/// the model maps, read under the caller's own scope and holder, so a row removed, given another grant or another holder, or
/// out of the caller's reach since stops the finish before its code is spent. Read, never locked, beside the operation: a write
/// that removes the row or gives it another grant takes the row before the grant, and retires the grant in its own transaction;
/// a confirm, in the operation's own transaction, holds it once it holds the grant.
/// </summary>
internal sealed class AttemptRows
{
    private readonly string _table;
    private readonly string _key;
    private readonly string _grant;
    private readonly string? _holder;

    private AttemptRows(string table, string key, string grant, string? holder) => (_table, _key, _grant, _holder) = (table, key, grant, holder);

    /// <summary>The mapping of <paramref name="row"/>'s table in the unit's model; null where the model maps no grant there.</summary>
    public static AttemptRows? Of(DbContext? db, OAuthConnectionRow row)
    {
        if (db is null || Aggregates.SealingOf(db) is not { } sealing)
        {
            return null;
        }
        foreach (var type in db.Model.GetEntityTypes())
        {
            if (type.GetTableName() is not { } table || table != row.Table || !sealing.Schemas.TryGetValue(type, out var schema) || schema != row.Schema
                || SealedColumns.GrantsOf(type) is not [var grant])
            {
                continue;
            }
            var stored = StoreObjectIdentifier.Table(table, type.GetSchema());
            string Column(IProperty property) => Quoted(property.GetColumnName(stored) ?? property.Name);
            return new AttemptRows($"{Quoted(schema)}.{Quoted(table)}", Column(type.FindPrimaryKey()!.Properties[0]), Column(grant),
                SealedColumns.HolderOf(type) is { } holder ? Column(holder) : null);
        }
        return null;
    }

    /// <summary>
    /// Whether the row is there for the caller, still names the attempt's grant, and is held as it was when the attempt began;
    /// held, where <paramref name="share"/>, until <paramref name="tx"/> ends, so no write gives it another holder meanwhile.
    /// </summary>
    public async Task<bool> StandsAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, OAuthConnectionRow row, string? holder, CancellationToken ct, bool share = false)
    {
        await using var command = new NpgsqlCommand(
            $"select {_grant}::uuid, {(_holder is null ? "null::text" : $"{_holder}::text")} from {_table} where {_key} = $1{(share ? " for share" : "")}", connection, tx);
        command.Parameters.Add(new NpgsqlParameter { Value = row.Key });
        await using var read = await command.ExecuteReaderAsync(ct);
        return await read.ReadAsync(ct) && !read.IsDBNull(0) && read.GetGuid(0) == row.Grant
            && (read.IsDBNull(1) ? null : read.GetString(1)) == holder;
    }

    private static string Quoted(string name) => $"\"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
}
