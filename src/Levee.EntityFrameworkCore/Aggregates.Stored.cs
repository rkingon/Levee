using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace Levee.EntityFrameworkCore;

internal sealed partial class Aggregates
{
    /// <summary>
    /// A child row a save writes: under which root, and what it does to it. What it was is the store's row, read under the
    /// root's lock before EF writes; what it is, the store's row read back after. Nothing of either is taken from the tracker.
    /// </summary>
    private sealed record PartWrite(EntityEntry Entry, Part Part, EntityEntry Root, EntityState State)
    {
        /// <summary>
        /// The columns the record keeps: every one of a row added or removed; of one changed, those EF writes and those the
        /// store makes as it's written (a generated column).
        /// </summary>
        public IReadOnlyList<Column> Recorded { get; } = State == EntityState.Modified
            ? [.. Column.Of(Part.Type).Where(c => c.Property.ValueGenerated.HasFlag(ValueGenerated.OnUpdate)
                || (c.Entry(Entry).IsModified && c.Property.GetAfterSaveBehavior() == PropertySaveBehavior.Save))]
            : Column.Of(Part.Type);

        /// <summary>
        /// The columns read from the store for it: of a row changed, every recorded one, a marked one only as whether the store
        /// says it changed (<see cref="Marking"/>); of one added or removed, the unmarked ones, a marked one's marker being all it
        /// keeps.
        /// </summary>
        public IReadOnlyList<Column> Read => State == EntityState.Modified ? Recorded : [.. Recorded.Where(c => !c.Marked)];

        /// <summary>
        /// The row's columns as Postgres renders them (<c>to_jsonb</c>), before EF wrote (a row changed or removed) and after (one
        /// added or changed): what the table holds, whatever .NET would read it as.
        /// </summary>
        public IReadOnlyDictionary<Column, string?>? Before { get; set; }

        public IReadOnlyDictionary<Column, string?>? After { get; set; }

        /// <summary>The child's key as the table holds it, rendered as its columns are.</summary>
        public string? Id { get; set; }
    }

    /// <summary>A column as the audit keeps it: as Postgres rendered it, or its marker when it, or a complex value it's part of, is a secret or personal.</summary>
    private static System.Text.Json.Nodes.JsonNode? Kept(Column column, string? rendered) =>
        column.Marker is { } marker ? marker : rendered is null ? null : System.Text.Json.Nodes.JsonNode.Parse(rendered);

    private static AuditedPart? Audited(PartWrite write)
    {
        if (AuditedAggregate.Of(write.Root) is not { } root)
        {
            return null;
        }
        var changes = new System.Text.Json.Nodes.JsonObject();
        foreach (var column in write.Recorded)
        {
            var (before, after) = (write.Before?.GetValueOrDefault(column), write.After?.GetValueOrDefault(column));
            // Changed as the table says: jsonb's rendering is canonical, so the same value reads the same (a map in any key order);
            // a marked column as the store compared it, its value never read.
            if (write.State == EntityState.Modified && (column.Marked ? after != MarkedChanged : string.Equals(before, after, StringComparison.Ordinal)))
            {
                continue;
            }
            var change = new System.Text.Json.Nodes.JsonObject();
            if (write.State != EntityState.Added)
            {
                change["from"] = Kept(column, before);
            }
            if (write.State != EntityState.Deleted)
            {
                change["to"] = Kept(column, after);
            }
            changes[column.Path] = change;
        }
        if (write.State == EntityState.Modified && changes.Count == 0)
        {
            return null;
        }
        var id = System.Text.Json.Nodes.JsonNode.Parse(write.Id!)!;
        return new(root, AuditedAggregate.RelationOf(write.Part.Type), id.GetValueKind() == System.Text.Json.JsonValueKind.String ? id.GetValue<string>() : id.ToJsonString(),
            write.State switch { EntityState.Added => "added", EntityState.Deleted => "removed", _ => "changed" }, changes.ToJsonString());
    }

