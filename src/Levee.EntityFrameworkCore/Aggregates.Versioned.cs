using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.ExceptionServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace Levee.EntityFrameworkCore;

internal sealed partial class Aggregates
{
    /// <summary>
    /// Names the root <paramref name="operation"/> is held to, before anything of its call reads: from here every read of
    /// that root, tracked or not, is seen as it's materialized, since the change tracker holds no untracked read. Nothing is
    /// refused yet: see <see cref="Expect(DbContext)"/>.
    /// </summary>
    public static void Name(DbContext db, IVersionedOperation operation)
    {
        var unit = UnitOf(db);
        var (root, problem) = VersionedRoots.Of(db, operation.GetType());
        if (problem is not null)
        {
            throw new InvalidOperationException(problem);
        }
        unit.Named = new Identity(root!, [VersionedRoots.RootId(operation)]);
        unit.Expected = operation.ExpectedVersion;
        foreach (var tracked in db.ChangeTracker.Entries())
        {
            Took(unit, tracked);
        }
        SawTaken(db, unit);
    }

    /// <summary>
    /// Holds the unit to the named root's caller's version from here, a fresh request's alone: seen at any other since it was
    /// named (an admission's read, a root it attached), or seen at one from now, fails the unit as stale, so nothing its
    /// handler would do (a vendor's call) runs on what its caller never saw.
    /// </summary>
    public static void Expect(DbContext db)
    {
        var unit = UnitOf(db);
        if (unit.Named is null && unit.Read is null)
        {
            throw new InvalidOperationException("A unit of work is held to a version only once it names the root (Aggregates.Name, Aggregates.NameRead).");
        }
        unit.Held = true;
        if (unit.Named is { } named)
        {
            SawTaken(db, unit);
            if (unit.ReadAt is { } at)
            {
                Stale(unit, named, at);
            }
        }
        if (unit.ReadSeenAt is { } seen)
        {
            StaleRead(unit, seen);
        }
    }

    /// <summary>
    /// Names the root <paramref name="operation"/> read (<see cref="IReadVersionedOperation{TId}"/>) and the version it read it at,
    /// apart from any root it edits. Only its materializations are seen: the commit's lock is what holds it.
    /// </summary>
    public static void NameRead(DbContext db, IOperation operation)
    {
        var unit = UnitOf(db);
        var (root, problem) = VersionedRoots.ReadOf(db, operation.GetType());
        if (problem is not null)
        {
            throw new InvalidOperationException(problem);
        }
        var (id, version, inputs) = ReadVersioned.Read(operation);
        unit.Read = new Identity(root!, [id]);
        unit.ReadVersion = version;
        unit.ReadInputs = inputs;
        unit.ReadBy = operation.GetType().Name;
    }

    /// <summary>
    /// Names the named root to its table's trigger: its table and key, and the version its caller saw, local to the transaction.
    /// Its key is rendered by Postgres from its own type, as the trigger renders the row's, so a key of any type reads alike.
    /// </summary>
    public static async Task HoldNamedAsync(DbContext db, CancellationToken ct)
    {
        var unit = UnitOf(db);
        if (unit.Named is not { } named)
        {
            return;
        }
        var key = named.Type.FindPrimaryKey()!.Properties[0];
        await using var command = Command(db, "select set_config('levee.aggregate', to_regclass(@relation)::oid::text || '/' || (jsonb_build_array(@k0) ->> 0), true), "
            + "set_config('levee.expected', @expected, true)", [(key, named.Key[0])]);
        command.Parameters.Add(new Npgsql.NpgsqlParameter("relation", AuditedAggregate.RelationOf(named.Type)));
        command.Parameters.Add(new Npgsql.NpgsqlParameter("expected", unit.Expected.ToString(CultureInfo.InvariantCulture)));
        await command.ExecuteScalarAsync(ct);
    }

