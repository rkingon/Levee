using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;

namespace Levee.EntityFrameworkCore;

public static class LeveeConventionsExtensions
{
    /// <summary>
    /// Levee's conventions for the app's context, from its <c>ConfigureConventions</c>: every aggregate root's version is
    /// Postgres's <c>xmin</c>, a concurrency token, so two operations changing one aggregate at once can't both commit. A
    /// root that declares <c>uint Version { get; private set; }</c> reads it there; otherwise it's a shadow property. In the
    /// context itself, so every model of it (the host's, a Tool's, a migration's) is the same.
    /// </summary>
    public static ModelConfigurationBuilder AddLeveeConventions(this ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.Conventions.Add(_ => new AggregateVersionConvention());
        return configurationBuilder;
    }
}

/// <summary>
/// Maps each root's version onto <c>xmin</c>, a system column migrations leave alone, beside any token of the app's own. At an
/// attribute's precedence, so a naming convention (snake_case), whichever runs last, can't move it; a rename the app writes
/// itself still can, and is refused at start naming the column.
/// </summary>
internal sealed class AggregateVersionConvention : IModelFinalizingConvention
{
    public void ProcessModelFinalizing(IConventionModelBuilder modelBuilder, IConventionContext<IConventionModelBuilder> context)
    {
        foreach (var root in modelBuilder.Metadata.GetEntityTypes().Where(e => Aggregates.IsRoot(e) && e.BaseType is null).ToList())
        {
            if (root.GetProperties().Any(p => Aggregates.IsVersion(p, p.GetColumnName())))
            {
                continue;
            }
            var declared = root.ClrType.GetProperty(Aggregates.VersionName);
            var version = declared?.PropertyType == typeof(uint)
                ? root.Builder.Property(declared)
                : root.Builder.Property(typeof(uint), "xmin");
            version?.HasColumnName("xmin", fromDataAnnotation: true);
            version?.HasColumnType("xid", fromDataAnnotation: true);
            version?.IsConcurrencyToken(true, fromDataAnnotation: true);
            version?.ValueGenerated(ValueGenerated.OnAddOrUpdate, fromDataAnnotation: true);
        }
    }
}

/// <summary>
/// The shape an aggregate is mapped in: its root, a class of its own on one table with Postgres's <c>xmin</c> its version,
/// and every part of it a complex type on the root's own entry (<c>ComplexProperty</c>, <c>ComplexCollection(...).ToJson()</c>).
/// A change anywhere in the aggregate is then a change of the root's entry and a write of its one row, which EF holds to its
/// version like any other. Inside an aggregate only the root has an identity the outside sees: a part that needs one holds
/// it as a value (a line's id). An entity of its own is an aggregate of its own, referenced by its id: a key with no navigation,
/// restricted, which still has a save insert what it refers to first. Anything else is
/// refused where the model is first used, with its fix.
/// </summary>
internal static class AggregateLanguage
{
    private static readonly ConditionalWeakTable<IModel, StrongBox<string?>> Problems = [];

    /// <summary>What in the model's aggregates one row's version can't cover, with the fix; null when it covers them all.</summary>
    public static string? Problem(IModel model) => Problems.GetValue(model, m => new(Find(m))).Value;

    private static string? Find(IModel model) =>
        model.GetEntityTypes().Where(Aggregates.IsRoot).OrderBy(e => e.Name, StringComparer.Ordinal)
            .Select(root => Unsupported(root) ?? Navigates(root) ?? Reaching(root)).FirstOrDefault(p => p is not null);