    /// <summary>
    /// How a marked column of a changed child is told changed without its value, or anything made of it, leaving the
    /// database: under the root's lock its rendering is kept in a setting local to the transaction (<see cref="Capture"/>);
    /// after EF writes, the store compares the row's rendering with it and answers only whether they differ, clearing it
    /// (<see cref="Compare"/>). A digest would leave it: a four-digit PIN has ten thousand, and one links equal values.
    /// </summary>
    private enum Marking
    {
        Capture,
        Compare,
    }

    private const string MarkedChanged = "changed";

    private const string MarkedSame = "same";

    /// <summary>Each value the audit's own queries read, as text: for a test that a marked value, or a digest of one, isn't one.</summary>
    internal static readonly AsyncLocal<Action<string?>?> AuditRead = new();

    /// <summary>
    /// A child type's rows where <paramref name="by"/> (its key, or its key to the root) is one of <paramref name="values"/>:
    /// each one's key and version, and for each row named in <paramref name="read"/>, the columns named with it, each as
    /// Postgres renders it in JSON (<c>to_jsonb</c>: an enum's label, an interval's own fields, an array's nulls, a map's
    /// pairs; a <c>json</c> column's text as it's kept, which <c>jsonb</c> would rewrite), keyed by the child's key as stored.
    /// A marked column's value, or anything made of it, is never selected: see <see cref="Marking"/>.
    /// </summary>
    private static async Task<Dictionary<object, (string Version, string Id, object By, IReadOnlyDictionary<Column, string?> Columns)>> StoredAsync(DbContext db,
        Part part, IProperty by, Marking marking, IEnumerable<object?> values, IEnumerable<(object? Key, IReadOnlyList<Column> Columns)> read, bool async,
        CancellationToken ct)
    {
        var sql = db.GetService<ISqlGenerationHelper>();
        var table = TableOf(part.Type);
        var key = sql.DelimitIdentifier(part.Key.GetColumnName(table)!);
        var wanted = new Dictionary<Column, List<object?>>();
        foreach (var (row, columns) in read)
        {
            foreach (var column in columns)
            {
                (wanted.TryGetValue(column, out var keys) ? keys : wanted[column] = []).Add(row);
            }
        }
        var selected = wanted.Keys.ToList();
        string Render(Column column)
        {
            var name = sql.DelimitIdentifier(column.Property.GetColumnName(table)!);
            var rendered = string.Equals(column.Property.GetColumnType(), "json", StringComparison.OrdinalIgnoreCase) ? $"to_jsonb({name}::text)::text" : $"to_jsonb({name})::text";
            if (!column.Marked)
            {
                return rendered;
            }
            // Its rendering, a null told apart from any text, kept in a setting of the transaction's own named for its row and column.
            var (value, slot) = ($"coalesce('v' || {rendered}, 'n')", $"'levee.marked_' || md5(@mark{selected.IndexOf(column)} || to_jsonb({key})::text)");
            return marking == Marking.Capture
                ? $"case when set_config({slot}, {value}, true) is null then '' end"
                : $"case when {value} is distinct from current_setting({slot}, true) "
                    + $"then case when set_config({slot}, '', true) is not null then '{MarkedChanged}' end "
                    + $"else case when set_config({slot}, '', true) is not null then '{MarkedSame}' end end";
        }
        await using var command = Command(db,
            $"select {key}, xmin::text, to_jsonb({key})::text, {sql.DelimitIdentifier(by.GetColumnName(table)!)}{string.Concat(selected.Select((c, i) => $", case when {key} = any(@read{i}) then {Render(c)} end"))} "
            + $"from {sql.DelimitIdentifier(table.Name, table.Schema)} where {sql.DelimitIdentifier(by.GetColumnName(table)!)} = any(@values)", []);
        command.Parameters.Add(new Npgsql.NpgsqlParameter("values", Stored(by, values)));
        var reads = new List<HashSet<object>>();
        for (var i = 0; i < selected.Count; i++)
        {
            if (selected[i].Marked)
            {
                command.Parameters.Add(new Npgsql.NpgsqlParameter($"mark{i}", $"{table.Schema}.{table.Name}:{selected[i].Path}:"));
            }
            command.Parameters.Add(new Npgsql.NpgsqlParameter($"read{i}", Stored(part.Key, wanted[selected[i]])));
            reads.Add(wanted[selected[i]].Select(k => Normal(part.Key, Stored(part.Key, k))).ToHashSet());
        }
        var rows = new Dictionary<object, (string, string, object, IReadOnlyDictionary<Column, string?>)>();
        await using var reader = async ? await command.ExecuteReaderAsync(ct) : command.ExecuteReader();
        while (async ? await reader.ReadAsync(ct) : reader.Read())
        {
            var id = Normal(part.Key, reader.GetValue(0));
            if (AuditRead.Value is { } heard)
            {
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    heard(reader.IsDBNull(i) ? null : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture));
                }
            }
            var row = new Dictionary<Column, string?>();
            for (var i = 0; i < selected.Count; i++)
            {
                if (reads[i].Contains(id))
                {
                    row[selected[i]] = reader.IsDBNull(i + 4) ? null : reader.GetString(i + 4);
                }
            }
            rows[id] = (reader.GetString(1), reader.GetString(2), Normal(by, reader.GetValue(3)), row);
        }
        return rows;
    }

    /// <summary>Values of a key-like column as the store holds them: an array of what it's stored as (a Guid, a number, text).</summary>
    private static Array Stored(IProperty property, IEnumerable<object?> values)
    {
        var converter = property.GetTypeMapping().Converter;
        var stored = values.Select(v => v is not null && converter is not null ? converter.ConvertToProvider(v) : v).ToList();
        var array = Array.CreateInstance(converter?.ProviderClrType ?? Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType, stored.Count);
        for (var i = 0; i < stored.Count; i++)
        {
            array.SetValue(stored[i], i);
        }
        return array;
    }

    private static object? Stored(IProperty property, object? value) =>
        value is not null && property.GetTypeMapping().Converter is { } converter ? converter.ConvertToProvider(value) : value;

    /// <summary>A stored key as one value compares with another: its stored type's, whatever width the column reads back at.</summary>
    private static object Normal(IProperty key, object? stored) =>
        (key.GetTypeMapping().Converter?.ProviderClrType ?? Nullable.GetUnderlyingType(key.ClrType) ?? key.ClrType) is var type && stored is IConvertible && type != typeof(string)
            ? Convert.ChangeType(stored, type, CultureInfo.InvariantCulture)
            : stored!;

    private static RepeatedBugException Unloaded(IEntityType root, Part part, string how)
    {
        var (name, child) = (root.ClrType.Name, part.Type.ClrType.Name);
        return new RepeatedBugException(
            $"{name}'s {part.Navigation.Name} weren't loaded whole ({how}), so what changed {name} wasn't decided over its own {part.Navigation.Name}, "
            + $"and what its history would say each {child} was isn't the store's. Fix: load the aggregate through its repository with its children as "
            + $"Levee includes them (db.Set<{name}>().SingleAsync(x => x.Id == id, ct); no filtered or partial Include, no IgnoreAutoIncludes, no "
            + $"{child} loaded, attached or given a state on its own), and change them through the root's own methods.");
    }

    private static DbCommand Command(DbContext db, string text, IEnumerable<(IProperty Key, object? Value)> keys)
    {
        var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction()
            ?? throw new InvalidOperationException("An aggregate is written only inside an operation's unit of work.");
        command.CommandText = text;
        var i = 0;
        foreach (var (key, value) in keys)
        {
            command.Parameters.Add(((RelationalTypeMapping)key.GetTypeMapping()).CreateParameter(command, $"k{i++}", value));
        }
        return command;
    }
}
