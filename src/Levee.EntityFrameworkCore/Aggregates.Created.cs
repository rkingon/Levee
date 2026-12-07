using System.Runtime.ExceptionServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Levee.EntityFrameworkCore;

internal sealed partial class Aggregates
{
    public static void HoldConflicts(DbContext db, string operation, Func<Guid, bool> minted)
    {
        var unit = UnitOf(db);
        unit.Conflicts = operation;
        unit.Minted = minted;
    }

    /// <summary>
    /// What a save inserts, changes and deletes, as it begins writing: each row's deletion by its key as stored now, and the
    /// rest to be judged once the save has written them (<see cref="Settled"/>), when a key the store generates is known.
    /// </summary>
    private static void Created(Unit unit, IEnumerable<EntityEntry> entries) =>
        unit.Creating = [.. entries.Where(e => !e.Metadata.IsOwned() && e.Metadata.FindPrimaryKey() is not null && e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Select(e => (e, e.State, e.State == EntityState.Deleted ? RowOf(e, original: true) : default))];

    /// <summary>
    /// After a save that wrote: each row inserted keyed by an id the call made, and whether each inserted row carries a unique
    /// key that would refuse it again, judged again as a later save changes it, and dropped as one deletes it. Kept by type and
    /// key as stored, so a row the tracker lets go (ChangeTracker.Clear) still counts. A key counts only whole (no column null
    /// where nulls are distinct), unfiltered, and with no column holding a made id: a unique (Id, X) is new with every Id.
    /// </summary>
    private static void Settled(Unit unit)
    {
        if (unit.Creating is not { } creating || unit.Minted is not { } minted)
        {
            return;
        }
        unit.Creating = null;
        foreach (var (entry, state, deleted) in creating)
        {
            if (state == EntityState.Deleted)
            {
                unit.CreatedMinted.Remove(deleted);
                unit.CreatedNatural.Remove(deleted);
                continue;
            }
            var row = RowOf(entry, original: false);
            if (state == EntityState.Modified && !unit.CreatedNatural.ContainsKey(row))
            {
                continue;
            }
            object? Value(IProperty p) => Stored(p, entry.Property(p.Name).CurrentValue);
            bool Made(IProperty p) => Value(p) is Guid id && minted(id);
            if (state == EntityState.Added && entry.Metadata.FindPrimaryKey()!.Properties.Any(Made))
            {
                unit.CreatedMinted.Add(row);
            }
            // Its own key counts too (a caller's id for the root, the made ones for its children); a value the store makes is new each time.
            var unique = entry.Metadata.GetKeys().Select(k => (k.Properties, NullsDistinct: true))
                .Concat(entry.Metadata.GetIndexes().Where(i => i.IsUnique && i.GetFilter() is null)
                    .Select(i => (i.Properties, NullsDistinct: i.FindAnnotation("Npgsql:NullsDistinct")?.Value is not false)));
            unit.CreatedNatural[row] = unique.Any(k => k.Properties.All(p => !Made(p) && !StoreMade(p) && (Value(p) is not null || !k.NullsDistinct)));
        }
    }

    /// <summary>A column the store fills in as a row's inserted (an identity, a default, a computed value): never the caller's to repeat.</summary>
    private static bool StoreMade(IProperty property) =>
        property.ValueGenerated != ValueGenerated.Never && (property.GetDefaultValueSql() is not null || property.GetComputedColumnSql() is not null
            || property.FindAnnotation("Npgsql:ValueGenerationStrategy")?.Value is { } strategy && strategy.ToString() != "None");

    /// <summary>A row by its type and its key's values as stored, written as one JSON array, so no two keys read alike.</summary>
    private static (IEntityType Type, string Key) RowOf(EntityEntry entry, bool original) =>
        (entry.Metadata, System.Text.Json.JsonSerializer.Serialize(entry.Metadata.FindPrimaryKey()!.Properties
            .Select(p => Stored(p, original ? entry.Property(p.Name).OriginalValue : entry.Property(p.Name).CurrentValue)).ToArray()));

    /// <summary>
    /// As a <see cref="Idempotency.Conflicts"/> operation commits: a create it keyed by an id its own call made, with nothing it
    /// added unique on its own, would succeed again on a repeat, which its declaration says is refused.
    /// </summary>
    public static void HoldCreates(DbContext db)
    {
        var unit = UnitOf(db);
        if (unit.Conflicts is not { } operation || unit.CreatedMinted.Count == 0 || unit.CreatedNatural.Values.Any(natural => natural))
        {
            return;
        }
        var minted = unit.CreatedMinted.Select(r => r.Type.ClrType.Name).Distinct().Order(StringComparer.Ordinal).ToList();
        var refused = new RepeatedBugException(AggregateChecks.ConflictsRepeatable.Format(operation, string.Join(", ", minted)));
        unit.Failure ??= ExceptionDispatchInfo.Capture(refused);
        throw refused;
    }
}