    private static string? Unsupported(IEntityType root)
    {
        var name = root.ClrType.Name;
        if (root.BaseType is not null || root.GetDerivedTypes().Any())
        {
            return $"{name} is an aggregate root in an inheritance hierarchy, whose rows span tables or types one version doesn't cover. "
                + "Fix: a root is a class of its own, mapped to one table; a variation of it is a value of the root (a kind, a complex type), "
                + "or an aggregate of its own.";
        }
        if (root.GetTableName() is null || root.GetMappingFragments().Any())
        {
            return $"{name} is an aggregate root mapped to no table, or split across several, where its version is one row's. "
                + "Fix: map the root to one table of its own; what it holds is a complex type on its row.";
        }
        var table = Aggregates.TableOf(root);
        if (root.GetProperties().Any(p => Aggregates.IsVersion(p, p.GetColumnName(table))))
        {
            return null;
        }
        // AddLeveeConventions makes its version (Version, or the shadow xmin) a token even where it can't name its column; a token
        // of the app's own by another name isn't one moved.
        if (root.GetProperties().FirstOrDefault(p => p.IsConcurrencyToken && p.ClrType == typeof(uint) && p.Name is Aggregates.VersionName or "xmin"
                && !string.Equals(p.GetColumnName(table), "xmin", StringComparison.Ordinal)) is { } moved)
        {
            var property = moved.IsShadowProperty() ? $"Property<uint>(\"{moved.Name}\")" : $"Property(x => x.{moved.Name})";
            return $"{name}'s version, {moved.Name}, is mapped to the column \"{moved.GetColumnName(table)}\", not xmin, Postgres's own row version, "
                + "so no write moves it and two operations changing it at once would both commit. Fix: leave the version on xmin, where "
                + $"configurationBuilder.AddLeveeConventions() maps it: skip {moved.Name} in a naming pass, or map it {property}.HasColumnName(\"xmin\").";
        }
        return $"{name} is an aggregate root without a version, so two operations changing it at once would both commit and one change "
                + "would be lost. Fix: in the context, override ConfigureConventions(ModelConfigurationBuilder configurationBuilder) and call "
                + "configurationBuilder.AddLeveeConventions(), which maps every root's version to xmin (declare uint Version { get; private set; } "
                + "on the root to read it); a token of the app's own, or a version mapped to another column, isn't one.";
    }

    /// <summary>A root that navigates to an entity (another, or an owned one of its own): a change there isn't one of the root's entry.</summary>
    private static string? Navigates(IEntityType root) =>
        root.GetNavigations().Cast<INavigationBase>().Concat(root.GetSkipNavigations()).FirstOrDefault() is { } navigation
            ? $"{root.ClrType.Name}.{navigation.Name} navigates to {navigation.TargetEntityType.ClrType.Name}, an entity, from an aggregate root: a change "
                + $"there isn't a change of {root.ClrType.Name}, so its version doesn't cover it. Fix: hold it as a value on the root's row "
                + "(ComplexCollection(...).ToJson() for a collection, ComplexProperty for one; a part that needs an identity holds it as a value), "
                + "or make it an aggregate of its own, referenced by its id: a key with no navigation, "
                + $"HasOne<{navigation.TargetEntityType.ClrType.Name}>().WithMany().HasForeignKey(x => x.{navigation.TargetEntityType.ClrType.Name}Id).OnDelete(DeleteBehavior.Restrict), "
                + "which also has one save insert the one it refers to first."
            : null;

    /// <summary>
    /// A key <paramref name="root"/> holds whose delete writes it (EF's default for a required one is a cascade), whatever it
    /// refers to: deleting that (another aggregate, or a row a cascade reaches from one) would change this aggregate too,
    /// unseen and unversioned.
    /// </summary>
    private static string? Reaching(IEntityType root) =>
        root.GetForeignKeys().FirstOrDefault(k => k.DeleteBehavior is DeleteBehavior.Cascade or DeleteBehavior.SetNull) is { } reaching
            ? $"{root.ClrType.Name} refers to {reaching.PrincipalEntityType.ClrType.Name} by a key whose delete {(reaching.DeleteBehavior == DeleteBehavior.Cascade ? "deletes" : "changes")} "
                + $"{root.ClrType.Name}: deleting it would write this aggregate, which no version covers. Fix: OnDelete(DeleteBehavior.Restrict) on that key, "
                + $"HasOne<{reaching.PrincipalEntityType.ClrType.Name}>().WithMany().HasForeignKey(...).OnDelete(DeleteBehavior.Restrict), with no navigation; "
                + "what follows from the delete is an operation on this aggregate of its own."
            : null;
}

/// <summary>
/// The root a versioned operation names (<see cref="IVersionedOperation{TId}"/>), found in the model by its id's type: the
/// one root keyed by that type alone. An id that keys no root, or more than one, can't say which root the edit is held to,
/// so it's refused, at start and as the operation runs, never let through to a weaker hold.
/// </summary>
internal static class VersionedRoots
{
    private static readonly ConditionalWeakTable<IModel, ConcurrentDictionary<Type, (IEntityType? Root, string? Problem)>> Found = [];

