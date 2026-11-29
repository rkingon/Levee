using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Storage;

namespace Levee.EntityFrameworkCore;

public static class LeveeConventionsExtensions
{
    /// <summary>
    /// Levee's conventions for the app's context, from its <c>ConfigureConventions</c>: every aggregate root's version is
    /// Postgres's <c>xmin</c>, a concurrency token, so two operations changing one aggregate at once can't both commit; and
    /// every child row a root holds loads with it. A root that declares <c>uint Version { get; private set; }</c> reads its
    /// version there; otherwise it's a shadow property. In the context itself, so every model of it (the host's, a Tool's, a
    /// migration's) is the same.
    /// </summary>
    public static ModelConfigurationBuilder AddLeveeConventions(this ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.Conventions.Add(_ => new AggregateVersionConvention());
        return configurationBuilder;
    }
}

/// <summary>
/// Maps each root's version onto <c>xmin</c>, a system column migrations leave alone, beside any token of the app's own;
/// auto-includes each child collection, so a root is never loaded without its parts; and leaves a child's Guid id the app's. At an attribute's precedence, so a
/// naming convention (snake_case), whichever runs last, can't move them; what the app writes itself still can, and is refused
/// at start.
/// </summary>
internal sealed class AggregateVersionConvention : IModelFinalizingConvention
{
    public void ProcessModelFinalizing(IConventionModelBuilder modelBuilder, IConventionContext<IConventionModelBuilder> context)
    {
        foreach (var root in modelBuilder.Metadata.GetEntityTypes().Where(e => Aggregates.IsRoot(e) && e.BaseType is null).ToList())
        {
            foreach (var children in root.GetNavigations().Where(n => n.IsCollection && !n.TargetEntityType.IsOwned() && !Aggregates.IsRoot(n.TargetEntityType)))
            {
                children.Builder.AutoInclude(true, fromDataAnnotation: true);
                // A child's id is the app's (context.NewId()): left to EF's convention for a Guid key, a new child with its id set
                // would be taken for one already written.
                if (children.TargetEntityType.FindPrimaryKey()?.Properties is [{ ClrType: var id } key] && (id == typeof(Guid) || key.GetValueConverter()?.ProviderClrType == typeof(Guid)))
                {
                    key.Builder.ValueGenerated(ValueGenerated.Never, fromDataAnnotation: true);
                }
            }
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

/// <summary>A child row of an aggregate: its type, the root that holds it, the collection it's held in, and its key to the root.</summary>
internal sealed record Part(IEntityType Type, IEntityType Root, INavigation Navigation, IForeignKey Parent)
{
    public IProperty Key => Type.FindPrimaryKey()!.Properties[0];
}

/// <summary>
/// The shape an aggregate is mapped in. Its root is a class of its own on one table, Postgres's <c>xmin</c> its version. A
/// part that needs a table (a unique index, a key of its own to another aggregate) is a child row: an ordinary entity in a
/// table of its own, in one collection of one root, its required key to the root deleted with it, navigating to nothing but
/// its root and referred to by nothing. A value with no constraint of its own is a complex type on the root's row. Any change to a child is written as a
/// write of its root's row (<see cref="Aggregates"/>), so the root's version covers the aggregate. An entity of its own is an
/// aggregate of its own, referenced by its id: a key with no navigation, restricted, which still has a save insert what it
/// refers to first. Everything else is refused where the model is first used, with its fix: one shape, so nothing about an
/// aggregate is inferred from a freely mapped graph.
/// </summary>
internal sealed class AggregateLanguage
{
    private static readonly ConditionalWeakTable<IModel, AggregateLanguage> Languages = [];

    private readonly Dictionary<IEntityType, Part> _parts = [];

    private readonly Dictionary<IEntityType, IProperty> _touches = [];

    private AggregateLanguage(IModel model) => Refusal = Find(model);

    public static AggregateLanguage Of(IModel model) => Languages.GetValue(model, m => new(m));

    /// <summary>What in the model's aggregates one row's version can't cover, with the fix; null when it covers them all.</summary>
    public static string? Problem(IModel model) => Of(model).Refusal;

    public string? Refusal { get; }

    /// <summary>The part an entity type is, or null for a root or an entity in no aggregate.</summary>
    public Part? PartOf(IReadOnlyEntityType type) => type is IEntityType entity && _parts.TryGetValue(entity, out var part) ? part : null;

    public IEnumerable<Part> PartsOf(IEntityType root) => _parts.Values.Where(p => p.Root == root).OrderBy(p => p.Navigation.Name, StringComparer.Ordinal);

    /// <summary>The column a root with children is written by when only they changed: one it may set to itself.</summary>
    public IProperty TouchOf(IEntityType root) => _touches[root];

    /// <summary>A total order over two stored key values of one column's type, which EF holds comparable: text ordinally, bytes by bytes.</summary>
    public static int Compare(object? left, object? right) => (left, right) switch
    {
        (null, null) => 0,
        (null, _) => -1,
        (_, null) => 1,
        (string a, string b) => string.CompareOrdinal(a, b),
        (byte[] a, byte[] b) => a.AsSpan().SequenceCompareTo(b),
        (IComparable a, _) when a.GetType() == right.GetType() => a.CompareTo(right),
        _ => throw new InvalidOperationException($"A root's key of {left.GetType().Name} has no order Levee takes roots in."),
    };

    private string? Find(IModel model)
    {
        foreach (var root in model.GetEntityTypes().Where(Aggregates.IsRoot).OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            if ((Unsupported(root) ?? Navigates(root) ?? Reaching(root)) is { } problem)
            {
                return problem;
            }
        }
        return _parts.Values.OrderBy(p => p.Type.Name, StringComparer.Ordinal).Select(p => Child(model, p)).FirstOrDefault(p => p is not null)
            ?? Stray(model);
    }

    private static string? Unsupported(IEntityType root)
    {
        var name = root.ClrType.Name;
        if (root.BaseType is not null || root.GetDerivedTypes().Any())
        {
            return $"{name} is an aggregate root in an inheritance hierarchy, whose rows span tables or types one version doesn't cover. "
                + "Fix: a root is a class of its own, mapped to one table; a variation of it is a value of the root (a kind, a complex type), "
                + "or an aggregate of its own.";
        }
        if (root.GetTableName() is null || root.GetMappingFragments().Any() || Reads(root))
        {
            return $"{name} is an aggregate root mapped to no table, split across several, or read from somewhere else than its table (a view, SQL, "
                + "a function), where its version is one row's. Fix: map the root to one table of its own, read and written there; what it holds is "
                + "a value on its row or a child row in a table of the child's own.";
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

    /// <summary>A type read from a view, SQL or a function beside, or instead of, its table: what it's read as isn't the row it writes.</summary>
    private static bool Reads(IEntityType type) => type.GetViewName() is not null || type.GetSqlQuery() is not null || type.GetFunctionName() is not null;

    private const string ChildShape =
        "HasMany(t => t.Members).WithOne().HasForeignKey(m => m.TeamId).IsRequired(), Members a read-only view of a private List<Member> _members, "
        + "Member an entity of its own with one key (Guid Id, from context.NewId()) on a table of its own, and what's unique among a team's members "
        + "a unique index on that table (HasIndex(m => new { m.TeamId, m.Email }).IsUnique()); in its migration, the team's scope on the child too "
        + "(EnableScopeIsolation(\"team_members\", \"tenant_id\") and HoldChildToRoot(\"team_members\", \"team_id\", \"teams\", \"id\", \"tenant_id\"))";

    private static string ById(string target) =>
        $"HasOne<{target}>().WithMany().HasForeignKey(x => x.{target}Id).OnDelete(DeleteBehavior.Restrict), with no navigation, which also has one save "
        + "insert the one it refers to first";

    /// <summary>
    /// What a root navigates to: only collections of child rows of its own, one collection per child type. Every navigation it
    /// has becomes a part here, or the first that can't is refused.
    /// </summary>
    private string? Navigates(IEntityType root)
    {
        var name = root.ClrType.Name;
        if (root.GetSkipNavigations().FirstOrDefault() is { } skip)
        {
            return $"{name}.{skip.Name} links {name} to {skip.TargetEntityType.ClrType.Name} many-to-many, through a join table whose rows no version covers. "
                + $"Fix: the link is a child row of {name}, an entity of its own holding the other's id ({ChildShape}; the link's key to the other "
                + $"aggregate {ById(skip.TargetEntityType.ClrType.Name)}).";
        }
        foreach (var navigation in root.GetNavigations().OrderBy(n => n.Name, StringComparer.Ordinal))
        {
            var target = navigation.TargetEntityType;
            var to = target.ClrType.Name;
            if (target.IsOwned())
            {
                return Owned($"{name}.{navigation.Name}", to);
            }
            if (Aggregates.IsRoot(target))
            {
                return $"{name}.{navigation.Name} navigates to {to}, another aggregate's root, from an aggregate root: a change there isn't a change of "
                    + $"{name}, so its version doesn't cover it. Fix: refer to it by its id: a key with no navigation, {ById(to)}.";
            }
            if (!navigation.IsCollection)
            {
                return $"{name}.{navigation.Name} navigates to one {to}, an entity, from an aggregate root: a child row is one of a collection, and an "
                    + $"entity {name} refers to is no part of it. Fix: hold parts as child rows ({ChildShape}), a single value as a complex type on "
                    + $"the root's row (ComplexProperty); an aggregate of its own is referred to by its id, {ById(to)}.";
            }
            if (root.GetNavigations().FirstOrDefault(n => n != navigation && n.TargetEntityType == target) is { } twice)
            {
                return $"{name} holds {to} rows in two collections, {navigation.Name} and {twice.Name}, so which a row is in, and what removing it from "
                    + $"one does, is two keys' to say. Fix: one collection per child type; what tells them apart is a value on {to} (a role, a kind), "
                    + $"and the root shows each as a filter of the one collection.";
            }
            if (_parts.TryGetValue(target, out var other))
            {
                return $"{to} is held by both {other.Root.ClrType.Name}.{other.Navigation.Name} and {name}.{navigation.Name}, so no one root's version "
                    + $"covers it. Fix: a child row belongs to one root type; what both hold is a child type of each ({to} for one, a type of its own "
                    + $"for the other), or an aggregate of its own, referred to by its id.";
            }
            if (root.FindPrimaryKey()?.Properties is not [var key])
            {
                return $"{name} holds child rows ({navigation.Name}) but is keyed by more than one column, where a child is held to its root by one "
                    + $"id. Fix: key {name} by one id, a typed id in Kernel (public readonly record struct {name}Id(Guid Value), from context.NewId()); "
                    + "the rest of its key is values on its row.";
            }
            var table = Aggregates.TableOf(root);
            if (!_touches.ContainsKey(root))
            {
                // Written to itself when only children changed: a column no one but the app sets, the key itself only when it's the app's.
                var touch = root.GetProperties().FirstOrDefault(p => !p.IsKey() && !p.IsConcurrencyToken && p.ValueGenerated == ValueGenerated.Never
                        && p.GetColumnName(table) is not null)
                    ?? (key.ValueGenerated == ValueGenerated.Never ? key : null);
                if (touch is null)
                {
                    return $"{name} holds child rows ({navigation.Name}), so a change to one is written as a write of {name}'s row, but it has no column "
                        + $"it may set to itself: its key is the store's (an identity) and nothing else is its own. Fix: give {name} a column of its own "
                        + "besides its key (its scope's key, a name), or key it by an id the app makes (context.NewId()).";
                }
                _touches[root] = touch;
            }
            _parts[target] = new Part(target, root, navigation, navigation.ForeignKey);
        }
        return null;
    }

    private static string Owned(string navigation, string target) =>
        $"{navigation} navigates to {target}, an owned type: an entity with a key of its own that EF keeps on the owner's row or a table of its own "
        + $"by its own rules, which one shape can't hold. Fix: a part with rows of its own is a child row, an ordinary entity: {ChildShape}; a value "
        + "with no constraint of its own is a complex type on the row (ComplexProperty, or ComplexCollection(...).ToJson() for a list).";

    /// <summary>
    /// A key <paramref name="dependent"/> holds whose delete writes it (EF's default for a required one is a cascade), whatever it
    /// refers to: deleting that (another aggregate, or a row a cascade reaches from one) would change this aggregate too,
    /// unseen and unversioned. A child's own key to its root is the one cascade an aggregate holds.
    /// </summary>
    private static string? Reaching(IEntityType dependent, IForeignKey? parent = null) =>
        dependent.GetForeignKeys().FirstOrDefault(k => k != parent && k.DeleteBehavior is DeleteBehavior.Cascade or DeleteBehavior.SetNull) is { } reaching
            ? $"{dependent.ClrType.Name} refers to {reaching.PrincipalEntityType.ClrType.Name} by a key whose delete {(reaching.DeleteBehavior == DeleteBehavior.Cascade ? "deletes" : "changes")} "
                + $"{dependent.ClrType.Name}: deleting it would write this aggregate, which no version covers. Fix: OnDelete(DeleteBehavior.Restrict) on that key, "
                + $"HasOne<{reaching.PrincipalEntityType.ClrType.Name}>().WithMany().HasForeignKey(...).OnDelete(DeleteBehavior.Restrict), with no navigation; "
                + "what follows from the delete is an operation on this aggregate of its own."
            : null;

    /// <summary>A child row in the one shape: a table of its own, one key, its root's alone, navigating nowhere but up.</summary>
    private static string? Child(IModel model, Part part)
    {
        var (type, root, navigation, parent) = (part.Type, part.Root, part.Navigation, part.Parent);
        var (name, held) = (type.ClrType.Name, $"{root.ClrType.Name}.{navigation.Name}");
        if (type.BaseType is not null || type.GetDerivedTypes().Any())
        {
            return $"{name}, a child row of {held}, is in an inheritance hierarchy, whose rows span tables or types one shape doesn't hold. Fix: a child "
                + $"is a class of its own on one table; a variation of it is a value on its row (a kind, a complex type).";
        }
        if (type.GetNavigations().FirstOrDefault(n => n.TargetEntityType.IsOwned()) is { } owned)
        {
            return Owned($"{name}.{owned.Name}", owned.TargetEntityType.ClrType.Name);
        }
        if (type.GetComplexProperties().FirstOrDefault(c => c.IsCollection || c.IsNullable || c.ComplexType.GetContainerColumnName() is not null) is { } complex)
        {
            return $"{name}.{complex.Name}, on {name}, a child row of {held}, is a complex type kept in JSON or one that may be absent, where a child's "
                + $"values are its own row's columns, each audited as it changes. Fix: a required complex type mapped to columns "
                + $"(ComplexProperty(x => x.{complex.Name}), no ToJson); a list of them is child rows of {root.ClrType.Name} ({ChildShape}).";
        }
        if (type.GetTableName() is not { } table || type.GetMappingFragments().Any() || Reads(type)
            || model.GetEntityTypes().Any(e => e != type && e.GetTableName() == table && e.GetSchema() == type.GetSchema()))
        {
            return $"{name}, a child row of {held}, is mapped to no table, split across several, read from somewhere else (a view, SQL, a function), "
                + "or shares a table with another type, where a child is "
                + $"one row of a table of its own. Fix: map it to one table of its own (ToTable(\"{Snake(navigation.Name)}\")); a value of it is a "
                + "complex type on that row.";
        }
        if (type.GetSkipNavigations().FirstOrDefault() is { } skip)
        {
            return $"{name}.{skip.Name} links {name}, a child row of {held}, to {skip.TargetEntityType.ClrType.Name} many-to-many, through a join table "
                + $"no version covers. Fix: a child refers to another aggregate by its id, {ById(skip.TargetEntityType.ClrType.Name)}.";
        }
        if (type.GetNavigations().FirstOrDefault(n => n != navigation.Inverse) is { } away)
        {
            var to = away.TargetEntityType.ClrType.Name;
            return $"{name}.{away.Name} navigates from {name}, a child row of {held}, to {to}: a child navigates to nothing but its root, so a row "
                    + $"below a child (a grandchild) or beside it isn't part of what {root.ClrType.Name}'s version covers. Fix: a value of the child is a "
                    + $"complex type on its row; a row of its own is a child of {root.ClrType.Name} ({ChildShape}); another aggregate is referred to "
                    + $"by its id, {ById(to)}.";
        }
        if (model.GetEntityTypes().SelectMany(e => e.GetNavigations().Cast<INavigationBase>().Concat(e.GetSkipNavigations()))
                .FirstOrDefault(n => n.TargetEntityType == type && n != navigation) is { } toward)
        {
            return $"{toward.DeclaringEntityType.ClrType.Name}.{toward.Name} navigates to {name}, a child row of {held}: a part is reached only through "
                + $"its root, whose version covers it. Fix: refer to the aggregate by its root's id, {ById(root.ClrType.Name)}; a part others "
                + $"must reach on its own is an aggregate of its own.";
        }
        if (model.GetEntityTypes().SelectMany(e => e.GetForeignKeys()).FirstOrDefault(k => k.PrincipalEntityType == type) is { } holding)
        {
            return $"{holding.DeclaringEntityType.ClrType.Name} holds a key to {name}, a child row of {held}: a part has no identity outside its "
                + $"aggregate, and a row keyed below it (a grandchild) isn't one a version covers. Fix: refer to the aggregate by its root's id, "
                + $"{ById(root.ClrType.Name)}; what's below a child is a value on its row, or a child of {root.ClrType.Name}.";
        }
        if (type.FindPrimaryKey()?.Properties is not [_])
        {
            return $"{name}, a child row of {held}, is keyed by more than one column, where a child's key is its identity within the aggregate, held by "
                + $"one column. Fix: key it by one id (Guid Id, from context.NewId()); what's unique within the root is a unique index "
                + $"(HasIndex(x => new {{ x.{root.ClrType.Name}Id, x.Name }}).IsUnique()).";
        }
        if (!parent.IsRequired || parent.DeleteBehavior != DeleteBehavior.Cascade || !parent.PrincipalKey.IsPrimaryKey())
        {
            return $"{name}, a child row of {held}, is held by a key to {root.ClrType.Name} that's optional, isn't deleted with it, or isn't its primary "
                + $"key ({parent.DeleteBehavior}{(parent.IsRequired ? "" : ", optional")}), so a child could outlive its root or be taken out of "
                + $"{navigation.Name} and left behind. Fix: a required key to the root's id, deleted with it (EF's default for a required key): "
                + $"HasMany(x => x.{navigation.Name}).WithOne().HasForeignKey(c => c.{root.ClrType.Name}Id).IsRequired(), so a child taken out "
                + "of the collection is deleted.";
        }
        if (!navigation.IsEagerLoaded)
        {
            return $"{held} isn't loaded with {root.ClrType.Name}, so a root could be changed over some of its children as if they were all of them. "
                + $"Fix: leave it auto-included, as configurationBuilder.AddLeveeConventions() maps it (no AutoInclude(false)); an aggregate always "
                + "loads whole.";
        }
        return Reaching(type, parent);
    }

    /// <summary>
    /// An entity deleted with a root that the root doesn't hold: a child row written without the collection, so nothing holds
    /// it to the root's version.
    /// </summary>
    private string? Stray(IModel model) =>
        model.GetEntityTypes().Where(e => !Aggregates.IsRoot(e) && !_parts.ContainsKey(e)).OrderBy(e => e.Name, StringComparer.Ordinal)
            .SelectMany(e => e.GetForeignKeys().Where(k => Aggregates.IsRoot(k.PrincipalEntityType) && k.DeleteBehavior == DeleteBehavior.Cascade))
            .Select(k => $"{k.DeclaringEntityType.ClrType.Name} is deleted with {k.PrincipalEntityType.ClrType.Name} (a cascade key) but isn't one of "
                + $"its child rows: {k.PrincipalEntityType.ClrType.Name} doesn't hold it in a collection, so a change to it is no change of the root "
                + $"and no version covers it. Fix: if it's part of the aggregate, hold it from the root ({ChildShape}); if it's an aggregate of its own, "
                + $"make it an IAggregateRoot and refer to the other by its id, {ById(k.PrincipalEntityType.ClrType.Name)}.")
            .FirstOrDefault();

    private static string Snake(string name) =>
        string.Concat(name.Select((c, i) => char.IsUpper(c) && i > 0 ? $"_{char.ToLowerInvariant(c)}" : $"{char.ToLowerInvariant(c)}"));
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
internal sealed class Aggregates : SaveChangesInterceptor, IMaterializationInterceptor, IQueryExpressionInterceptor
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
        /// What the save running now writes, as EF began writing it: its roots, and its child rows with what the save does to
        /// each; null outside a save. While it's set, the tracker's roots and children move only as EF accepts what it wrote.
        /// </summary>
        public Dictionary<object, Seen>? Writing { get; set; }

        public Dictionary<object, EntityState>? WritingParts { get; set; }

        /// <summary>Every aggregate this unit's saves wrote, once each: what its audit names.</summary>
        public HashSet<AuditedAggregate> Written { get; } = [];

        /// <summary>The child rows the save running now writes, as it began writing them; null outside a save.</summary>
        public List<PartWrite>? Saving { get; set; }

        /// <summary>Every child row this unit's saves wrote, in order, each under its root: what its audit keeps of them.</summary>
        public List<AuditedPart> PartsWritten { get; } = [];

        /// <summary>
        /// The child rows tracked as a query read them, or as this unit's own save wrote them: what their tracked values
        /// are known to be the store's. One the tracker took otherwise (attached, updated, given a state by hand, taken again
        /// after the tracker was cleared) isn't.
        /// </summary>
        public HashSet<object> Loaded { get; } = new(ReferenceEqualityComparer.Instance);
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
    /// doesn't, so it's no write. A root whose children alone changed is <paramref name="Touched"/>: written before EF writes,
    /// and left unchanged in the tracker, so EF doesn't write it again.
    /// </summary>
    private sealed record Seen(EntityEntry Entry, Identity Identity, EntityState State, uint Version, bool Touched)
    {
        public bool Wrote => Touched || State is EntityState.Added or EntityState.Deleted || !Equals(Token(Entry).CurrentValue, Version);
    }

    /// <summary>EF accepting what a save wrote: the one move a root or a child makes while the save writes.</summary>
    private static bool Accepted(EntityState saved, EntityState from, EntityState to) =>
        (saved, from, to) is (EntityState.Added, EntityState.Added, EntityState.Unchanged)
            or (EntityState.Modified, EntityState.Modified, EntityState.Unchanged)
            or (EntityState.Deleted, EntityState.Deleted, EntityState.Detached);

    private static bool IsPart(EntityEntry entry) => AggregateLanguage.Of(entry.Context.Model).PartOf(entry.Metadata) is not null;

    /// <summary>
    /// A child row as a save began writing it: under which root, what the save does to it, and each column it writes (by its
    /// path: a complex type's member as <c>Detail.Rank</c>) from what to what. What the store makes as it writes (a generated
    /// key, a default) is read as the save ends, before any callback of the app's after it.
    /// </summary>
    private sealed record PartWrite(EntityEntry Entry, Part Part, EntityEntry Root, EntityState State, IReadOnlyList<(string Path, PropertyEntry Column)> Changed,
        Dictionary<string, object?> Before, Dictionary<string, object?> After)
    {
        /// <summary>The child's key as stored: its own until the store makes it, as an identity does on insert.</summary>
        public object? Id { get; set; }
    }

    private static PartWrite Writing(EntityEntry child, Part part, EntityEntry root)
    {
        var columns = Columns(child).Where(c => child.State != EntityState.Modified
            || (c.Column.IsModified && c.Column.Metadata.GetAfterSaveBehavior() == PropertySaveBehavior.Save)).ToList();
        var before = child.State == EntityState.Added ? [] : columns.ToDictionary(c => c.Path, c => Kept(c.Column.Metadata, c.Column.OriginalValue));
        var after = child.State == EntityState.Deleted ? [] : columns.Where(c => c.Column.Metadata.ValueGenerated == ValueGenerated.Never)
            .ToDictionary(c => c.Path, c => Kept(c.Column.Metadata, c.Column.CurrentValue));
        var key = child.Property(part.Key.Name);
        return new(child, part, root, child.State, columns, before, after)
        {
            Id = Kept(part.Key, child.State == EntityState.Deleted ? key.OriginalValue : key.CurrentValue),
        };
    }

    /// <summary>Every column of a child row: its own properties, and each member of a complex type on it, by path.</summary>
    private static IEnumerable<(string Path, PropertyEntry Column)> Columns(EntityEntry entry) =>
        entry.Properties.Select(p => (p.Metadata.Name, p)).Concat(entry.ComplexProperties.SelectMany(c => Columns(c, c.Metadata.Name)));

    private static IEnumerable<(string Path, PropertyEntry Column)> Columns(ComplexPropertyEntry complex, string path) =>
        complex.Properties.Select(p => ($"{path}.{p.Metadata.Name}", p))
            .Concat(complex.ComplexProperties.SelectMany(c => Columns(c, $"{path}.{c.Metadata.Name}")));

    /// <summary>What the store made as the save wrote: read where EF put it, as the save ends.</summary>
    private static void Generated(PartWrite write)
    {
        if (write.State == EntityState.Deleted)
        {
            return;
        }
        if (write.State == EntityState.Added && write.Part.Key.ValueGenerated != ValueGenerated.Never)
        {
            write.Id = Kept(write.Part.Key, write.Entry.Property(write.Part.Key.Name).CurrentValue);
        }
        foreach (var (path, column) in write.Changed.Where(c => c.Column.Metadata.ValueGenerated != ValueGenerated.Never))
        {
            write.After[path] = Kept(column.Metadata, column.CurrentValue);
        }
    }

    /// <summary>A value as the audit keeps it: as stored, or its marker when it's a secret or personal.</summary>
    private static object? Kept(IProperty property, object? value) =>
        LeveeJson.Redaction(property.PropertyInfo, property.DeclaringType.ClrType) is { } marker ? marker
        : value is not null && property.GetTypeMapping().Converter is { } converter ? converter.ConvertToProvider(value)
        : value;

    private static AuditedPart? Audited(PartWrite write)
    {
        if (AuditedAggregate.Of(write.Root) is not { } root)
        {
            return null;
        }
        var changes = new System.Text.Json.Nodes.JsonObject();
        foreach (var (path, _) in write.Changed)
        {
            var change = new System.Text.Json.Nodes.JsonObject();
            if (write.State != EntityState.Added)
            {
                change["from"] = System.Text.Json.JsonSerializer.SerializeToNode(write.Before[path]);
            }
            if (write.State != EntityState.Deleted)
            {
                change["to"] = System.Text.Json.JsonSerializer.SerializeToNode(write.After.GetValueOrDefault(path));
            }
            changes[path] = change;
        }
        return new(root, AuditedAggregate.RelationOf(write.Part.Type), write.Id switch
        {
            Guid guid => guid.ToString("D"),
            var id => Convert.ToString(id, CultureInfo.InvariantCulture) ?? "",
        }, write.State switch { EntityState.Added => "added", EntityState.Deleted => "removed", _ => "changed" }, changes.ToJsonString());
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
            if (unit.Writing is not null && (IsRoot(e.Entry.Metadata) || IsPart(e.Entry)))
            {
                Moved(unit, e.Entry, "began tracking");
            }
            if (IsPart(e.Entry))
            {
                // A child the tracker took from a query is as the store holds it; one attached by hand is what its code says.
                if (e.FromQuery)
                {
                    unit.Loaded.Add(e.Entry.Entity);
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
        // What EF writes is the entity the query yields; one it yields through a projection can't be told here, so it's refused.
        if (call.Arguments[0].Type.GetGenericArguments() is not [var element] || db.Model.FindEntityType(element) is not { } type)
        {
            throw new InvalidOperationException(
                $"{call.Method.Name} writes set-based through a projection ({call.Arguments[0].Type.Name}), so which table it writes, and whether it's an "
                + "aggregate's child rows that no version would cover, can't be told. Fix: run it over the entity's own query "
                + "(db.Set<Note>().Where(n => ...).ExecuteUpdateAsync(...)), or load the aggregate and change it through its root.");
        }
        if (AggregateLanguage.Of(db.Model).PartOf(type) is { } part)
        {
            throw new InvalidOperationException(
                $"{call.Method.Name} writes {part.Type.ClrType.Name} rows of {part.Root.ClrType.Name}'s aggregate set-based, past the unit of work, so "
                + $"{part.Root.ClrType.Name}'s version doesn't move and an edit held to it would commit over the change. Fix: load the "
                + $"{part.Root.ClrType.Name} through its repository and change its {part.Navigation.Name} through its own methods.");
        }
        return queryExpression;
    }

    /// <summary>Every aggregate the unit of work's saves have written so far.</summary>
    public static IReadOnlyCollection<AuditedAggregate> Written(DbContext db) => UnitOf(db).Written;

    /// <summary>Every child row the unit of work's saves have written so far, each under its root.</summary>
    public static IReadOnlyList<AuditedPart> PartsWritten(DbContext db) => UnitOf(db).PartsWritten;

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
            List<PartWrite> parts;
            try
            {
                await db.SaveChangesAsync(ct);
                // A save a callback made inside this one, refused and caught there, fails this one too; so does a root a callback moved.
                unit.Failure?.Throw();
                written = [.. (unit.Writing ?? []).Values.Where(w => w.Wrote)];
                parts = unit.Saving ?? [];
            }
            finally
            {
                unit.Ticket = false;
                unit.Writing = null;
                unit.WritingParts = null;
                unit.Saving = null;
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
                }
            }
            unit.PartsWritten.AddRange(parts.Select(Audited).OfType<AuditedPart>());
            // What this unit wrote is as the store holds it, so a later save of it is from known values.
            foreach (var part in parts.Where(p => p.State != EntityState.Deleted && p.Entry.State != EntityState.Detached))
            {
                unit.Loaded.Add(part.Entry.Entity);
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

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        Saved(eventData.Context);
        return result;
    }

    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        Saved(eventData.Context);
        return ValueTask.FromResult(result);
    }

    /// <summary>As EF finishes writing, before the context's own <c>SavedChanges</c> callbacks: what the store made for each child row.</summary>
    private static void Saved(DbContext? db)
    {
        if (db is not null && Units.TryGetValue(db, out var unit) && unit.Saving is { } saving)
        {
            foreach (var write in saving)
            {
                Generated(write);
            }
        }
    }

    /// <summary>
    /// As the unit of work's save begins writing, after the context's own <c>SavingChanges</c> callbacks and every save
    /// interceptor before Levee's (one after is refused at start): what it writes from here is what it holds now, so the
    /// named root is judged and held, and the roots it writes are taken, at this one point: each root changed, and each
    /// root of a child row added, changed or deleted. Each is written or locked at its version before EF writes anything
    /// (<see cref="LockAsync"/>), so a stale aggregate is refused before any of its rows is touched. A save another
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
                throw new InvalidOperationException(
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
            List<EntityEntry> changed;
            List<EntityEntry> parts;
            List<EntityEntry> children;
            HashSet<object> touched = new(ReferenceEqualityComparer.Instance);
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
                children = [.. entries.Where(e => language.PartOf(e.Metadata) is not null)];
                parts = [.. children.Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)];
                foreach (var child in parts)
                {
                    var part = language.PartOf(child.Metadata)!;
                    var root = RootOf(child, part, roots);
                    // A root EF won't write (unchanged, or changed only where it writes nothing) is written by the unit of work.
                    if (root.State == EntityState.Unchanged || (root.State == EntityState.Modified && !Writes(root)))
                    {
                        touched.Add(root.Entity);
                    }
                    saving.Add(Writing(child, part, root));
                }
                changed = [.. roots.Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted || touched.Contains(e.Entity))];
            }
            finally
            {
                tracker.AutoDetectChangesEnabled = detects;
            }
            if (unit.Named is not null)
            {
                HoldWrites(unit, changed);
            }
            await LockAsync(db, unit, changed, touched, children, async, ct);
            unit.Writing = changed.Select(r => new Seen(r, Identity.Of(r), r.State, (uint)Token(r).OriginalValue!, touched.Contains(r.Entity)))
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

    /// <summary>Whether EF's save sends an update of a changed root: a column it writes after an insert, or a complex value on its row.</summary>
    private static bool Writes(EntityEntry root) =>
        root.Properties.Any(p => p.IsModified && p.Metadata.GetAfterSaveBehavior() == PropertySaveBehavior.Save)
        || root.ComplexProperties.Any(c => c.IsModified) || root.ComplexCollections.Any(c => c.IsModified);

    /// <summary>
    /// The root a changed child row belongs to, which must be tracked, so it's written with its version: a child changed
    /// apart from its root is refused, and so is one moved to another root, before anything is written.
    /// </summary>
    private static EntityEntry RootOf(EntityEntry child, Part part, List<EntityEntry> roots)
    {
        var principal = part.Parent.PrincipalKey.Properties;
        var key = part.Parent.Properties.Select(p => child.State == EntityState.Deleted ? child.Property(p.Name).OriginalValue : child.Property(p.Name).CurrentValue).ToArray();
        if (child.State == EntityState.Modified
            && part.Parent.Properties.Select((p, i) => !principal[i].GetKeyValueComparer().Equals(child.Property(p.Name).OriginalValue, key[i])).Any(moved => moved))
        {
            var (name, root) = (part.Type.ClrType.Name, part.Root.ClrType.Name);
            throw new InvalidOperationException(
                $"A {name} was moved from one {root} to another (its key to {root} changed), but a child row belongs to the root it was made under: "
                + $"each {root}'s version covers its own {part.Navigation.Name}, and a row that changes hands is a change of two aggregates no one rule "
                + $"holds. Fix: remove it from the {root} it's in (which deletes it) and add a new {name} to the other, each through the root's own "
                + "method; what the two have in common is a value copied into the new one.");
        }
        return roots.FirstOrDefault(r => r.Metadata == part.Root
                && principal.Select((p, i) => p.GetKeyValueComparer().Equals(r.Property(p.Name).CurrentValue, key[i])).All(e => e))
            ?? throw new InvalidOperationException(
                $"A {part.Type.ClrType.Name} was {child.State switch { EntityState.Added => "added", EntityState.Deleted => "removed", _ => "changed" }} "
                    + $"apart from its {part.Root.ClrType.Name}, which the unit of work doesn't hold, so no version covers the change. Fix: load the "
                    + $"{part.Root.ClrType.Name} through its repository (its {part.Navigation.Name} load with it) and change the {part.Type.ClrType.Name} "
                    + "through the root's own method.");
    }

    /// <summary>
    /// Before EF writes: each root the save writes, in one order (its table, then its key as stored), so two saves over the
    /// same aggregates never wait on each other in turn; across a transaction's saves, roots an earlier one took stay taken,
    /// and a wait the store finds circular is answered as contention, to be tried again. Each is written or locked at the
    /// version it was read at (or the one a versioned operation names). A root EF won't write is written here, once (its
    /// touch column set to itself: no value changes, its version moves), and its new version carried back, so EF neither
    /// writes it again nor finds it moved; one EF writes itself is locked, so its children are never written before it's
    /// held. Any root not at its version is stale, and the save writes nothing. A root written with children is then checked
    /// as loaded whole.
    /// </summary>
    private static async Task LockAsync(DbContext db, Unit unit, List<EntityEntry> roots, HashSet<object> touched, List<EntityEntry> children, bool async,
        CancellationToken ct)
    {
        var language = AggregateLanguage.Of(db.Model);
        var sql = db.GetService<ISqlGenerationHelper>();
        foreach (var root in roots.Where(r => r.State != EntityState.Added).Order(Comparer<EntityEntry>.Create(Order)))
        {
            var touch = touched.Contains(root.Entity);
            var table = TableOf(root.Metadata);
            var keys = root.Metadata.FindPrimaryKey()!.Properties;
            var where = string.Join(" and ", keys.Select((k, i) => $"{sql.DelimitIdentifier(k.GetColumnName(table)!)} = @k{i}"));
            var name = sql.DelimitIdentifier(table.Name, table.Schema);
            var token = Token(root);
            var column = touch ? sql.DelimitIdentifier(language.TouchOf(root.Metadata).GetColumnName(table)!) : null;
            await using var command = Command(db, touch
                ? $"update {name} set {column} = {column} where {where} and xmin = @version::xid returning xmin::text"
                : $"select xmin::text from {name} where {where} and xmin = @version::xid for update",
                keys.Select(k => (k, root.Property(k.Name).CurrentValue)));
            var version = command.CreateParameter();
            version.ParameterName = "version";
            version.Value = ((uint)token.OriginalValue!).ToString(CultureInfo.InvariantCulture);
            command.Parameters.Add(version);
            if ((async ? await command.ExecuteScalarAsync(ct) : command.ExecuteScalar()) is not string written)
            {
                throw new DbUpdateConcurrencyException(
                    $"{root.Metadata.ClrType.Name} changed since it was read, or isn't this scope's: its aggregate's change wasn't written.");
            }
            if (touch)
            {
                token.OriginalValue = token.CurrentValue = uint.Parse(written, CultureInfo.InvariantCulture);
                token.IsModified = false;
            }
        }
        await WholeAsync(db, unit, roots.Where(r => r.State is EntityState.Modified or EntityState.Deleted || touched.Contains(r.Entity)).ToList(),
            children, async, ct);
    }

    /// <summary>
    /// The children of each root the save writes, as the store holds them under the roots' locks, against the ones the
    /// context tracks under each: the same rows, each tracked as a query read it (or as this unit wrote it). A root deleted
    /// is checked too, since the store deletes every child it holds. One query per child type, every root of it at once.
    /// Otherwise the root was loaded without some of them (a filtered or partial include, a child read apart and attached, a
    /// state given by hand), and what it decided, and what the audit says each child was, wasn't the store's.
    /// </summary>
    private static async Task WholeAsync(DbContext db, Unit unit, List<EntityEntry> roots, List<EntityEntry> children, bool async, CancellationToken ct)
    {
        var language = AggregateLanguage.Of(db.Model);
        var sql = db.GetService<ISqlGenerationHelper>();
        foreach (var group in roots.GroupBy(r => r.Metadata))
        {
            var rootKey = group.Key.FindPrimaryKey()!.Properties[0];
            var rootComparer = rootKey.GetKeyValueComparer();
            var written = new HashSet<object>(group.Select(r => r.Property(rootKey.Name).CurrentValue!), rootComparer);
            foreach (var part in language.PartsOf(group.Key))
            {
                var key = part.Key;
                var parent = part.Parent.Properties[0];
                var keyComparer = key.GetKeyValueComparer();
                var tracked = new Dictionary<object, HashSet<object>>(rootComparer);
                foreach (var child in children.Where(c => c.Metadata == part.Type && c.State != EntityState.Added))
                {
                    var under = child.Property(parent.Name).OriginalValue!;
                    if (!written.Contains(under))
                    {
                        continue;
                    }
                    if (!unit.Loaded.Contains(child.Entity))
                    {
                        throw Unloaded(group.Key, part, "a child read apart and attached, or given a state by hand");
                    }
                    (tracked.TryGetValue(under, out var set) ? set : tracked[under] = new(keyComparer)).Add(child.Property(key.Name).OriginalValue!);
                }
                var table = TableOf(part.Type);
                var rootConverter = rootKey.GetTypeMapping().Converter;
                var ids = group.Select(r => r.Property(rootKey.Name).CurrentValue).Select(v => rootConverter is null ? v : rootConverter.ConvertToProvider(v)).ToList();
                var array = Array.CreateInstance(rootConverter?.ProviderClrType ?? Nullable.GetUnderlyingType(rootKey.ClrType) ?? rootKey.ClrType, ids.Count);
                for (var i = 0; i < ids.Count; i++)
                {
                    array.SetValue(ids[i], i);
                }
                await using var command = Command(db,
                    $"select {sql.DelimitIdentifier(parent.GetColumnName(table)!)}, {sql.DelimitIdentifier(key.GetColumnName(table)!)} "
                    + $"from {sql.DelimitIdentifier(table.Name, table.Schema)} where {sql.DelimitIdentifier(parent.GetColumnName(table)!)} = any(@roots)", []);
                command.Parameters.Add(new Npgsql.NpgsqlParameter("roots", array));
                var (parentConverter, keyConverter) = (parent.GetTypeMapping().Converter, key.GetTypeMapping().Converter);
                var stored = new Dictionary<object, HashSet<object>>(rootComparer);
                await using (var reader = async ? await command.ExecuteReaderAsync(ct) : command.ExecuteReader())
                {
                    while (async ? await reader.ReadAsync(ct) : reader.Read())
                    {
                        var (under, id) = (reader.GetValue(0), reader.GetValue(1));
                        under = parentConverter is null ? under : parentConverter.ConvertFromProvider(under)!;
                        (stored.TryGetValue(under, out var set) ? set : stored[under] = new(keyComparer))
                            .Add((keyConverter is null ? id : keyConverter.ConvertFromProvider(id))!);
                    }
                }
                foreach (var root in group)
                {
                    var id = root.Property(rootKey.Name).CurrentValue!;
                    var (have, want) = (tracked.GetValueOrDefault(id) ?? [], stored.GetValueOrDefault(id) ?? []);
                    if (!have.SetEquals(want))
                    {
                        throw Unloaded(group.Key, part, $"{want.Count(w => !have.Contains(w))} of its rows not loaded, {have.Count(h => !want.Contains(h))} tracked that aren't its");
                    }
                }
            }
        }
    }

    private static InvalidOperationException Unloaded(IEntityType root, Part part, string how)
    {
        var (name, child) = (root.ClrType.Name, part.Type.ClrType.Name);
        return new InvalidOperationException(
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

    /// <summary>The order every save takes its roots in: by table, then by key as stored, compared as its type orders it (text ordinally).</summary>
    private static int Order(EntityEntry left, EntityEntry right)
    {
        var (l, r) = (TableOf(left.Metadata), TableOf(right.Metadata));
        var table = string.CompareOrdinal(l.Schema, r.Schema) is var schema and not 0 ? schema : string.CompareOrdinal(l.Name, r.Name);
        if (table != 0)
        {
            return table;
        }
        foreach (var key in left.Metadata.FindPrimaryKey()!.Properties)
        {
            static object? Stored(IProperty key, object? value) =>
                value is not null && key.GetTypeMapping().Converter is { } converter ? converter.ConvertToProvider(value) : value;
            var order = AggregateLanguage.Compare(Stored(key, left.Property(key.Name).CurrentValue), Stored(key, right.Property(key.Name).CurrentValue));
            if (order != 0)
            {
                return order;
            }
        }
        return 0;
    }

    /// <summary>A root or a child a callback tracked or moved while the save wrote: what it wrote can't be told, so the unit fails.</summary>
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

    /// <summary>The aggregates a write saved, each with the child rows it wrote under it, in the order it wrote them.</summary>
    public static string Json(IEnumerable<AuditedAggregate> aggregates, IReadOnlyList<AuditedPart> parts) =>
        new System.Text.Json.Nodes.JsonArray([.. aggregates.Select(a => new System.Text.Json.Nodes.JsonObject
        {
            ["relation"] = a.Relation,
            ["id"] = a.Id,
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
