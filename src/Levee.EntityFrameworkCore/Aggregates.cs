using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// The unit of work's saves, held to the aggregates they write. An aggregate's version is its root's row's: a change to a
/// child row is written as a write of its root's row too, so the root's version covers the aggregate. An operation that
/// names the root it edits and the version its caller saw (<see cref="IVersionedOperation{TId}"/>) is refused as stale when
/// that root is loaded at any other, before its handler acts on it, and its writes are held to that version in their own
/// <c>WHERE</c>: it changes that one aggregate, which it doesn't create, and no other. What a save writes is fixed as EF
/// begins writing it (<see cref="WritesAsync"/>): the roots then added, changed or deleted, and the roots of the child rows
/// then added, changed or deleted. Before EF writes anything, each root is written or locked at its version, in one order,
/// and each child row it holds is checked as loaded; a versioned operation is held there, and the audit names them. From
/// then until the save ends, a callback that tracks a root or a child, or moves one's state, fails the unit: what it wrote
/// could no longer be told. Every save of a unit of work goes through
/// <see cref="SaveAsync"/>, each with one ticket for EF's save, and the first that fails fails the unit: nothing it wrote,
/// nor anything after it, commits; a load refused as stale fails it the same way.
/// </summary>
internal sealed partial class Aggregates : SaveChangesInterceptor, IMaterializationInterceptor, IQueryExpressionInterceptor
{
    public const string VersionName = "Version";

    /// <summary>What Levee names the savepoint it takes around each save.</summary>
    private const string Savepoint = "levee_save";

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
        /// <summary>What the unit seals a credential with, and the unit of work a credential it loads is bound to.</summary>
        public SealedUnit? Sealing { get; init; }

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

        /// <summary>
        /// The root an <see cref="IReadVersionedOperation{TId}"/> read, apart from the named one: held to <see cref="ReadVersion"/>
        /// as it's materialized once the unit is held (first seen at another before then, in <see cref="ReadSeenAt"/>), and as
        /// the unit commits.
        /// </summary>
        public Identity? Read { get; set; }

        public uint ReadVersion { get; set; }

        /// <summary>The fingerprint of the read root's inputs it was derived from, where it names one: what it's held to in place of the version.</summary>
        public string? ReadInputs { get; set; }

        /// <summary>The operation held to <see cref="Read"/>, by its type's name, for a refusal to name.</summary>
        public string? ReadBy { get; set; }

        public uint? ReadSeenAt { get; set; }

        public ExceptionDispatchInfo? Failure { get; set; }

        /// <summary>A <see cref="Idempotency.Conflicts"/> operation's name, and the ids its call made; null for any other.</summary>
        public string? Conflicts { get; set; }

        public Func<Guid, bool>? Minted { get; set; }

        /// <summary>The rows its saves inserted keyed by an id its call made, by type and key as stored, until a save deletes one.</summary>
        public HashSet<(IEntityType Type, string Key)> CreatedMinted { get; } = [];

        /// <summary>
        /// The rows its saves inserted, by type and key as stored, each with whether a unique key of its own would refuse it again,
        /// as the last save that wrote it left it.
        /// </summary>
        public Dictionary<(IEntityType Type, string Key), bool> CreatedNatural { get; } = [];

        /// <summary>What the save running now inserts, changes and deletes, judged once it has written; null outside one.</summary>
        public List<(EntityEntry Entry, EntityState State, (IEntityType Type, string Key) Deleted)>? Creating { get; set; }

        /// <summary>
        /// Granted by <see cref="SaveAsync"/> for its one EF save, and spent as that save begins: a save inside it (a callback's)
        /// finds none, as any save around the unit of work does.
        /// </summary>
        public bool Ticket { get; set; }

        /// <summary>
        /// From <see cref="SaveAsync"/>'s entry to its end: a flush then (a change-detection callback's, before Levee's interceptor
        /// has taken what the save writes) is one inside the save.
        /// </summary>
        public bool InSave { get; set; }