    /// <summary>The root <paramref name="operation"/> names, or what keeps it from naming one, with the fix.</summary>
    public static (IEntityType? Root, string? Problem) Of(DbContext db, Type operation) =>
        Found.GetValue(db.Model, _ => new()).GetOrAdd(operation, o => Find(db.Model, db.GetType().Name, o));

    public static object RootId(IVersionedOperation operation)
    {
        var id = Ids(operation.GetType()).Single();
        return typeof(IVersionedOperation<>).MakeGenericType(id).GetProperty(nameof(IVersionedOperation<>.RootId))!.GetValue(operation)!;
    }

    private static Type[] Ids(Type operation) =>
        [.. operation.GetInterfaces().Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IVersionedOperation<>)).Select(i => i.GenericTypeArguments[0])];

    private static (IEntityType?, string?) Find(IModel model, string context, Type operation)
    {
        var name = operation.Name;
        var ids = Ids(operation);
        if (ids is [])
        {
            return (null, $"{name} is held to the version its caller saw (IVersionedOperation) but doesn't name the root it edits, so a stale edit "
                + "can't be refused before it acts. Fix: implement IVersionedOperation<TId> over the root's id, "
                + "TId IVersionedOperation<TId>.RootId => Id; (LEVEE114).");
        }
        if (ids is not [var id])
        {
            return (null, $"{name} names more than one root it edits ({string.Join(", ", ids.Select(i => $"IVersionedOperation<{i.Name}>"))}), where its "
                + "version is one root's. Fix: implement IVersionedOperation<TId> once, for the root it changes; what follows in another aggregate is "
                + "an operation of its own, enqueued as a job in this one.");
        }
        return KeyedRoot.Of(model, id) switch
        {
            KeyedRoot.One one => (one.Root, null),
            KeyedRoot.Several several => (null, $"{name} names the root it edits by a {id.Name}, which keys {string.Join(" and ", several.Roots.Select(k => k.ClrType.Name))} in {context}, "
                + "so which one it edits can't be told. Fix: key each root by an id of its own type, a typed id in Kernel "
                + $"(public readonly record struct {several.Roots[0].ClrType.Name}Id(Guid Value), its key mapped with HasConversion(id => id.Value, "
                + $"value => new {several.Roots[0].ClrType.Name}Id(value))), and name it: IVersionedOperation<{several.Roots[0].ClrType.Name}Id>."),
            KeyedRoot.Composite { Root: var composite } => (null, $"{name} names the root it edits by a {id.Name}, but {composite.ClrType.Name}'s key is composite "
                + $"({string.Join(", ", composite.FindPrimaryKey()!.Properties.Select(p => p.Name))}), which one id can't name. Fix: key "
                + $"{composite.ClrType.Name} by one id, a typed id in Kernel (public readonly record struct {composite.ClrType.Name}Id(Guid Value), its key "
                + $"mapped with HasConversion(id => id.Value, value => new {composite.ClrType.Name}Id(value))), the rest of its key kept as values on its row, "
                + $"and name it: IVersionedOperation<{composite.ClrType.Name}Id>."),
            _ => (null, $"{name} names the root it edits by a {id.Name}, but no aggregate root in {context} is keyed by one, so there's no root to hold "
                + "to the version its caller saw. Fix: TId is the type of the root's key, a typed id in Kernel when it has one "
                + "(public readonly record struct InvoiceId(Guid Value), its key mapped with HasConversion(id => id.Value, value => new InvoiceId(value)))."),
        };
    }
}

/// <summary>
/// The root an id of one type names: the one root keyed by that type alone. What a versioned operation and an aggregate's
/// history both find their root by, each wording its own refusal.
/// </summary>
internal abstract record KeyedRoot
{
    private KeyedRoot()
    {
    }

    public sealed record One(IEntityType Root) : KeyedRoot;

    public sealed record Several(IReadOnlyList<IEntityType> Roots) : KeyedRoot;

    /// <summary>The id's type is one part of a root's composite key: no one id names that root.</summary>
    public sealed record Composite(IEntityType Root) : KeyedRoot;

