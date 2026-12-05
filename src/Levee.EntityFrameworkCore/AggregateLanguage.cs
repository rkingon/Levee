using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Levee.EntityFrameworkCore;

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
            ?? Stray(model) ?? SealedColumns.Problem(model);
    }

    private static string? Unsupported(IEntityType root)
    {
        var name = root.ClrType.Name;
        if (root.BaseType is not null || root.GetDerivedTypes().Any())
        {
            return AggregateChecks.RootInheritance.Format(name);
        }
        if (root.GetTableName() is null || root.GetMappingFragments().Any() || Reads(root))
        {
            return AggregateChecks.RootTable.Format(name);
        }
        if (Marked(root.FindPrimaryKey()?.Properties) is { } marked)
        {
            return AggregateChecks.MarkedKey.Format(name, marked.Name);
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
            return AggregateChecks.VersionMoved.Format(name, moved.Name, moved.GetColumnName(table), property);
        }
        return AggregateChecks.NoVersion.Format(name);
    }

    /// <summary>A type read from a view, SQL or a function beside, or instead of, its table: what it's read as isn't the row it writes.</summary>
    private static bool Reads(IEntityType type) => type.GetViewName() is not null || type.GetSqlQuery() is not null || type.GetFunctionName() is not null;

    /// <summary>A key marked secret or personal: the audit names an aggregate and a child row by their keys, which no mark can redact there.</summary>
    private static IProperty? Marked(IReadOnlyList<IProperty>? key) =>
        key?.FirstOrDefault(k => LeveeJson.Redaction(k.PropertyInfo, k.DeclaringType.ClrType) is not null);

    /// <summary>
    /// What a root navigates to: only collections of child rows of its own, one collection per child type. Every navigation it
    /// has becomes a part here, or the first that can't is refused.
    /// </summary>
    private string? Navigates(IEntityType root)
    {
        var name = root.ClrType.Name;
        if (root.GetSkipNavigations().FirstOrDefault() is { } skip)
        {
            return AggregateChecks.ManyToMany.Format(name, skip.Name, skip.TargetEntityType.ClrType.Name);
        }
        foreach (var navigation in root.GetNavigations().OrderBy(n => n.Name, StringComparer.Ordinal))
        {
            var target = navigation.TargetEntityType;
            var to = target.ClrType.Name;
            if (target.IsOwned())
            {
                return AggregateChecks.Owned.Format($"{name}.{navigation.Name}", to);
            }
            if (Aggregates.IsRoot(target))
            {
                return AggregateChecks.NavigatesToRoot.Format(name, navigation.Name, to);
            }
            if (!navigation.IsCollection)
            {
                return AggregateChecks.NavigatesToOne.Format(name, navigation.Name, to);
            }
            if (root.GetNavigations().FirstOrDefault(n => n != navigation && n.TargetEntityType == target) is { } twice)
            {
                return AggregateChecks.TwoCollections.Format(name, to, navigation.Name, twice.Name);
            }
            if (_parts.TryGetValue(target, out var other))
            {
                return AggregateChecks.SharedChild.Format(to, other.Root.ClrType.Name, other.Navigation.Name, name, navigation.Name);
            }
            if (root.FindPrimaryKey()?.Properties is not [var key])
            {
                return AggregateChecks.CompositeRootKey.Format(name, navigation.Name);
            }
            if (!Keyed(key))
            {
                return AggregateChecks.RootKeyType.Format(name, navigation.Name, key.ClrType.Name);
            }
            // Its children's changes are kept under the root's name in the audit, which names a root by a uuid or integer key alone.
            if (AuditedAggregate.Keyed(root) is null)
            {
                return AggregateChecks.RootKeyUnaudited.Format(name, navigation.Name, AuditedAggregate.StoreType(key));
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
                    return AggregateChecks.NoColumnToTouch.Format(name, navigation.Name);
                }
                _touches[root] = touch;
            }
            _parts[target] = new Part(target, root, navigation, navigation.ForeignKey);
        }
        return null;
    }

    /// <summary>
    /// A key <paramref name="dependent"/> holds whose delete writes it (EF's default for a required one is a cascade), whatever it
    /// refers to: deleting that (another aggregate, or a row a cascade reaches from one) would change this aggregate too,
    /// unseen and unversioned. A child's own key to its root is the one cascade an aggregate holds.
    /// </summary>
    private static string? Reaching(IEntityType dependent, IForeignKey? parent = null) =>
        dependent.GetForeignKeys().FirstOrDefault(k => k != parent && k.DeleteBehavior is DeleteBehavior.Cascade or DeleteBehavior.SetNull) is { } reaching
            ? AggregateChecks.Reaching.Format(dependent.ClrType.Name, reaching.PrincipalEntityType.ClrType.Name, reaching.DeleteBehavior == DeleteBehavior.Cascade ? "deletes" : "changes")
            : null;

    /// <summary>A child row in the one shape: a table of its own, one key, its root's alone, navigating nowhere but up.</summary>
    private static string? Child(IModel model, Part part)
    {
        var (type, root, navigation, parent) = (part.Type, part.Root, part.Navigation, part.Parent);
        var (name, held) = (type.ClrType.Name, $"{root.ClrType.Name}.{navigation.Name}");
        if (type.BaseType is not null || type.GetDerivedTypes().Any())
        {
            return AggregateChecks.ChildInheritance.Format(name, held);
        }
        if (type.GetNavigations().FirstOrDefault(n => n.TargetEntityType.IsOwned()) is { } owned)
        {
            return AggregateChecks.Owned.Format($"{name}.{owned.Name}", owned.TargetEntityType.ClrType.Name);
        }
        static IEnumerable<IComplexProperty> Nested(ITypeBase owner) => owner.GetComplexProperties().SelectMany(c => Nested(c.ComplexType).Prepend(c));
        if (Nested(type).FirstOrDefault(c => c.IsCollection || c.IsNullable || c.ComplexType.GetContainerColumnName() is not null) is { } complex)
        {
            return AggregateChecks.ChildComplex.Format(complex.DeclaringType.ClrType.Name, complex.Name, name, held, root.ClrType.Name);
        }
        if (type.GetTableName() is not { } table || type.GetMappingFragments().Any() || Reads(type)
            || model.GetEntityTypes().Any(e => e != type && e.GetTableName() == table && e.GetSchema() == type.GetSchema()))
        {
            return AggregateChecks.ChildTable.Format(name, held, Snake(navigation.Name));
        }
        if (type.GetSkipNavigations().FirstOrDefault() is { } skip)
        {
            return AggregateChecks.ChildManyToMany.Format(name, skip.Name, held, skip.TargetEntityType.ClrType.Name);
        }
        if (type.GetNavigations().FirstOrDefault(n => n != navigation.Inverse) is { } away)
        {
            var to = away.TargetEntityType.ClrType.Name;
            return AggregateChecks.ChildNavigatesAway.Format(name, away.Name, held, to, root.ClrType.Name);
        }
        if (model.GetEntityTypes().SelectMany(e => e.GetNavigations().Cast<INavigationBase>().Concat(e.GetSkipNavigations()))
                .FirstOrDefault(n => n.TargetEntityType == type && n != navigation) is { } toward)
        {
            return AggregateChecks.NavigatesToChild.Format(toward.DeclaringEntityType.ClrType.Name, toward.Name, name, held, root.ClrType.Name);
        }
        if (model.GetEntityTypes().SelectMany(e => e.GetForeignKeys()).FirstOrDefault(k => k.PrincipalEntityType == type) is { } holding)
        {
            return AggregateChecks.KeyToChild.Format(holding.DeclaringEntityType.ClrType.Name, name, held, root.ClrType.Name);
        }
        if (type.FindPrimaryKey()?.Properties is not [_])
        {
            return AggregateChecks.CompositeChildKey.Format(name, held, root.ClrType.Name);
        }
        if (!type.GetProperties().Any(p => Aggregates.IsVersion(p, p.GetColumnName(Aggregates.TableOf(type)))))
        {
            return AggregateChecks.ChildNoVersion.Format(name, held);
        }
        if (Marked([part.Key]) is { } marked)
        {
            return AggregateChecks.MarkedKey.Format(name, marked.Name);
        }
        if (!Keyed(part.Key))
        {
            return AggregateChecks.ChildKeyType.Format(name, held, part.Key.ClrType.Name);
        }
        if (!parent.IsRequired || parent.DeleteBehavior != DeleteBehavior.Cascade || !parent.PrincipalKey.IsPrimaryKey())
        {
            return AggregateChecks.ChildParentKey.Format(name, held, root.ClrType.Name, parent.DeleteBehavior, parent.IsRequired ? "" : ", optional", navigation.Name);
        }
        if (!navigation.IsEagerLoaded)
        {
            return AggregateChecks.NotLoaded.Format(held, root.ClrType.Name);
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
            .Select(k => AggregateChecks.Stray.Format(k.DeclaringEntityType.ClrType.Name, k.PrincipalEntityType.ClrType.Name))
            .FirstOrDefault();

    private static string Snake(string name) =>
        string.Concat(name.Select((c, i) => char.IsUpper(c) && i > 0 ? $"_{char.ToLowerInvariant(c)}" : $"{char.ToLowerInvariant(c)}"));
}