        /// <summary>
        /// What the save running now writes, as EF began writing it: its roots, and its child rows with what the save does to
        /// each; null outside a save. While it's set, the tracker's roots and children move only as EF accepts what it wrote.
        /// </summary>
        public Dictionary<object, Seen>? Writing { get; set; }

        public Dictionary<object, EntityState>? WritingParts { get; set; }

        /// <summary>Every aggregate this unit's saves wrote, once each: what its audit names.</summary>
        public HashSet<AuditedAggregate> Written { get; } = [];

        /// <summary>
        /// Each written aggregate's version as this unit found it (null when it added it) and as it left it (null when it removed
        /// it): a chain a reader of the audit orders one aggregate's writes by, since the order transactions took their ids in isn't
        /// the order they committed in.
        /// </summary>
        public Dictionary<AuditedAggregate, (uint? From, uint? To)> Versions { get; } = [];

        /// <summary>The child rows the save running now writes, as it began writing them; null outside a save.</summary>
        public List<PartWrite>? Saving { get; set; }

        /// <summary>The roots holding children the save running now took under lock, each as the store held it; null outside a save.</summary>
        public List<Locked>? Holding { get; set; }

        /// <summary>Every child row this unit's saves wrote, in order, each under its root: what its audit keeps of them.</summary>
        public List<AuditedPart> PartsWritten { get; } = [];