    public sealed record None : KeyedRoot;

    public static KeyedRoot Of(IModel model, Type id)
    {
        var roots = model.GetEntityTypes().Where(e => Aggregates.IsRoot(e) && e.BaseType is null).OrderBy(e => e.Name, StringComparer.Ordinal).ToList();
        var keyed = roots.Where(r => r.FindPrimaryKey()?.Properties is [var key] && key.ClrType == id).ToList();
        return keyed switch
        {
            [var one] => new One(one),
            [_, _, ..] => new Several(keyed),
            _ => roots.FirstOrDefault(r => r.FindPrimaryKey()?.Properties is { Count: > 1 } key && key.Any(p => p.ClrType == id)) is { } composite
                ? new Composite(composite)
                : new None(),
        };
    }
}

/// <summary>
/// The unit of work's saves, held to the aggregates they write. EF holds each root's row to the version it was read at, and
/// the whole aggregate is that row. An operation that names the root it edits and the version its caller saw
/// (<see cref="IVersionedOperation{TId}"/>) is refused as stale when that root is loaded at any other, before its handler
/// acts on it, and its writes are held to that version in their own <c>WHERE</c>: it changes that one aggregate, which it
/// doesn't create, and no other. What a save writes is fixed as EF begins writing it (<see cref="Writes"/>): the roots then
/// added, changed or deleted, each held by EF's row count, since a root's version is a concurrency token. A versioned
/// operation is held there, and the audit names them. From then until the save ends, a callback that tracks a root or
/// moves one's state fails the unit: what it wrote could no longer be told. Every save of a unit of work goes through
/// <see cref="SaveAsync"/>, each with one ticket for EF's save, and the first that fails fails the unit: nothing it wrote,
/// nor anything after it, commits; a load refused as stale fails it the same way.
/// </summary>
internal sealed class Aggregates : SaveChangesInterceptor, IMaterializationInterceptor
{
    public const string VersionName = "Version";

    public static readonly Aggregates Instance = new();

    private static readonly ConditionalWeakTable<DbContext, Unit> Units = [];

    /// <summary>
    /// One unit of work's saves: the root its operation names and at which version, and the save that failed it. The named
    /// root's version, however it was seen, is its caller's or the call is stale: as a query materialized it (tracked or
    /// not), or as the change tracker held it (attached by hand, already tracked), even after it left the tracker. Seen
    /// before the key's claim, it's only remembered; at the claim, and from then on to the commit, it fails the unit
    /// (<see cref="Saw"/>, its one place).
    /// </summary>
    private sealed class Unit
    {
        /// <summary>The tracker's events, unsubscribed as the unit ends, so no unit outlives its own on a context.</summary>
        public EventHandler<EntityTrackedEventArgs>? Tracked { get; set; }

        public EventHandler<EntityStateChangedEventArgs>? StateChanged { get; set; }

        /// <summary>
        /// The named root's instances the tracker took since it was named, each with its version as the tracker last held it
        /// (none while it's added). It's judged at each check, not as it's taken (code that attaches a root sets its version
        /// after), and what was last held is what's left of it once the tracker lets it go without a word.
        /// </summary>
        public Dictionary<object, uint?> Taken { get; } = new(ReferenceEqualityComparer.Instance);

        public Identity? Named { get; set; }

        /// <summary>The named root's version: its caller's, until a save of this unit moves it.</summary>
        public uint Expected { get; set; }

        /// <summary>
        /// Whether a load of the named root at another version fails the unit as it loads. Until then (its admissions, its
        /// key's claim) the first such load is only remembered in <see cref="ReadAt"/>: a key's repeat answers what it did,
        /// whose own write moved the version, and is never held to it.
        /// </summary>
        public bool Held { get; set; }

        /// <summary>The version the named root was first seen at, other than its caller's, before the unit was held.</summary>
        public uint? ReadAt { get; set; }

        public ExceptionDispatchInfo? Failure { get; set; }

        /// <summary>
        /// Granted by <see cref="SaveAsync"/> for its one EF save, and spent as that save begins: a save inside it (a callback's)
        /// finds none, as any save around the unit of work does.
        /// </summary>
        public bool Ticket { get; set; }

