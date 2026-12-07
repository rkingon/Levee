using System.Globalization;
using System.Runtime.ExceptionServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace Levee.EntityFrameworkCore;

internal sealed partial class Aggregates
{
    /// <summary>
    /// After EF wrote: each root whose children changed is written once by the save. The store says whether EF's own update
    /// already wrote it, by whether its row's physical version moved since it was locked; if not, its touch column is set to
    /// itself, and its new version carried back. Locked, it can't have moved by anyone else's write. A touch that writes no
    /// row where the row hasn't moved either (a trigger that drops the update) leaves the aggregate's version where it was,
    /// so it fails the save. One statement per root type.
    /// </summary>
    private static async Task TouchAsync(DbContext db, List<Locked> holding, CancellationToken ct)
    {
        var language = AggregateLanguage.Of(db.Model);
        var sql = db.GetService<ISqlGenerationHelper>();
        foreach (var group in holding.Where(h => h.Children && h.Root.State != EntityState.Detached).GroupBy(h => h.Root.Metadata))
        {
            var table = TableOf(group.Key);
            var key = group.Key.FindPrimaryKey()!.Properties[0];
            var (name, id, column) = (sql.DelimitIdentifier(table.Name, table.Schema), sql.DelimitIdentifier(key.GetColumnName(table)!),
                sql.DelimitIdentifier(language.TouchOf(group.Key)));
            await using var command = Command(db, $"""
                with touched as (
                  update {name} set {column} = {column}
                  where ({id}, ctid) in (select * from unnest(@ids, @ctids::text[]::tid[])) returning {id} as id, xmin::text as xmin)
                select r.{id}, t.xmin, r.ctid::text from {name} r left join touched t on t.id = r.{id} where r.{id} = any(@ids)
                """, []);
            command.Parameters.Add(new Npgsql.NpgsqlParameter("ids", Stored(key, group.Select(h => h.Root.Property(key.Name).CurrentValue))));
            command.Parameters.Add(new Npgsql.NpgsqlParameter("ctids", group.Select(h => h.Ctid).ToArray()));
            var rows = new Dictionary<object, (string? Version, string Ctid)>();
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                {
                    rows[Normal(key, reader.GetValue(0))] = (reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2));
                }
            }
            foreach (var (root, ctid, _) in group)
            {
                var (version, now) = rows[Normal(key, Stored(key, root.Property(key.Name).CurrentValue))];
                if (version is null && now == ctid)
                {
                    throw new RepeatedBugException(
                        $"{root.Metadata.ClrType.Name}'s row was written as its children changed, but no write of it took (a trigger on {table.Name} dropped "
                        + "the update, as suppress_redundant_updates_trigger does a write that changes no value), so its version didn't move and a "
                        + $"change to its {string.Join(", ", language.PartsOf(root.Metadata).Select(p => p.Navigation.Name))} could commit over another. "
                        + $"Fix: drop that trigger from {table.Name}, or have it pass on an update of {language.TouchOf(root.Metadata)}; an aggregate's "
                        + "version is its root's row, and every change to the aggregate writes it.");
                }
                if (version is not null)
                {
                    var token = Token(root);
                    token.OriginalValue = token.CurrentValue = uint.Parse(version, CultureInfo.InvariantCulture);
                    token.IsModified = false;
                }
            }
        }
    }

    /// <summary>
    /// What each child row the save added or changed is, as the store holds it after EF wrote, column by column as stored:
    /// one query per child type. A row that should be there and isn't fails the save.
    /// </summary>
    private static async Task ReadBackAsync(DbContext db, List<PartWrite> parts, CancellationToken ct)
    {
        foreach (var group in parts.Where(p => p.State != EntityState.Deleted).GroupBy(p => p.Part))
        {
            var part = group.Key;
            var rows = await StoredAsync(db, part, part.Key, Marking.Compare, group.Select(p => p.Entry.Property(part.Key.Name).CurrentValue),
                group.Select(p => (p.Entry.Property(part.Key.Name).CurrentValue, p.Read)), async: true, ct);
            foreach (var write in group)
            {
                (write.Id, write.After) = rows.TryGetValue(Normal(part.Key, Stored(part.Key, write.Entry.Property(part.Key.Name).CurrentValue)), out var row)
                    ? (row.Id, row.Columns)
                    : throw new RepeatedBugException(
                        $"A {part.Type.ClrType.Name} the save wrote isn't in {part.Type.GetTableName()} as it ends, so what it is can't be kept in "
                        + $"{part.Root.ClrType.Name}'s history. Fix: let the row stay as written (no trigger or rule removing it), and change it through the root.");
            }
        }
    }

    /// <summary>
    /// As the unit of work's save begins writing, after the context's own <c>SavingChanges</c> callbacks and every save
    /// interceptor before Levee's (one after is refused at start): what it writes from here is what it holds now, so the
    /// named root is judged and held, and the roots it writes are taken, at this one point: each root changed, and each
    /// root of a child row added, changed or deleted. Each root holding children is locked at its version before EF writes
    /// anything (<see cref="LockAsync"/>), so a stale aggregate is refused before any of its rows is touched. A save another
    /// interceptor suppressed writes nothing EF would tell, so it's refused.
    /// </summary>
    private static async Task WritesAsync(DbContext? db, bool suppressed, bool async, CancellationToken ct)
    {
        if (Admit(db) is not { } unit)
        {
            return;
        }
        try
        {
            if (suppressed)
            {
                throw new RepeatedBugException(
                    $"A save interceptor of {db!.GetType().Name}'s suppressed the unit of work's save, so what it wrote, if anything, isn't what the "
                    + "unit of work held, versioned and audited. Fix: leave the save to EF; what an interceptor would do instead is the handler's, "
                    + "before the save, or a job the operation enqueues.");
            }
            // Changes detected once, as EF's save would (not at all when the app turned that off, so what's written is what EF
            // writes), and the roots taken once: what's held is what's written, and the guard is armed before EF detects again.
            // A child taken out of its collection, or under a root deleted, is deleted now rather than as EF writes.
            var tracker = db!.ChangeTracker;
            var detects = tracker.AutoDetectChangesEnabled;
            if (detects)
            {
                tracker.DetectChanges();
            }
            tracker.CascadeChanges();
            SealedColumns.Seal(db, unit.Sealing);
            List<EntityEntry> changed;
            List<EntityEntry> parts;
            List<EntityEntry> children;
            HashSet<object> held = new(ReferenceEqualityComparer.Instance);
            List<PartWrite> saving = [];
            var language = AggregateLanguage.Of(db.Model);
            tracker.AutoDetectChangesEnabled = false;
            try
            {
                if (unit.Named is not null && unit.Held)
                {
                    SawTaken(db, unit);
                }
                var entries = tracker.Entries().ToList();
                var roots = entries.Where(e => IsRoot(e.Metadata)).ToList();
                var byKey = roots.Where(r => language.PartsOf(r.Metadata).Any())
                    .ToLookup(r => (r.Metadata, Key: r.Property(r.Metadata.FindPrimaryKey()!.Properties[0].Name).CurrentValue!), new RootKey());
                children = [.. entries.Where(e => language.PartOf(e.Metadata) is not null)];
                parts = [.. children.Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)];
                foreach (var child in parts)
                {
                    var part = language.PartOf(child.Metadata)!;
                    var root = RootOf(child, part, byKey);
                    if (root.State != EntityState.Added)
                    {
                        held.Add(root.Entity);
                    }
                    saving.Add(new PartWrite(child, part, root, child.State));
                }
                changed = [.. roots.Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted || held.Contains(e.Entity))];
                if (unit.Minted is not null)
                {
                    Created(unit, entries);
                }
            }
            finally
            {
                tracker.AutoDetectChangesEnabled = detects;
            }
            if (unit.Named is not null)
            {
                HoldWrites(unit, changed);
            }
            var locking = changed.Where(r => r.State != EntityState.Added && language.PartsOf(r.Metadata).Any()).ToList();
            await SavingAsync(db, locking, async, ct);
            unit.Holding = await LockAsync(db, unit, locking, held, children, saving, async, ct);
            unit.Writing = changed.Select(r => new Seen(r, Identity.Of(r), r.State, (uint)Token(r).OriginalValue!, held.Contains(r.Entity)))
                .ToDictionary(w => w.Entry.Entity, ReferenceEqualityComparer.Instance);
            unit.WritingParts = parts.ToDictionary(p => p.Entity, p => p.State, ReferenceEqualityComparer.Instance);
            unit.Saving = saving;
        }
        catch (Exception e)
        {
            unit.Failure ??= ExceptionDispatchInfo.Capture(e);
            throw;
        }
    }

    /// <summary>
    /// Tells a child table's trigger which roots this save writes itself, locked and touched once (<see cref="TouchAsync"/>),
    /// so a child's write under one doesn't write it again (where EF's own write of the root would then find its version moved).
    /// Cleared as the save ends (<see cref="SavedMarkAsync"/>); a save that fails fails the unit, and its transaction with it.
    /// </summary>
    private static async Task SavingAsync(DbContext db, List<EntityEntry> roots, bool async, CancellationToken ct)
    {
        if (roots.Count == 0)
        {
            return;
        }
        var held = roots.Select(r => (Relation: AuditedAggregate.RelationOf(r.Metadata), Key: Text(Stored(r.Metadata.FindPrimaryKey()!.Properties[0],
            r.Property(r.Metadata.FindPrimaryKey()!.Properties[0].Name).CurrentValue)))).ToList();
        await using var command = Command(db,
            "select set_config('levee.saving', ',' || string_agg(to_regclass(r)::oid::text || '/' || k, ',') || ',', true) from unnest(@relations, @keys) u(r, k)", []);
        command.Parameters.Add(new Npgsql.NpgsqlParameter("relations", held.Select(h => h.Relation).ToArray()));
        command.Parameters.Add(new Npgsql.NpgsqlParameter("keys", held.Select(h => h.Key).ToArray()));
        _ = async ? await command.ExecuteScalarAsync(ct) : command.ExecuteScalar();
    }

    /// <summary>The roots the save wrote itself are written: a child's write under one from here moves its version again.</summary>
    private static async Task SavedMarkAsync(DbContext db, List<Locked> holding, CancellationToken ct)
    {
        if (holding.Count == 0)
        {
            return;
        }
        await using var command = Command(db, "select set_config('levee.saving', '', true)", []);
        await command.ExecuteScalarAsync(ct);
    }

    /// <summary>A root's type and key, its key compared as EF compares it.</summary>
    private sealed class RootKey : IEqualityComparer<(IEntityType Type, object Key)>
    {
        private static ValueComparer Comparer(IEntityType type) => type.FindPrimaryKey()!.Properties[0].GetKeyValueComparer();

        public bool Equals((IEntityType Type, object Key) x, (IEntityType Type, object Key) y) => x.Type == y.Type && Comparer(x.Type).Equals(x.Key, y.Key);

        public int GetHashCode((IEntityType Type, object Key) obj) => HashCode.Combine(obj.Type, Comparer(obj.Type).GetHashCode(obj.Key));
    }

    /// <summary>
    /// The root a changed child row belongs to, which must be tracked, so it's written with its version: a child changed
    /// apart from its root is refused, and so is one moved to another root, before anything is written.
    /// </summary>
    private static EntityEntry RootOf(EntityEntry child, Part part, ILookup<(IEntityType, object), EntityEntry> roots)
    {
        var parent = child.Property(part.Parent.Properties[0].Name);
        var key = child.State == EntityState.Deleted ? parent.OriginalValue : parent.CurrentValue;
        if (child.State == EntityState.Modified && !part.Parent.PrincipalKey.Properties[0].GetKeyValueComparer().Equals(parent.OriginalValue, key))
        {
            var (name, root) = (part.Type.ClrType.Name, part.Root.ClrType.Name);
            throw new RepeatedBugException(
                $"A {name} was moved from one {root} to another (its key to {root} changed), but a child row belongs to the root it was made under: "
                + $"each {root}'s version covers its own {part.Navigation.Name}, and a row that changes hands is a change of two aggregates no one rule "
                + $"holds. Fix: remove it from the {root} it's in (which deletes it) and add a new {name} to the other, each through the root's own "
                + "method; what the two have in common is a value copied into the new one.");
        }
        return (key is null ? null : roots[(part.Root, key)].FirstOrDefault())
            ?? throw new RepeatedBugException(
                $"A {part.Type.ClrType.Name} was {child.State switch { EntityState.Added => "added", EntityState.Deleted => "removed", _ => "changed" }} "
                    + $"apart from its {part.Root.ClrType.Name}, which the unit of work doesn't hold, so no version covers the change. Fix: load the "
                    + $"{part.Root.ClrType.Name} through its repository (its {part.Navigation.Name} load with it) and change the {part.Type.ClrType.Name} "
                    + "through the root's own method.");
    }

    /// <summary>
    /// Before EF writes: each root holding children the save writes, root type by root type in the order of their tables, and
    /// within one by key as Postgres orders it, so two saves over the same aggregates never wait on each other in turn; across
    /// a transaction's saves, roots an earlier one took stay taken, and a wait the store finds circular is answered as
    /// contention, to be tried again. Each must be at the version it was read at (or the one a versioned operation names), or
    /// it's stale and the save writes nothing. The lock reads each row's physical version, which says after EF writes whether
    /// EF wrote it (<see cref="TouchAsync"/>). Then its children, as the store holds them under that lock, are checked against
    /// the ones tracked under it. One statement per root type.
    /// </summary>
    private static async Task<List<Locked>> LockAsync(DbContext db, Unit unit, List<EntityEntry> roots, HashSet<object> held, List<EntityEntry> children,
        List<PartWrite> saving, bool async, CancellationToken ct)
    {
        var sql = db.GetService<ISqlGenerationHelper>();
        var locked = new List<Locked>();
        foreach (var group in roots.GroupBy(r => r.Metadata).OrderBy(g => TableOf(g.Key).Schema, StringComparer.Ordinal).ThenBy(g => TableOf(g.Key).Name, StringComparer.Ordinal))
        {
            var table = TableOf(group.Key);
            var key = group.Key.FindPrimaryKey()!.Properties[0];
            var id = sql.DelimitIdentifier(key.GetColumnName(table)!);
            await using var command = Command(db,
                $"select {id}, xmin::text, ctid::text from {sql.DelimitIdentifier(table.Name, table.Schema)} where {id} = any(@ids) order by {id} for update", []);
            command.Parameters.Add(new Npgsql.NpgsqlParameter("ids", Stored(key, group.Select(r => r.Property(key.Name).CurrentValue))));
            var rows = new Dictionary<object, (string Version, string Ctid)>();
            await using (var reader = async ? await command.ExecuteReaderAsync(ct) : command.ExecuteReader())
            {
                while (async ? await reader.ReadAsync(ct) : reader.Read())
                {
                    rows[Normal(key, reader.GetValue(0))] = (reader.GetString(1), reader.GetString(2));
                }
            }
            foreach (var root in group)
            {
                var read = ((uint)Token(root).OriginalValue!).ToString(CultureInfo.InvariantCulture);
                if (!rows.TryGetValue(Normal(key, Stored(key, root.Property(key.Name).CurrentValue)), out var row) || row.Version != read)
                {
                    throw new DbUpdateConcurrencyException(
                        $"{root.Metadata.ClrType.Name} changed since it was read, or isn't this scope's: its aggregate's change wasn't written.");
                }
                locked.Add(new Locked(root, row.Ctid, held.Contains(root.Entity)));
            }
        }
        await WholeAsync(db, unit, roots, children, saving, async, ct);
        return locked;
    }

    /// <summary>
    /// The children of each locked root as the store holds them, against the ones the context tracks under it, by each one's
    /// key and version (<c>xmin</c>, a child's concurrency token as a root's is). A child tracked other than as a query read it
    /// (attached, given a state by hand), or one the store holds that isn't tracked (a filtered or partial include), is a bug
    /// in how the aggregate was loaded, answered as one, since a fresh call would load it the same way. One tracked that the
    /// store doesn't hold, or one at another version, means the aggregate changed since this operation read it: stale, which
    /// a fresh call reads whole. Each child the save changes or removes is
    /// read in the same statement, column by column as stored: what the audit says it was. One statement per child type.
    /// </summary>
    private static async Task WholeAsync(DbContext db, Unit unit, List<EntityEntry> roots, List<EntityEntry> children, List<PartWrite> saving,
        bool async, CancellationToken ct)
    {
        var language = AggregateLanguage.Of(db.Model);
        foreach (var group in roots.GroupBy(r => r.Metadata))
        {
            var rootKey = group.Key.FindPrimaryKey()!.Properties[0];
            var ids = group.Select(r => Normal(rootKey, Stored(rootKey, r.Property(rootKey.Name).CurrentValue))).ToHashSet();
            foreach (var part in language.PartsOf(group.Key))
            {
                var (key, parent) = (part.Key, part.Parent.Properties[0]);
                var changing = saving.Where(w => w.Part == part && w.State != EntityState.Added).ToList();
                var stored = await StoredAsync(db, part, parent, Marking.Capture, group.Select(r => r.Property(rootKey.Name).CurrentValue),
                    changing.Select(w => (w.Entry.Property(key.Name).OriginalValue, w.Read)), async, ct);
                var tracked = new Dictionary<object, (EntityEntry Child, object Under)>();
                foreach (var child in children.Where(c => c.Metadata == part.Type && c.State != EntityState.Added))
                {
                    var under = Normal(rootKey, Stored(parent, child.Property(parent.Name).OriginalValue));
                    if (!ids.Contains(under))
                    {
                        continue;
                    }
                    if (!unit.Loaded.Contains(child.Entity))
                    {
                        throw Unloaded(group.Key, part, "a child read apart and attached, or given a state by hand");
                    }
                    tracked[Normal(key, Stored(key, child.Property(key.Name).OriginalValue))] = (child, under);
                }
                // Each root missing rows is judged on its own: another root of the save read otherwise says nothing about this one.
                var missing = stored.Where(r => !tracked.ContainsKey(r.Key)).GroupBy(r => Normal(rootKey, r.Value.By)).ToDictionary(g => g.Key, g => g.Count());
                var extra = tracked.Count(t => !stored.ContainsKey(t.Key));
                // A row the table holds that the context never loaded: how this operation loaded the aggregate, if what it holds
                // of the children was read at the root's version it's held to (a concurrent insert through a unit of work moves
                // that version, and fails at the lock first); otherwise they were read at another version (the root reloaded
                // since, the children read before it), and the aggregate changed under them.
                if (missing.Count > 0)
                {
                    object Id(EntityEntry root) => Normal(rootKey, Stored(rootKey, root.Property(rootKey.Name).CurrentValue));
                    if (group.Where(r => missing.ContainsKey(Id(r))).Any(r => !Current(unit, r, tracked.Values.Where(t => Equals(t.Under, Id(r))).Select(t => t.Child))))
                    {
                        throw new DbUpdateConcurrencyException(
                            $"{group.Key.ClrType.Name}'s {part.Navigation.Name} in the table aren't the ones this operation read, and what it holds of them "
                            + $"was read at another version of the {group.Key.ClrType.Name} than the one it's held to: they changed since it read them.");
                    }
                    throw Unloaded(group.Key, part, $"{missing.Values.Sum()} of its rows not loaded");
                }
                // One it holds that the table doesn't was removed since it read it: the aggregate changed under the operation, and a
                // fresh call reads it whole.
                if (extra > 0)
                {
                    throw new DbUpdateConcurrencyException(
                        $"{extra} of the {part.Navigation.Name} this operation holds of {group.Key.ClrType.Name} are no longer in the table: another write "
                        + "removed them since it read them.");
                }
                foreach (var (id, (child, _)) in tracked)
                {
                    if (stored[id].Version != ((uint)Token(child).OriginalValue!).ToString(CultureInfo.InvariantCulture))
                    {
                        throw new DbUpdateConcurrencyException(
                            $"A {part.Type.ClrType.Name} of {group.Key.ClrType.Name}'s {part.Navigation.Name} isn't at the version this operation read it at: "
                            + "another operation changed it first.");
                    }
                }
                foreach (var write in changing)
                {
                    (write.Id, write.Before) = stored[Normal(key, Stored(key, write.Entry.Property(key.Name).OriginalValue))] is var row ? (row.Id, row.Columns) : default;
                }
            }
        }
    }
}
