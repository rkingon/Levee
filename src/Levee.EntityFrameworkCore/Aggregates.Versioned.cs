using System.Runtime.ExceptionServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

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
        if (unit.Named is not { } named)
        {
            throw new InvalidOperationException("A unit of work is held to a version only once it names the root (Aggregates.Name).");
        }
        unit.Held = true;
        SawTaken(db, unit);
        if (unit.ReadAt is { } read)
        {
            Stale(unit, named, read);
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

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void Stale(Unit unit, Identity named, uint version)
    {
        var stale = new StaleRootException(
            $"{named.Type.ClrType.Name} was at version {version} when it was seen, not {unit.Expected}, the one its caller saw: it changed since.");
        unit.Failure ??= ExceptionDispatchInfo.Capture(stale);
        throw stale;
    }

    /// <summary>
    /// Every row a query reads into an entity, with no tracking too (a tracked query that finds the root already tracked
    /// reads nothing new, and the tracker holds what it first read): the named root is seen as it's read.
    /// </summary>
    public object InitializedInstance(MaterializationInterceptionData materializationData, object entity)
    {
        if (!Units.TryGetValue(materializationData.Context, out var unit) || unit.Named is not { } named || materializationData.EntityType != named.Type)
        {
            return entity;
        }
        var key = named.Type.FindPrimaryKey()!.Properties[0];
        if (!key.GetKeyValueComparer().Equals(materializationData.GetPropertyValue(key), named.Key[0]))
        {
            return entity;
        }
        Saw(unit, materializationData.GetPropertyValue<uint>(VersionOf(named.Type)));
        return entity;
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