        /// <summary>
        /// What the save running now writes, as EF began writing it; null outside a save. While it's set, the tracker's roots
        /// move only as EF accepts what it wrote.
        /// </summary>
        public Dictionary<object, Seen>? Writing { get; set; }

        /// <summary>Every aggregate this unit's saves wrote, once each: what its audit names.</summary>
        public HashSet<AuditedAggregate> Written { get; } = [];

        /// <summary>
        /// Each written aggregate's version as this unit found it (null when it added it) and as it left it (null when it removed
        /// it): a chain a reader of the audit orders one aggregate's writes by, since the order transactions took their ids in isn't
        /// the order they committed in.
        /// </summary>
        public Dictionary<AuditedAggregate, (uint? From, uint? To)> Versions { get; } = [];
    }

    /// <summary>An aggregate, by its root's type and key, compared as EF compares keys.</summary>
    private sealed record Identity(IEntityType Type, object?[] Key)
    {
        public static Identity Of(EntityEntry root) =>
            new(root.Metadata, [.. root.Metadata.FindPrimaryKey()!.Properties.Select(p => root.Property(p.Name).CurrentValue)]);

        public bool Same(Identity other) =>
            Type == other.Type && Type.FindPrimaryKey()!.Properties.Select((p, i) => p.GetKeyValueComparer().Equals(Key[i], other.Key[i])).All(e => e);
    }

    /// <summary>
    /// A root as a save began writing it: which, what the save does to it, and from which version. A change EF sends as an
    /// UPDATE comes back with the row's new version; one it sends nothing for (a property it doesn't write after an insert)
    /// doesn't, so it's no write.
    /// </summary>
    private sealed record Seen(EntityEntry Entry, Identity Identity, EntityState State, uint Version)
    {
        public static Seen Of(EntityEntry root) => new(root, Identity.Of(root), root.State, (uint)Token(root).OriginalValue!);

        public bool Wrote => State is EntityState.Added or EntityState.Deleted || !Equals(Token(Entry).CurrentValue, Version);
    }

    public static bool IsRoot(IReadOnlyEntityType type) => typeof(IAggregateRoot).IsAssignableFrom(type.ClrType) && !type.IsOwned();

    /// <summary>Postgres's own row version, as the column it's mapped to: a token nothing but the store sets, so no write can forget to move it.</summary>
    public static bool IsVersion(IReadOnlyProperty property, string? column) =>
        property.IsConcurrencyToken && property.ClrType == typeof(uint) && property.ValueGenerated == ValueGenerated.OnAddOrUpdate
        && string.Equals(column, "xmin", StringComparison.Ordinal);

    public static StoreObjectIdentifier TableOf(IReadOnlyEntityType type) => StoreObjectIdentifier.Table(type.GetTableName()!, type.GetSchema());

    public static void Begin(DbContext db)
    {
        End(db);
        var unit = new Unit();
        unit.Tracked = (_, e) =>
        {
            if (unit.Writing is not null && IsRoot(e.Entry.Metadata))
            {
                Moved(unit, e.Entry, "began tracking");
            }
            Took(unit, e.Entry);
        };
        unit.StateChanged = (_, e) =>
        {
            if (unit.Writing is { } writing && IsRoot(e.Entry.Metadata) && !(writing.TryGetValue(e.Entry.Entity, out var w)
                    && (w.State, e.OldState, e.NewState) is (EntityState.Added, EntityState.Added, EntityState.Unchanged)
                        or (EntityState.Modified, EntityState.Modified, EntityState.Unchanged)
                        or (EntityState.Deleted, EntityState.Deleted, EntityState.Detached)))
            {
                Moved(unit, e.Entry, $"moved from {e.OldState} to {e.NewState}");
            }
            if (!unit.Taken.ContainsKey(e.Entry.Entity))
            {
                return;
            }
            if (e.NewState != EntityState.Detached)
            {
                unit.Taken[e.Entry.Entity] = TrackedAt(e.Entry);
                return;
            }
            // The last moment its version is known: what the tracker held as it let the root go.
            unit.Taken.Remove(e.Entry.Entity);
            if (e.OldState != EntityState.Added)
            {
                Saw(unit, (uint)Token(e.Entry).OriginalValue!);
            }
        };
        db.ChangeTracker.Tracked += unit.Tracked;
        db.ChangeTracker.StateChanged += unit.StateChanged;
        Units.AddOrUpdate(db, unit);
    }

