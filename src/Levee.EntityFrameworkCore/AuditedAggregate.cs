using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// An aggregate as the audit names it: its root's table as EF addresses it, which the database resolves to the relation it
/// is, so a rename of the class doesn't move it and a schema named or left to the search path is the same table; and its
/// key as stored, when that's one uuid or integer column. Those compare exactly as text. A root keyed otherwise is audited
/// unnamed, and its history isn't kept.
/// </summary>
internal readonly record struct AuditedAggregate(string Relation, string Id)
{
    // Postgres's names for them, however a mapping spells them (INTEGER, int, serial).
    private static readonly HashSet<string> KeyColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        "uuid", "smallint", "int2", "smallserial", "serial2", "integer", "int", "int4", "serial", "serial4", "bigint", "int8", "bigserial", "serial8",
    };

    public static AuditedAggregate? Of(EntityEntry root) =>
        Keyed(root.Metadata) is { } key ? Of(root.Metadata, key, root.Property(key.Name).CurrentValue) : null;

    /// <summary>The root's one key column, when it's a uuid or an integer: the roots whose history is kept.</summary>
    public static IProperty? Keyed(IEntityType root) => root.FindPrimaryKey()?.Properties is [var key] && KeyColumns.Contains(StoreType(key).Trim()) ? key : null;

    public static string StoreType(IProperty key) => key.GetRelationalTypeMapping().StoreType;

    /// <summary>A type's table as EF addresses it, which the database resolves to the relation it is.</summary>
    public static string RelationOf(IEntityType type)
    {
        static string Quote(string name) => $"\"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        var table = type.GetRootType();
        return table.GetSchema() is { } schema ? $"{Quote(schema)}.{Quote(table.GetTableName()!)}" : Quote(table.GetTableName()!);
    }

    public static AuditedAggregate Of(IEntityType root, IProperty key, object? value)
    {
        var stored = value is not null && key.GetTypeMapping().Converter is { } converter ? converter.ConvertToProvider(value) : value;
        return new(RelationOf(root), stored switch
        {
            Guid guid => guid.ToString("D"),
            not null => Convert.ToInt64(stored, System.Globalization.CultureInfo.InvariantCulture).ToString(System.Globalization.CultureInfo.InvariantCulture),
            null => throw new InvalidOperationException($"{root.ClrType.Name}'s key {key.Name} has no value."),
        });
    }

    /// <summary>
    /// The aggregates a write saved, each with its version before and after, and the child rows it wrote under it, in the
    /// order it wrote them.
    /// </summary>
    public static string Json(IEnumerable<AuditedAggregate> aggregates, IReadOnlyDictionary<AuditedAggregate, (uint? From, uint? To)>? versions,
        IReadOnlyList<AuditedPart> parts) =>
        new System.Text.Json.Nodes.JsonArray([.. aggregates.Select(a => new System.Text.Json.Nodes.JsonObject
        {
            ["relation"] = a.Relation,
            ["id"] = a.Id,
            ["version_from"] = versions?.TryGetValue(a, out var v) == true ? v.From : null,
            ["version_to"] = versions?.TryGetValue(a, out var w) == true ? w.To : null,
            ["parts"] = new System.Text.Json.Nodes.JsonArray([.. parts.Select((p, i) => (p, i)).Where(x => x.p.Root == a).Select(x => new System.Text.Json.Nodes.JsonObject
            {
                ["seq"] = x.i,
                ["relation"] = x.p.Relation,
                ["id"] = x.p.Id,
                ["change"] = x.p.Change,
                ["changes"] = System.Text.Json.Nodes.JsonNode.Parse(x.p.Changes),
            })]),
        })]).ToJsonString();
}

/// <summary>
/// A child row as the audit keeps it: under its root's aggregate, by its own table and key, what was done to it (added,
/// changed, removed), and each property that write set, from what to what, as stored; a secret or personal one by its marker.
/// </summary>
internal sealed record AuditedPart(AuditedAggregate Root, string Relation, string Id, string Change, string Changes);
