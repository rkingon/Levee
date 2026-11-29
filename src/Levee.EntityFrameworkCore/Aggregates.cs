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
        var versioned = new List<IConventionEntityType>();
        foreach (var root in modelBuilder.Metadata.GetEntityTypes().Where(e => Aggregates.IsRoot(e) && e.BaseType is null).ToList())
        {
            versioned.Add(root);
            foreach (var children in root.GetNavigations().Where(n => n.IsCollection && !n.TargetEntityType.IsOwned() && !Aggregates.IsRoot(n.TargetEntityType)))
            {
                children.Builder.AutoInclude(true, fromDataAnnotation: true);
                // A child's id is the app's (context.NewId()): left to EF's convention for a Guid key, a new child with its id set
                // would be taken for one already written.
                if (children.TargetEntityType.FindPrimaryKey()?.Properties is [{ ClrType: var id } key] && (id == typeof(Guid) || key.GetValueConverter()?.ProviderClrType == typeof(Guid)))
                {
                    key.Builder.ValueGenerated(ValueGenerated.Never, fromDataAnnotation: true);
                }
                versioned.Add(children.TargetEntityType);
            }
        }
        // A child row's version is its own row's xmin too: what says, under its root's lock, whether it's the one this operation read.
        foreach (var type in versioned.Distinct())
        {
            if (type.GetProperties().Any(p => Aggregates.IsVersion(p, p.GetColumnName())))
            {
                continue;
            }
            var declared = type.ClrType.GetProperty(Aggregates.VersionName);
            var version = declared?.PropertyType == typeof(uint)
                ? type.Builder.Property(declared)
                : type.Builder.Property(typeof(uint), "xmin");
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

    private readonly Dictionary<IEntityType, string> _touches = [];

    private AggregateLanguage(IModel model) => Refusal = Find(model);

    public static AggregateLanguage Of(IModel model) => Languages.GetValue(model, m => new(m));

    /// <summary>What in the model's aggregates one row's version can't cover, with the fix; null when it covers them all.</summary>
    public static string? Problem(IModel model) => Of(model).Refusal;

    public string? Refusal { get; }

    /// <summary>The part an entity type is, or null for a root or an entity in no aggregate.</summary>
    public Part? PartOf(IReadOnlyEntityType type) => type is IEntityType entity && _parts.TryGetValue(entity, out var part) ? part : null;

    /// <summary>Whether any root of the model holds child rows: what decides whether Levee's child-row machinery runs at all.</summary>
    public bool HoldsChildren => _parts.Count > 0;

    public IEnumerable<Part> PartsOf(IEntityType root) => _parts.Values.Where(p => p.Root == root).OrderBy(p => p.Navigation.Name, StringComparer.Ordinal);

    /// <summary>The column a root with children is written by when EF didn't: one it may set to itself.</summary>
    public string TouchOf(IEntityType root) => _touches[root];

    /// <summary>The keys a root holding children, and its children, are stored as: what every save orders, reads and compares alike.</summary>
    private static bool Keyed(IProperty key) =>
        (key.GetTypeMapping().Converter?.ProviderClrType ?? key.ClrType) is var stored
        && (stored == typeof(Guid) || stored == typeof(int) || stored == typeof(long) || stored == typeof(string));

    private static string KeyFix(string type) =>
        $"Fix: key {type} by a Guid (from context.NewId()), a number or text, or a typed id over one (public readonly record struct {type}Id(Guid Value), "
        + $"its key mapped with HasConversion(id => id.Value, value => new {type}Id(value))).";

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
        if (Marked(root.FindPrimaryKey()?.Properties) is { } marked)
        {
            return MarkedKey(name, marked);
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

    /// <summary>A key marked secret or personal: the audit names an aggregate and a child row by their keys, which no mark can redact there.</summary>
    private static IProperty? Marked(IReadOnlyList<IProperty>? key) =>
        key?.FirstOrDefault(k => LeveeJson.Redaction(k.PropertyInfo, k.DeclaringType.ClrType) is not null);

    private static string MarkedKey(string type, IProperty key) =>
        $"{type}'s key {key.Name} is marked secret or personal, but the audit names every row it writes by its key, in the clear, append-only. Fix: a "
        + $"key is an identity, not personal data: key {type} by an id of its own (Guid Id, from context.NewId()) and keep the personal value in a "
        + "column of its own, marked there.";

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
            if (!Keyed(key))
            {
                return $"{name} holds child rows ({navigation.Name}) but is keyed by {key.ClrType.Name}, where a root holding children is keyed as every "
                    + "save orders and reads it alike. " + KeyFix(name);
            }
            // Its children's changes are kept under the root's name in the audit, which names a root by a uuid or integer key alone.
            if (AuditedAggregate.Keyed(root) is null)
            {
                return $"{name} holds child rows ({navigation.Name}) but is keyed by a {AuditedAggregate.StoreType(key)} column, where the audit names a "
                    + "root holding children by a uuid or integer key: its children's changes would be kept under no aggregate. Fix: key "
                    + $"{name} by a Guid (from context.NewId()) or an integer, stored as one, or a typed id over one (public readonly record struct "
                    + $"{name}Id(Guid Value), its key mapped with HasConversion(id => id.Value, value => new {name}Id(value))); a natural key "
                    + "is a unique index beside it.";
            }
            var table = Aggregates.TableOf(root);
            if (!_touches.ContainsKey(root))
            {
                // Written to itself when EF didn't: a column no one but the app sets (its own, a complex value's, a JSON column), the key
                // itself only when it's the app's.
                IEnumerable<string?> Own(ITypeBase type) =>
                    type.GetProperties().Where(p => !p.IsKey() && !p.IsConcurrencyToken && p.ValueGenerated == ValueGenerated.Never).Select(p => p.GetColumnName(table))
                        .Concat(type.GetComplexProperties().SelectMany(c => c.ComplexType.GetContainerColumnName() is { } json ? [json] : Own(c.ComplexType)));
                var touch = Own(root).FirstOrDefault(c => c is not null)
                    ?? (key.ValueGenerated == ValueGenerated.Never ? key.GetColumnName(table) : null);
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
        static IEnumerable<IComplexProperty> Nested(ITypeBase owner) => owner.GetComplexProperties().SelectMany(c => Nested(c.ComplexType).Prepend(c));
        if (Nested(type).FirstOrDefault(c => c.IsCollection || c.IsNullable || c.ComplexType.GetContainerColumnName() is not null) is { } complex)
        {
            return $"{complex.DeclaringType.ClrType.Name}.{complex.Name}, on {name}, a child row of {held}, is a complex type kept in JSON or one that may be absent, where a child's "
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
        if (!type.GetProperties().Any(p => Aggregates.IsVersion(p, p.GetColumnName(Aggregates.TableOf(type)))))
        {
            return $"{name}, a child row of {held}, has no version, Postgres's xmin, which says under its root's lock whether it's the row this "
                + "operation read. Fix: leave it to configurationBuilder.AddLeveeConventions(), which maps it as every root's is (declare "
                + "uint Version { get; private set; } on it to read it), and rename no column to xmin.";
        }
        if (Marked([part.Key]) is { } marked)
        {
            return MarkedKey(name, marked);
        }
        if (!Keyed(part.Key))
        {
            return $"{name}, a child row of {held}, is keyed by {part.Key.ClrType.Name}, where a child is keyed as every save reads and compares it "
                + "alike. " + KeyFix(name);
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
        /// The columns read from the store for it: of a row changed, every recorded one, a marked one as a digest the store makes
        /// (whether it changed is all the audit needs of it); of one added or removed, the unmarked ones, a marked one's marker
        /// being all it keeps.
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
            // a marked column by its digest, the same whenever its value is.
            if (write.State == EntityState.Modified && string.Equals(before, after, StringComparison.Ordinal))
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
            List<Seen> saved;
            List<PartWrite> parts;
            List<Locked> holding;
            try
            {
                await db.SaveChangesAsync(ct);
                // A save a callback made inside this one, refused and caught there, fails this one too; so does a root a callback moved.
                unit.Failure?.Throw();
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
            await ReadBackAsync(db, parts, ct);
            Refresh(db, unit, saved.Select(w => w.Entry));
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
            var rows = await StoredAsync(db, part, part.Key, group.Select(p => p.Entry.Property(part.Key.Name).CurrentValue),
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
                var stored = await StoredAsync(db, part, parent, group.Select(r => r.Property(rootKey.Name).CurrentValue),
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

    /// <summary>
    /// A child type's rows where <paramref name="by"/> (its key, or its key to the root) is one of <paramref name="values"/>:
    /// each one's key and version, and for each row named in <paramref name="read"/>, the columns named with it, each as
    /// Postgres renders it in JSON (<c>to_jsonb</c>: an enum's label, an interval's own fields, an array's nulls, a map's
    /// pairs; a <c>json</c> column's text as it's kept, which <c>jsonb</c> would rewrite), keyed by the child's key as stored.
    /// A marked column's value is never selected, only an md5 of its rendering, to tell whether it changed.
    /// </summary>
    private static async Task<Dictionary<object, (string Version, string Id, object By, IReadOnlyDictionary<Column, string?> Columns)>> StoredAsync(DbContext db,
        Part part, IProperty by, IEnumerable<object?> values, IEnumerable<(object? Key, IReadOnlyList<Column> Columns)> read, bool async, CancellationToken ct)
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
            return column.Marked ? $"md5({rendered})" : rendered;
        }
        await using var command = Command(db,
            $"select {key}, xmin::text, to_jsonb({key})::text, {sql.DelimitIdentifier(by.GetColumnName(table)!)}{string.Concat(selected.Select((c, i) => $", case when {key} = any(@read{i}) then {Render(c)} end"))} "
            + $"from {sql.DelimitIdentifier(table.Name, table.Schema)} where {sql.DelimitIdentifier(by.GetColumnName(table)!)} = any(@values)", []);
        command.Parameters.Add(new Npgsql.NpgsqlParameter("values", Stored(by, values)));
        var reads = new List<HashSet<object>>();
        for (var i = 0; i < selected.Count; i++)
        {
            command.Parameters.Add(new Npgsql.NpgsqlParameter($"read{i}", Stored(part.Key, wanted[selected[i]])));
            reads.Add(wanted[selected[i]].Select(k => Normal(part.Key, Stored(part.Key, k))).ToHashSet());
        }
        var rows = new Dictionary<object, (string, string, object, IReadOnlyDictionary<Column, string?>)>();
        await using var reader = async ? await command.ExecuteReaderAsync(ct) : command.ExecuteReader();
        while (async ? await reader.ReadAsync(ct) : reader.Read())
        {
            var id = Normal(part.Key, reader.GetValue(0));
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
/// A column of a child row: one of its own properties, or a member of a complex value on it (<c>Standing.Rank</c>), with
/// every property on its path a mark (<c>[Secret]</c>, <c>[Personal]</c>) may be on.
/// </summary>
internal sealed record Column(string Path, IProperty Property, IReadOnlyList<IComplexProperty> Through)
{
    private static readonly ConditionalWeakTable<IEntityType, IReadOnlyList<Column>> Columns = [];

    public static IReadOnlyList<Column> Of(IEntityType type) => Columns.GetValue(type, t =>
    {
        var columns = new List<Column>();
        void Walk(ITypeBase owner, string prefix, IReadOnlyList<IComplexProperty> through)
        {
            columns.AddRange(owner.GetProperties().Where(p => !(p.IsConcurrencyToken && p.ClrType == typeof(uint) && p.ValueGenerated == ValueGenerated.OnAddOrUpdate))
                .Select(p => new Column(prefix + p.Name, p, through)));
            foreach (var complex in owner.GetComplexProperties())
            {
                Walk(complex.ComplexType, $"{prefix}{complex.Name}.", [.. through, complex]);
            }
        }
        Walk(t, "", []);
        return columns;
    });

    /// <summary>What the audit keeps in place of this column's value, when it or a complex value it's in is a secret or personal.</summary>
    public string? Marker => Marks.Select(m => LeveeJson.Redaction(m.Member, m.Owner)).FirstOrDefault(m => m is not null);

    public bool Marked => Marker is not null;

    /// <summary>The tracker's entry for this column of <paramref name="entry"/>'s row.</summary>
    public PropertyEntry Entry(EntityEntry entry)
    {
        if (Through is [])
        {
            return entry.Property(Property.Name);
        }
        var complex = entry.ComplexProperty(Through[0]);
        foreach (var inner in Through.Skip(1))
        {
            complex = complex.ComplexProperty(inner);
        }
        return complex.Property(Property);
    }

    /// <summary>The property itself and each complex value it's in, each with the type it's declared on.</summary>
    public IEnumerable<(System.Reflection.PropertyInfo? Member, Type Owner)> Marks =>
        Through.Select(c => (c.PropertyInfo, c.DeclaringType.ClrType)).Append((Property.PropertyInfo, Property.DeclaringType.ClrType));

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