    private static void Took(Unit unit, EntityEntry entry)
    {
        if (unit.Named is { } named && entry.Metadata == named.Type && named.Same(Identity.Of(entry)))
        {
            unit.Taken[entry.Entity] = TrackedAt(entry);
        }
    }

    private static uint? TrackedAt(EntityEntry root) => root.State is EntityState.Added or EntityState.Detached ? null : (uint)Token(root).OriginalValue!;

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
        var stale = new DbUpdateConcurrencyException(
            $"{named.Type.ClrType.Name} was at version {version} when it was seen, not {unit.Expected}, the one its caller saw: it changed since.");
        unit.Failure ??= ExceptionDispatchInfo.Capture(stale);
        throw stale;
    }

    public static void End(DbContext db)
    {
        if (Units.TryGetValue(db, out var unit))
        {
            db.ChangeTracker.Tracked -= unit.Tracked;
            db.ChangeTracker.StateChanged -= unit.StateChanged;
            Units.Remove(db);
        }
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

    /// <summary>Every aggregate the unit of work's saves have written so far.</summary>
    public static IReadOnlyCollection<AuditedAggregate> Written(DbContext db) => UnitOf(db).Written;

    public static IReadOnlyDictionary<AuditedAggregate, (uint? From, uint? To)> Versions(DbContext db) => UnitOf(db).Versions;

    private static Unit UnitOf(DbContext db) =>
        Units.TryGetValue(db, out var unit) ? unit : throw new InvalidOperationException("Changes are saved only inside an operation's unit of work.");

    /// <summary>
    /// Writes what the unit of work holds, and holds a versioned operation to the one aggregate it names. A save that fails,
    /// however it's caught, fails the unit: each later save, and the commit, throws the same failure again.
    /// </summary>
    public static async Task SaveAsync(DbContext db, CancellationToken ct)
    {
        var unit = UnitOf(db);
        unit.Failure?.Throw();
        try
        {
            if (unit.Writing is not null)
            {
                throw new InvalidOperationException(
                    "A flush ran inside the unit of work's own save (a save callback's), so what the outer save wrote can't be told. Fix: flush in the "
                    + "handler; what follows a save is a job the operation enqueues.");
            }
            unit.Ticket = true;
            List<Seen> written;
            try
            {
                await db.SaveChangesAsync(ct);
                // A save a callback made inside this one, refused and caught there, fails this one too; so does a root a callback moved.
                unit.Failure?.Throw();
                written = [.. (unit.Writing ?? []).Values.Where(w => w.Wrote)];
            }
            finally
            {
                unit.Ticket = false;
                unit.Writing = null;
            }
            foreach (var root in written)
            {
                // The named root's new version is the one this unit holds it to from here.
                if (unit.Named is { } named && named.Same(root.Identity) && root.State != EntityState.Deleted)
                {
                    unit.Expected = (uint)Token(root.Entry).CurrentValue!;
                }
                if (AuditedAggregate.Of(root.Entry) is { } audited)
                {
                    unit.Written.Add(audited);
                    uint? to = root.State == EntityState.Deleted ? null : (uint)Token(root.Entry).CurrentValue!;
                    unit.Versions[audited] = unit.Versions.TryGetValue(audited, out var first)
                        ? (first.From, to)
                        : (root.State == EntityState.Added ? null : root.Version, to);
                }
            }
        }
        catch (Exception e)
        {
            unit.Failure ??= ExceptionDispatchInfo.Capture(e);
            throw;
        }
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        Writes(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        Writes(eventData.Context);
        return ValueTask.FromResult(result);
    }

    /// <summary>
    /// As the unit of work's save begins writing, after the context's own <c>SavingChanges</c> callbacks: what it writes from
    /// here is what it holds now, so the named root is judged and held, and the roots it writes are taken, at this one point.
    /// </summary>
    private static void Writes(DbContext? db)
    {
        if (Admit(db) is not { } unit)
        {
            return;
        }
        try
        {
            // Changes detected once, as EF's save would (not at all when the app turned that off, so what's written is what EF
            // writes), and the roots taken once: what's held is what's written, and the guard is armed before EF detects again.
            var tracker = db!.ChangeTracker;
            var detects = tracker.AutoDetectChangesEnabled;
            if (detects)
            {
                tracker.DetectChanges();
            }
            List<EntityEntry> changed;
            tracker.AutoDetectChangesEnabled = false;
            try
            {
                if (unit.Named is not null && unit.Held)
                {
                    SawTaken(db, unit);
                }
                changed = [.. tracker.Entries().Where(e => IsRoot(e.Metadata) && e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)];
            }
            finally
            {
                tracker.AutoDetectChangesEnabled = detects;
            }
            if (unit.Named is not null)
            {
                HoldWrites(unit, changed);
            }
            unit.Writing = changed.Select(Seen.Of).ToDictionary(w => w.Entry.Entity, ReferenceEqualityComparer.Instance);
        }
        catch (Exception e)
        {
            unit.Failure ??= ExceptionDispatchInfo.Capture(e);
            throw;
        }
    }

    /// <summary>A root a callback tracked or moved while the save wrote: what it wrote can't be told, so the unit fails.</summary>
    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void Moved(Unit unit, EntityEntry root, string how)
    {
        var moved = new InvalidOperationException(
            $"A callback {how} a {root.Metadata.ClrType.Name} inside the unit of work's save, after it began writing, so what the save wrote can't be told. "
            + "Fix: change an aggregate in the handler, before the save; what follows a save is a job the operation enqueues.");
        unit.Failure ??= ExceptionDispatchInfo.Capture(moved);
        throw moved;
    }

    /// <summary>
    /// Spends the unit of work's ticket. A save inside an operation without one isn't the unit of work's own (LEVEE004 refuses
    /// its spelling): it fails the unit, as a failed save does.
    /// </summary>
    private static Unit? Admit(DbContext? db)
    {
        if (db is null || !Units.TryGetValue(db, out var unit))
        {
            return null;
        }
        if (unit.Ticket)
        {
            unit.Ticket = false;
            return unit;
        }
        var refused = new InvalidOperationException(
            $"{db.GetType().Name} saved its changes itself, inside an operation, where the unit of work writes them. Fix: take IFlush to write pending "
            + "changes before a later query; the commit writes the rest.");
        unit.Failure ??= ExceptionDispatchInfo.Capture(refused);
        throw refused;
    }

    /// <summary>
    /// Before a versioned operation's save: the root it names, if it changed it (its parts are values on its entry, so a
    /// change to them is the root's), held to its version in the write's own <c>WHERE</c>, so a stale edit is refused as stale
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

    private static PropertyEntry Token(EntityEntry root) => root.Property(VersionOf(root.Metadata).Name);

    private static IProperty VersionOf(IEntityType root)
    {
        var table = TableOf(root);
        return root.GetProperties().First(p => IsVersion(p, p.GetColumnName(table)));
    }
}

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

    public static AuditedAggregate Of(IEntityType root, IProperty key, object? value)
    {
        static string Quote(string name) => $"\"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        var table = root.GetRootType();
        var stored = value is not null && key.GetTypeMapping().Converter is { } converter ? converter.ConvertToProvider(value) : value;
        return new(table.GetSchema() is { } schema ? $"{Quote(schema)}.{Quote(table.GetTableName()!)}" : Quote(table.GetTableName()!), stored switch
        {
            Guid guid => guid.ToString("D"),
            not null => Convert.ToInt64(stored, System.Globalization.CultureInfo.InvariantCulture).ToString(System.Globalization.CultureInfo.InvariantCulture),
            null => throw new InvalidOperationException($"{root.ClrType.Name}'s key {key.Name} has no value."),
        });
    }

    public static string Json(IEnumerable<AuditedAggregate> aggregates, IReadOnlyDictionary<AuditedAggregate, (uint? From, uint? To)>? versions = null) =>
        new System.Text.Json.Nodes.JsonArray([.. aggregates.Select(a => new System.Text.Json.Nodes.JsonObject
        {
            ["relation"] = a.Relation,
            ["id"] = a.Id,
            ["version_from"] = versions?.TryGetValue(a, out var v) == true ? v.From : null,
            ["version_to"] = versions?.TryGetValue(a, out var w) == true ? w.To : null,
        })]).ToJsonString();
}