        /// <summary>
        /// The child rows tracked as a query read them, or as this unit's own save wrote them: what their tracked values
        /// are known to be the store's. One the tracker took otherwise (attached, updated, given a state by hand, taken again
        /// after the tracker was cleared) isn't.
        /// </summary>
        public HashSet<object> Loaded { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// Each root holding children, by its key as stored, at the version the tracker took it at (or a save of this unit
        /// left it at); and each child, at the version its root was at as the child was read (null when the root wasn't
        /// tracked yet). Together they say whether what the operation holds of an aggregate's children was read at the
        /// version of the root it's held to.
        /// </summary>
        public Dictionary<(IEntityType, object), uint> RootSeen { get; } = [];

        public Dictionary<object, uint?> LoadedUnder { get; } = new(ReferenceEqualityComparer.Instance);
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
    /// doesn't, so it's no write. A root whose children changed is written by the save whatever EF sends
    /// (<paramref name="Children"/>).
    /// </summary>
    private sealed record Seen(EntityEntry Entry, Identity Identity, EntityState State, uint Version, bool Children)
    {
        public bool Wrote => Children || State is EntityState.Added or EntityState.Deleted || !Equals(Token(Entry).CurrentValue, Version);
    }

    /// <summary>A root holding children, as the save locked it: its row's physical version (<c>ctid</c>), which any update of it moves.</summary>
    private sealed record Locked(EntityEntry Root, string Ctid, bool Children);

    /// <summary>EF accepting what a save wrote: the one move a root or a child makes while the save writes.</summary>
    private static bool Accepted(EntityState saved, EntityState from, EntityState to) =>
        (saved, from, to) is (EntityState.Added, EntityState.Added, EntityState.Unchanged)
            or (EntityState.Modified, EntityState.Modified, EntityState.Unchanged)
            or (EntityState.Deleted, EntityState.Deleted, EntityState.Detached);

    private static bool IsPart(EntityEntry entry) => AggregateLanguage.Of(entry.Context.Model).PartOf(entry.Metadata) is not null;

    public static bool IsRoot(IReadOnlyEntityType type) => typeof(IAggregateRoot).IsAssignableFrom(type.ClrType) && !type.IsOwned();

    /// <summary>Postgres's own row version, as the column it's mapped to: a token nothing but the store sets, so no write can forget to move it.</summary>
    public static bool IsVersion(IReadOnlyProperty property, string? column) =>
        property.IsConcurrencyToken && property.ClrType == typeof(uint) && property.ValueGenerated == ValueGenerated.OnAddOrUpdate
        && string.Equals(column, "xmin", StringComparison.Ordinal);

    public static StoreObjectIdentifier TableOf(IReadOnlyEntityType type) => StoreObjectIdentifier.Table(type.GetTableName()!, type.GetSchema());

    public static void Begin(DbContext db, SealedUnit? sealing = null)
    {
        End(db);
        var unit = new Unit { Sealing = sealing };
        unit.Tracked = (_, e) =>
        {
            if (unit.Writing is not null && (IsRoot(e.Entry.Metadata) || IsPart(e.Entry)))
            {
                Moved(unit, e.Entry, "began tracking");
            }
            var language = AggregateLanguage.Of(e.Entry.Context.Model);
            if (IsRoot(e.Entry.Metadata) && e.Entry.State != EntityState.Added && language.PartsOf(e.Entry.Metadata).Any())
            {
                unit.RootSeen[RootKeyOf(e.Entry)] = (uint)Token(e.Entry).OriginalValue!;
            }
            if (language.PartOf(e.Entry.Metadata) is { } read)
            {
                // A child the tracker took from a query is as the store holds it; one attached by hand is what its code says.
                if (e.FromQuery)
                {
                    unit.Loaded.Add(e.Entry.Entity);
                    var parent = read.Parent.Properties[0];
                    var rootKey = read.Root.FindPrimaryKey()!.Properties[0];
                    unit.LoadedUnder[e.Entry.Entity] = unit.RootSeen.TryGetValue(
                        (read.Root, Normal(rootKey, Stored(parent, e.Entry.Property(parent.Name).OriginalValue))), out var at) ? at : null;
                }
                else
                {
                    unit.Loaded.Remove(e.Entry.Entity);
                }
            }
            Took(unit, e.Entry);
        };
        unit.StateChanged = (_, e) =>
        {
            if (unit.Writing is { } writing && IsRoot(e.Entry.Metadata) && !(writing.TryGetValue(e.Entry.Entity, out var w) && Accepted(w.State, e.OldState, e.NewState)))
            {
                Moved(unit, e.Entry, $"moved from {e.OldState} to {e.NewState}");
            }
            if (unit.WritingParts is { } parts && IsPart(e.Entry) && !(parts.TryGetValue(e.Entry.Entity, out var state) && Accepted(state, e.OldState, e.NewState)))
            {
                Moved(unit, e.Entry, $"moved from {e.OldState} to {e.NewState}");
            }
            if (e.NewState == EntityState.Detached)
            {
                unit.Loaded.Remove(e.Entry.Entity);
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

    private static (IEntityType, object) RootKeyOf(EntityEntry root)
    {
        var key = root.Metadata.FindPrimaryKey()!.Properties[0];
        return (root.Metadata, Normal(key, Stored(key, root.Property(key.Name).CurrentValue)));
    }

    /// <summary>
    /// Whether what the operation holds of <paramref name="root"/>'s children was read at the version it's held to: the root
    /// taken at that version, and each child read under it.
    /// </summary>
    private static bool Current(Unit unit, EntityEntry root, IEnumerable<EntityEntry> children)
    {
        var version = (uint)Token(root).OriginalValue!;
        return unit.RootSeen.TryGetValue(RootKeyOf(root), out var seen) && seen == version
            && children.All(c => unit.LoadedUnder.TryGetValue(c.Entity, out var at) && at == version);
    }

    /// <summary>
    /// After a save: each root holding children it wrote, and every child of it, is as the store holds them at the root's new
    /// version, its children checked under its lock (or written by this unit).
    /// </summary>
    private static void Refresh(DbContext db, Unit unit, IEnumerable<EntityEntry> roots)
    {
        var language = AggregateLanguage.Of(db.Model);
        var held = roots.Where(r => r.State is not (EntityState.Detached or EntityState.Deleted) && language.PartsOf(r.Metadata).Any())
            .ToDictionary(RootKeyOf, r => (uint)Token(r).OriginalValue!);
        foreach (var (root, version) in held)
        {
            unit.RootSeen[root] = version;
        }
        foreach (var child in db.ChangeTracker.Entries().Where(e => language.PartOf(e.Metadata) is not null))
        {
            var part = language.PartOf(child.Metadata)!;
            var parent = part.Parent.Properties[0];
            var rootKey = part.Root.FindPrimaryKey()!.Properties[0];
            if (held.TryGetValue((part.Root, Normal(rootKey, Stored(parent, child.Property(parent.Name).OriginalValue))), out var version))
            {
                unit.LoadedUnder[child.Entity] = version;
            }
        }
    }

    private static void Took(Unit unit, EntityEntry entry)
    {
        if (unit.Named is { } named && entry.Metadata == named.Type && named.Same(Identity.Of(entry)))
        {
            unit.Taken[entry.Entity] = TrackedAt(entry);
        }
    }

    private static uint? TrackedAt(EntityEntry root) => root.State is EntityState.Added or EntityState.Detached ? null : (uint)Token(root).OriginalValue!;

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
    /// A set-based write (<c>ExecuteUpdate</c>, <c>ExecuteDelete</c>) of a child table, refused as it's compiled: it writes rows
    /// no root's row is written with, so it moves no version, where one of a root's table moves that root's.
    /// </summary>
    public Expression QueryCompilationStarting(Expression queryExpression, QueryExpressionEventData eventData)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        if (eventData.Context is not { } db || queryExpression is not MethodCallExpression { Method.Name: "ExecuteUpdate" or "ExecuteDelete" } call)
        {
            return queryExpression;
        }
        var language = AggregateLanguage.Of(db.Model);
        if (!language.HoldsChildren)
        {
            return queryExpression;
        }
        // What it writes: the entity the query yields, or through a projection, the entity each setter's destination names;
        // and every entity its setters read.
        var (written, read) = Named.In(call.Arguments.Skip(1));
        var targets = call.Arguments[0].Type.GetGenericArguments() is [var element] && db.Model.FindEntityType(element) is { } yielded
            ? [yielded]
            : written.Select(db.Model.FindEntityType).OfType<IEntityType>().Distinct().ToList();
        if (targets.Select(language.PartOf).FirstOrDefault(p => p is not null) is { } part)
        {
            throw new RepeatedBugException(
                $"{call.Method.Name} writes {part.Type.ClrType.Name} rows of {part.Root.ClrType.Name}'s aggregate set-based, past the unit of work, so "
                + $"{part.Root.ClrType.Name}'s version doesn't move and an edit held to it would commit over the change. Fix: load the "
                + $"{part.Root.ClrType.Name} through its repository and change its {part.Navigation.Name} through its own methods.");
        }
        if (read.Select(db.Model.FindEntityType).OfType<IEntityType>().Select(language.PartOf).FirstOrDefault(p => p is not null) is { } source)
        {
            throw new RepeatedBugException(
                $"{call.Method.Name} sets {string.Join(", ", targets.Select(t => t.ClrType.Name))} from {source.Type.ClrType.Name} rows of "
                + $"{source.Root.ClrType.Name}'s aggregate set-based, so what it decides from them isn't held to the version they were read at. Fix: load "
                + $"the {source.Root.ClrType.Name} through its repository and set it from its {source.Navigation.Name} in its own method; a value counted "
                + $"or summed over them (x => x.{source.Root.ClrType.Name}.{source.Navigation.Name}.Count) reads no row's values, and a root's own columns "
                + "are set through the projection by naming them (s.SetProperty(x => x.Team.Name, ...)).");
        }
        if (targets is [])
        {
            throw new RepeatedBugException(
                $"{call.Method.Name} writes set-based through a projection ({call.Arguments[0].Type.Name}) whose setters name no entity, so which table it "
                + "writes, and whether it's an aggregate's child rows no version would cover, can't be told. Fix: set a root's own column through the "
                + "projection by naming it (s.SetProperty(x => x.Team.Name, ...)), or run it over the entity's own query "
                + "(db.Set<Team>().Where(t => ...).ExecuteUpdateAsync(...)); a child row is changed through its root.");
        }
        return queryExpression;
    }

    /// <summary>
    /// What a set-based update's setters name: the type each destination's member is on (<c>x => x.Team.Name</c>: <c>Team</c>),
    /// and every type a value reads a member of. EF hands them over as (destination, value) pairs.
    /// </summary>
    private sealed class Named : ExpressionVisitor
    {
        private readonly HashSet<Type> _read = [];

        public static (HashSet<Type> Written, HashSet<Type> Read) In(IEnumerable<Expression> setters)
        {
            var (written, named) = (new HashSet<Type>(), new Named());
            foreach (var pair in setters.OfType<NewArrayExpression>().SelectMany(a => a.Expressions).OfType<NewExpression>().Where(n => n.Arguments.Count == 2))
            {
                if (Unquote(pair.Arguments[0]) is LambdaExpression { Body: MemberExpression { Expression: { } owner } })
                {
                    written.Add(owner.Type);
                }
                named.Visit(pair.Arguments[1]);
            }
            return (written, named._read);
        }

        private static Expression Unquote(Expression expression) => expression is UnaryExpression { NodeType: ExpressionType.Quote } quote ? quote.Operand : expression;

        protected override Expression VisitMember(MemberExpression node)
        {
            ArgumentNullException.ThrowIfNull(node);
            if (node.Expression is { } owner)
            {
                _read.Add(owner.Type);
            }
            return base.VisitMember(node);
        }
    }

    /// <summary>Every aggregate the unit of work's saves have written so far.</summary>
    public static IReadOnlyCollection<AuditedAggregate> Written(DbContext db) => UnitOf(db).Written;

    public static IReadOnlyDictionary<AuditedAggregate, (uint? From, uint? To)> Versions(DbContext db) => UnitOf(db).Versions;

    /// <summary>Every child row the unit of work's saves have written so far, each under its root.</summary>
    public static IReadOnlyList<AuditedPart> PartsWritten(DbContext db) => UnitOf(db).PartsWritten;

    /// <summary>What the unit of work open on <paramref name="db"/> seals and opens with, and where; null outside one.</summary>
    public static SealedUnit? SealingOf(DbContext db) => Units.TryGetValue(db, out var unit) ? unit.Sealing : null;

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
            if (unit.InSave)
            {
                throw new InvalidOperationException(
                    "A flush ran inside the unit of work's own save (a save or change-detection callback's), so what the outer save wrote can't be told. Fix: flush in the "
                    + "handler; what follows a save is a job the operation enqueues.");
            }
            // The database admits no parent's row to an acceptance either; refused here so an app's own policy can't admit one.
            if (unit.Sealing?.Work is PostgresUnitOfWork { JoinsAtParent: true } && db.ChangeTracker.HasChanges())
            {
                throw new InvalidOperationException(MembershipChecks.ChangedByJoin.Format(AmbientOperation.Current?.Descriptor.Name ?? "The operation",
                    $"save {string.Join(", ", db.ChangeTracker.Entries().Where(e => e.State is not (EntityState.Unchanged or EntityState.Detached)).Select(e => e.Metadata.ClrType.Name).Distinct().Order(StringComparer.Ordinal))}"));
            }
            unit.InSave = true;
            try
            {
                await SavedAsync(db, unit, ct);
            }
            finally
            {
                unit.InSave = false;
            }
        }
        catch (Exception e)
        {
            unit.Failure ??= ExceptionDispatchInfo.Capture(e);
            throw;
        }
    }

    /// <summary>
    /// The save itself, and what it settles after EF wrote (each root's touch, each child read back, the tracker refreshed),
    /// all while the unit is marked saving, inside a savepoint of Levee's whether or not EF takes its own: each save, its roots'
    /// touch included, is a subtransaction of its own, so every row it writes takes a new xmin, even one this transaction wrote
    /// before (a raw insert, an earlier flush's touch), and the write counts in the history.
    /// </summary>
    private static async Task SavedAsync(DbContext db, Unit unit, CancellationToken ct)
    {
        var own = db.Database.CurrentTransaction;
        if (own is not null)
        {
            await own.CreateSavepointAsync(Savepoint, ct);
        }
        unit.Ticket = true;
        List<Seen> written;
        List<Seen> saved;
        List<PartWrite> parts;
        List<Locked> holding;
        try
        {
            await db.SaveChangesAsync(ct);
            // A save a callback made inside this one, refused and caught there, fails this one too; so does a root a callback moved.
            unit.Failure?.Throw();
            Settled(unit);
            saved = [.. (unit.Writing ?? []).Values];
            written = [.. saved.Where(w => w.Wrote)];
            parts = unit.Saving ?? [];
            holding = unit.Holding ?? [];
        }
        finally
        {
            unit.Ticket = false;
            unit.Writing = null;
            unit.WritingParts = null;
            unit.Saving = null;
            unit.Holding = null;
        }
        await TouchAsync(db, holding, ct);
        await SavedMarkAsync(db, holding, ct);
        await ReadBackAsync(db, parts, ct);
        if (own is not null)
        {
            await own.ReleaseSavepointAsync(Savepoint, ct);
        }
        Refresh(db, unit, saved.Select(w => w.Entry));
        // Refreshing enumerates the tracker, which detects changes: a callback's flush refused there, and caught, fails this save too.
        unit.Failure?.Throw();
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
        unit.PartsWritten.AddRange(parts.Select(Audited).OfType<AuditedPart>());
        // What this unit wrote is as the store holds it, so a later save of it is from known values.
        foreach (var part in parts.Where(p => p.State != EntityState.Deleted && p.Entry.State != EntityState.Detached))
        {
            unit.Loaded.Add(part.Entry.Entity);
        }
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        WritesAsync(eventData.Context, result.HasResult, async: false, CancellationToken.None).GetAwaiter().GetResult();
        return result;
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        await WritesAsync(eventData.Context, result.HasResult, async: true, cancellationToken);
        return result;
    }

    /// <summary>A root or a child a callback tracked or moved while the save wrote: what it wrote can't be told, so the unit fails.</summary>
    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void Moved(Unit unit, EntityEntry root, string how)
    {
        var moved = new RepeatedBugException(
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

    private static PropertyEntry Token(EntityEntry root) => root.Property(VersionOf(root.Metadata).Name);

    private static IProperty VersionOf(IEntityType root)
    {
        var table = TableOf(root);
        return root.GetProperties().First(p => IsVersion(p, p.GetColumnName(table)));
    }
}

/// <summary>
/// A versioned root seen at another version than its caller's, refused as it loads: an ordinary conflict, answered
/// <c>store.stale</c>, never a failure of the query it was read by.
/// </summary>
internal sealed class StaleRootException(string message) : DbUpdateConcurrencyException(message);

/// <summary>
/// EF's own judgment of a cancellation (its internal detector's, which Npgsql keeps: by the exception's type alone), and
/// Levee's stale refusal with it, so EF logs that as it logs a cancelled query: otherwise every exception a query's
/// enumeration throws is logged at Error, with its stack, as a failure of the query (Query[10100]), which a conflict every
/// app meets isn't. Every other exception is judged as EF judges it, a real one thrown as its caller cancels included, so a
/// real query failure is logged as before.
/// </summary>
internal sealed class LeveeExceptionDetector : Microsoft.EntityFrameworkCore.Storage.IExceptionDetector
{
    public bool IsCancellation(Exception exception, CancellationToken cancellationToken = default) => exception is OperationCanceledException or StaleRootException;
}