    /// <summary>
    /// The fingerprint of <paramref name="root"/>'s inputs, in one statement with the root's version and the keys and versions of
    /// its child rows the inputs read: the root at another version than it was loaded at is stale; at the same, child rows other
    /// than the ones tracked under it were loaded in part.
    /// </summary>
    public static async Task<string> InputsOfAsync(DbContext db, EntityEntry root, string name, CancellationToken ct)
    {
        if (root.State == EntityState.Detached)
        {
            throw new RepeatedBugException(InputsChecks.Untracked.Format(root.Metadata.ClrType.Name));
        }
        var inputs = InputsNamed(db, root.Metadata, name);
        var sql = db.GetService<ISqlGenerationHelper>();
        var table = TableOf(root.Metadata);
        var key = root.Metadata.FindPrimaryKey()!.Properties[0];
        var rootKey = sql.DelimitIdentifier(key.GetColumnName(table)!);
        var parts = inputs.Parts.Select((p, i) =>
        {
            var own = TableOf(p.Part.Type);
            var (child, parent) = (sql.DelimitIdentifier(p.Part.Key.GetColumnName(own)!), sql.DelimitIdentifier(p.Part.Parent.Properties[0].GetColumnName(own)!));
            return $", (select coalesce(jsonb_agg(jsonb_build_array(p{i}.{child}::text, p{i}.xmin::text)), '[]'::jsonb)::text "
                + $"from {sql.DelimitIdentifier(own.Name, own.Schema)} p{i} where p{i}.{parent} = r.{rootKey})";
        });
        await using var command = Command(db,
            $"select r.xmin::text, {inputs.Digest(sql, "r")}{string.Concat(parts)} from {sql.DelimitIdentifier(table.Name, table.Schema)} r where r.{rootKey} = @k0",
            [(key, root.Property(key.Name).CurrentValue)]);
        string? version = null, digest = null;
        var stored = new List<HashSet<string>>();
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            if (await reader.ReadAsync(ct))
            {
                (version, digest) = (reader.GetString(0), reader.GetString(1));
                for (var i = 0; i < inputs.Parts.Count; i++)
                {
                    using var rows = System.Text.Json.JsonDocument.Parse(reader.GetString(2 + i));
                    stored.Add([.. rows.RootElement.EnumerateArray().Select(r => $"{r[0].GetString()}/{r[1].GetString()}")]);
                }
            }
        }
        if (version != ((uint)Token(root).OriginalValue!).ToString(CultureInfo.InvariantCulture))
        {
            throw new DbUpdateConcurrencyException($"{root.Metadata.ClrType.Name} changed since it was read, or isn't this scope's: its inputs weren't fingerprinted.");
        }
        var rootStored = Normal(key, Stored(key, root.Property(key.Name).CurrentValue));
        for (var i = 0; i < inputs.Parts.Count; i++)
        {
            var (part, _) = inputs.Parts[i];
            var parent = part.Parent.Properties[0];
            var tracked = db.ChangeTracker.Entries().Where(e => e.Metadata == part.Type && e.State != EntityState.Added
                    && Equals(Normal(key, Stored(parent, e.Property(parent.Name).OriginalValue)), rootStored))
                .Select(e => $"{Text(Stored(part.Key, e.Property(part.Key.Name).OriginalValue))}/{((uint)Token(e).OriginalValue!).ToString(CultureInfo.InvariantCulture)}")
                .ToHashSet();
            if (!tracked.SetEquals(stored[i]))
            {
                throw new RepeatedBugException(InputsChecks.PartsUnloaded.Format(root.Metadata.ClrType.Name, part.Navigation.Name, name));
            }
        }
        return inputs.Token(digest!);
    }

    /// <summary>
    /// Whether the root an operation read, locked for share, has the inputs it was fingerprinted with: read in a statement after
    /// the lock's, which a write of the root waits behind, so it's the row as it commits.
    /// </summary>
    private static async Task<bool> SameInputsAsync(DbContext db, Identity read, string token, CancellationToken ct)
    {
        var name = token.Contains(':', StringComparison.Ordinal) ? token[..token.IndexOf(':', StringComparison.Ordinal)] : token;
        var inputs = InputsNamed(db, read.Type, name);
        var sql = db.GetService<ISqlGenerationHelper>();
        var table = TableOf(read.Type);
        var key = read.Type.FindPrimaryKey()!.Properties[0];
        await using var command = Command(db,
            $"select {inputs.Digest(sql, "r")} from {sql.DelimitIdentifier(table.Name, table.Schema)} r where r.{sql.DelimitIdentifier(key.GetColumnName(table)!)} = @k0",
            [(key, read.Key[0])]);
        return await command.ExecuteScalarAsync(ct) is string digest && inputs.Token(digest) == token;
    }

    private static Inputs InputsNamed(DbContext db, IEntityType root, string name)
    {
        var (found, problem) = Inputs.Of(db.Model);
        if (problem is not null)
        {
            throw new RepeatedBugException(problem);
        }
        return found.FirstOrDefault(i => i.Root == root && i.Name == name)
            ?? throw new RepeatedBugException(InputsChecks.Unknown.Format(root.ClrType.Name, name,
                string.Join(", ", found.Where(i => i.Root == root).Select(i => i.Name)) is { Length: > 0 } names ? names : "none"));
    }

    /// <summary>A key as stored, as Postgres writes it as text.</summary>
    private static string Text(object? stored) => stored switch
    {
        Guid guid => guid.ToString("D"),
        _ => Convert.ToString(stored, CultureInfo.InvariantCulture)!,
    };

    private static void SawRead(Unit unit, uint version)
    {
        // Held to its inputs, a root seen at another version may hold the same: the commit compares them.
        if (version == unit.ReadVersion || unit.ReadInputs is not null)
        {
            return;
        }
        if (unit.Held)
        {
            StaleRead(unit, version);
        }
        unit.ReadSeenAt ??= version;
    }

    [DoesNotReturn]
    private static void StaleRead(Unit unit, uint version)
    {
        var stale = new StaleRootException(
            $"{unit.Read!.Type.ClrType.Name} was at version {version} when it was seen, not {unit.ReadVersion}, the one the operation read: it changed since.");
        unit.Failure ??= ExceptionDispatchInfo.Capture(stale);
        throw stale;
    }

    /// <summary>
    /// As the unit commits, after its last save and before its audit: the root the operation read, locked for share so no write
    /// of it commits before this unit does, still at the version read. Moved (this unit's own write of it included), gone, or
    /// not this scope's, the unit fails as stale, saying no more. Taken after the save's locks, so a writer of this root waiting
    /// on a root the save locked is a cycle the store refuses as contention. One this scope reads but may not write (shared,
    /// a parent's) can't be locked, since Postgres holds <c>for share</c> to the row's update policy: that's a bug, not stale.
    /// </summary>
    public static async Task HoldReadAsync(DbContext db, CancellationToken ct)
    {
        var unit = UnitOf(db);
        if (unit.Read is not { } read)
        {
            return;
        }
        try
        {
            var sql = db.GetService<ISqlGenerationHelper>();
            var table = TableOf(read.Type);
            var key = read.Type.FindPrimaryKey()!.Properties[0];
            var select = $"select xmin::text from {sql.DelimitIdentifier(table.Name, table.Schema)} where {sql.DelimitIdentifier(key.GetColumnName(table)!)} = @id";
            async Task<string?> VersionAsync(string query)
            {
                await using var command = Command(db, query, []);
                command.Parameters.Add(new Npgsql.NpgsqlParameter("id", Stored(key, read.Key[0])));
                return await command.ExecuteScalarAsync(ct) as string;
            }
            var held = await VersionAsync($"{select} for share");
            if (held is null && await VersionAsync(select) is not null)
            {
                throw new RepeatedBugException(AggregateChecks.ReadHoldUnwritable.Format(unit.ReadBy, read.Type.ClrType.Name, table.Name));
            }
            if (held != unit.ReadVersion.ToString(CultureInfo.InvariantCulture) && !(held is not null && unit.ReadInputs is { } inputs && await SameInputsAsync(db, read, inputs, ct)))
            {
                throw new DbUpdateConcurrencyException(
                    $"{read.Type.ClrType.Name} changed since the operation read it at version {unit.ReadVersion}, or isn't this scope's: what it wrote wasn't committed.");
            }
        }
        catch (Exception e)
        {
            unit.Failure ??= ExceptionDispatchInfo.Capture(e);
            throw;
        }
    }

    private static void Saw(Unit unit, uint version)
    {
        if (version == unit.Expected)
        {
            return;
        }
        if (unit.Held)
        {
            Stale(unit, unit.Named!, version);
        }
        unit.ReadAt ??= version;
    }

    // A root attached by hand is never materialized: the tracker's original version is what its code says it read, and once
    // the tracker lets it go without a word (ChangeTracker.Clear raises no event), the version it last held. One added has
    // no version yet, and is refused as a creation where it's saved.
    private static void SawTaken(DbContext db, Unit unit)
    {
        foreach (var (root, last) in unit.Taken.ToList())
        {
            var entry = db.Entry(root);
            if (entry.State == EntityState.Detached)
            {
                unit.Taken.Remove(root);
                if (last is { } was)
                {
                    Saw(unit, was);
                }
                continue;
            }
            var at = unit.Taken[root] = TrackedAt(entry);
            if (at is { } version)
            {
                Saw(unit, version);
            }
        }
    }

    [DoesNotReturn]
    private static void Stale(Unit unit, Identity named, uint version)
    {
        var stale = new StaleRootException(
            $"{named.Type.ClrType.Name} was at version {version} when it was seen, not {unit.Expected}, the one its caller saw: it changed since.");
        unit.Failure ??= ExceptionDispatchInfo.Capture(stale);
        throw stale;
    }

    /// <summary>
    /// Every row a query reads into an entity, with no tracking too (a tracked query that finds the root already tracked
    /// reads nothing new, and the tracker holds what it first read): the named root, and the one read, are seen as they're read.
    /// </summary>
    public object InitializedInstance(MaterializationInterceptionData materializationData, object entity)
    {
        if (!Units.TryGetValue(materializationData.Context, out var unit))
        {
            return entity;
        }
        SealedColumns.Bind(materializationData, entity, unit.Sealing);
        if (Is(unit.Named))
        {
            Saw(unit, materializationData.GetPropertyValue<uint>(VersionOf(unit.Named!.Type)));
        }
        if (Is(unit.Read))
        {
            SawRead(unit, materializationData.GetPropertyValue<uint>(VersionOf(unit.Read!.Type)));
        }
        return entity;

        bool Is(Identity? root)
        {
            if (root is null || materializationData.EntityType != root.Type)
            {
                return false;
            }
            var key = root.Type.FindPrimaryKey()!.Properties[0];
            return key.GetKeyValueComparer().Equals(materializationData.GetPropertyValue(key), root.Key[0]);
        }
    }

    /// <summary>
    /// Before a versioned operation's save: the root it names, if it changed it or a child row of it, held to its version in the write's own <c>WHERE</c>, so a stale edit is refused as stale
    /// before anything else the write would trip over. It creates no root, and changes no other.
    /// </summary>
    private static void HoldWrites(Unit unit, List<EntityEntry> changed)
    {
        if (changed.FirstOrDefault(e => e.State == EntityState.Added) is { } added)
        {
            throw Creates(added);
        }
        if (changed.FirstOrDefault(e => !unit.Named!.Same(Identity.Of(e))) is { } other)
        {
            throw Another(other);
        }
        if (changed is [var root])
        {
            Token(root).OriginalValue = unit.Expected;
        }
    }

    private static InvalidOperationException Creates(EntityEntry root) => new(
        $"The operation names the version its caller saw, but its change creates a {root.Metadata.ClrType.Name}, which has no version yet. "
        + "Fix: an IVersionedOperation changes the root it names; one that creates is an operation of its own.");

    private static InvalidOperationException Another(EntityEntry root) => new(
        $"The operation is held to the version of the root it names, but changes a {root.Metadata.ClrType.Name} besides it, which that version doesn't cover. "
        + "Fix: an IVersionedOperation changes the one root it names; what follows in another aggregate is an operation of its own, "
        + "enqueued as a job in this one.");
}
