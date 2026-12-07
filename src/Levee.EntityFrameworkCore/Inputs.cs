using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// The members of a root a value derived from it reads (its inputs), named in the model, and their fingerprint: what a write
/// held to the root it read (<see cref="IReadVersionedOperation{TId}.ReadInputs"/>) is held to, rather than every write of the root.
/// </summary>
public static class LeveeInputsExtensions
{
    /// <summary>
    /// Names <paramref name="members"/> (<c>r => new { r.Rate, r.Allowance }</c>, columns of the root's own row) as the inputs a value
    /// derived from <typeparamref name="TRoot"/> reads, under <paramref name="name"/>, unique on the root.
    /// </summary>
    public static InputsBuilder<TRoot> HasInputs<TRoot>(this EntityTypeBuilder<TRoot> root, string name, Expression<Func<TRoot, object?>> members)
        where TRoot : class, IAggregateRoot
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(members);
        if (name.Contains(':', StringComparison.Ordinal))
        {
            throw new ArgumentException(InputsChecks.NameWithColon.Format(name), nameof(name));
        }
        var key = Inputs.Annotation + name;
        if (root.Metadata.FindAnnotation(key) is not null)
        {
            throw new InvalidOperationException(InputsChecks.NamedTwice.Format(typeof(TRoot).Name, name));
        }
        root.Metadata.SetAnnotation(key, string.Join(",", Inputs.Named(members)));
        return new InputsBuilder<TRoot>(root, key);
    }

    /// <summary>
    /// The fingerprint of <paramref name="root"/>'s inputs named <paramref name="name"/>, as the store holds them at the version the
    /// root was loaded at, to carry beside its <c>Version</c> to the write held to it. Read in one statement with the root's version
    /// and its child rows': a root that moved since it was loaded is <see cref="LeveeErrors.Stale"/>, and one whose child rows
    /// named in its inputs weren't loaded whole is a bug. The root is tracked, as a query read it.
    /// </summary>
    public static Task<string> InputsOfAsync<TRoot>(this DbContext db, TRoot root, string name, CancellationToken ct)
        where TRoot : class, IAggregateRoot
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(root);
        return Aggregates.InputsOfAsync(db, db.Entry(root), name, ct);
    }
}

/// <summary>Further inputs of a root's: the columns of its child rows a derived value reads, in one of its collections.</summary>
public sealed class InputsBuilder<TRoot>
    where TRoot : class
{
    private readonly EntityTypeBuilder<TRoot> _root;
    private readonly string _key;

    internal InputsBuilder(EntityTypeBuilder<TRoot> root, string key) => (_root, _key) = (root, key);

    /// <summary>The child rows in <paramref name="parts"/>, each by its key and <paramref name="members"/>, ordered by key.</summary>
    public InputsBuilder<TRoot> WithParts<TPart>(Expression<Func<TRoot, IEnumerable<TPart>>> parts, Expression<Func<TPart, object?>> members)
    {
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(members);
        var navigation = Inputs.Named(parts).Single();
        _root.Metadata.SetAnnotation(_key, $"{_root.Metadata.FindAnnotation(_key)!.Value};{navigation}={string.Join(",", Inputs.Named(members))}");
        return this;
    }
}

/// <summary>A root's inputs as its model names them.</summary>
internal sealed record Inputs(string Name, IEntityType Root, IReadOnlyList<IProperty> Members, IReadOnlyList<(Part Part, IReadOnlyList<IProperty> Members)> Parts)
{
    public const string Annotation = "Levee:Inputs:";

    /// <summary>The members a lambda names: <c>r => r.A</c> or <c>r => new { r.A, r.B }</c>.</summary>
    public static IEnumerable<string> Named(LambdaExpression members)
    {
        var body = members.Body is UnaryExpression { NodeType: ExpressionType.Convert } convert ? convert.Operand : members.Body;
        IEnumerable<Expression> named = body is NewExpression created ? created.Arguments : [body];
        foreach (var member in named)
        {
            yield return member is MemberExpression { Expression: ParameterExpression } property
                ? property.Member.Name
                : throw new ArgumentException(InputsChecks.NotAMember.Format(members), nameof(members));
        }
    }

    /// <summary>Every root's inputs the model names, or the first one it can't hold, with the fix.</summary>
    public static (IReadOnlyList<Inputs> Found, string? Problem) Of(IModel model)
    {
        var found = new List<Inputs>();
        var language = AggregateLanguage.Of(model);
        foreach (var root in model.GetEntityTypes().Where(Aggregates.IsRoot).OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            foreach (var annotation in root.GetAnnotations().Where(a => a.Name.StartsWith(Annotation, StringComparison.Ordinal)).OrderBy(a => a.Name, StringComparer.Ordinal))
            {
                var name = annotation.Name[Annotation.Length..];
                var declared = ((string)annotation.Value!).Split(';');
                string? Unmapped(IEntityType type, IEnumerable<string> members, out List<IProperty> properties)
                {
                    properties = [];
                    foreach (var member in members)
                    {
                        if (type.FindProperty(member) is not { } property || property.IsShadowProperty() || Aggregates.IsVersion(property, property.GetColumnName())
                            || (property.GetColumnType() ?? "").EndsWith("[]", StringComparison.Ordinal))
                        {
                            return InputsChecks.Unmapped.Format(root.ClrType.Name, name, type.ClrType.Name, member);
                        }
                        properties.Add(property);
                    }
                    return null;
                }
                if (Unmapped(root, declared[0].Split(','), out var members) is { } unmapped)
                {
                    return (found, unmapped);
                }
                var parts = new List<(Part, IReadOnlyList<IProperty>)>();
                foreach (var part in declared.Skip(1).Select(d => d.Split('=')))
                {
                    if (language.PartsOf(root).FirstOrDefault(p => p.Navigation.Name == part[0]) is not { } held)
                    {
                        return (found, InputsChecks.NotAPart.Format(root.ClrType.Name, name, part[0]));
                    }
                    if (Unmapped(held.Type, part[1].Split(','), out var partMembers) is { } unmappedPart)
                    {
                        return (found, unmappedPart);
                    }
                    parts.Add((held, partMembers));
                }
                found.Add(new Inputs(name, root, members, parts));
            }
        }
        return (found, null);
    }

    /// <summary>
    /// The fingerprint, as SQL over the root's row aliased <paramref name="alias"/>: each input as stored, rendered alike whatever
    /// the session (a number at its least scale, a time at UTC, an interval as its months, days and time), its parts ordered by key, hashed.
    /// </summary>
    public string Digest(ISqlGenerationHelper sql, string alias)
    {
        var table = Aggregates.TableOf(Root);
        var rootKey = sql.DelimitIdentifier(Root.FindPrimaryKey()!.Properties[0].GetColumnName(table)!);
        var parts = Parts.Select((p, i) =>
        {
            var own = Aggregates.TableOf(p.Part.Type);
            var (key, parent) = (sql.DelimitIdentifier(p.Part.Key.GetColumnName(own)!), sql.DelimitIdentifier(p.Part.Parent.Properties[0].GetColumnName(own)!));
            var columns = string.Concat(p.Members.Select(m => ", " + Rendered(sql, m, own, $"c{i}")));
            return $"(select coalesce(jsonb_agg(jsonb_build_array(c{i}.{key}::text{columns}) order by c{i}.{key}), '[]'::jsonb) "
                + $"from {sql.DelimitIdentifier(own.Name, own.Schema)} c{i} where c{i}.{parent} = {alias}.{rootKey})";
        });
        var own = string.Join(", ", Members.Select(m => Rendered(sql, m, table, alias)));
        return $"encode(sha256(convert_to(jsonb_build_array(jsonb_build_array({own}){string.Concat(parts.Select(p => ", " + p))})::text, 'UTF8')), 'base64')";
    }

    private static string Rendered(ISqlGenerationHelper sql, IProperty property, StoreObjectIdentifier table, string alias)
    {
        var column = $"{alias}.{sql.DelimitIdentifier(property.GetColumnName(table)!)}";
        var type = (property.GetColumnType() ?? "").ToLowerInvariant();
        return type switch
        {
            _ when type.StartsWith("numeric", StringComparison.Ordinal) || type.StartsWith("decimal", StringComparison.Ordinal) => $"trim_scale({column})",
            _ when type.StartsWith("timestamp with time zone", StringComparison.Ordinal) || type == "timestamptz" => $"({column} at time zone 'UTC')",
            // Its months, days and time apart, as the calendar reads them: a month isn't thirty days.
            _ when type.StartsWith("interval", StringComparison.Ordinal) =>
                $"jsonb_build_array(extract(year from {column}) * 12 + extract(month from {column}), extract(day from {column}), extract(epoch from {column} - date_trunc('day', {column})))",
            _ => column,
        };
    }

    public string Token(string digest) => $"{Name}:{digest}";
}

internal static class InputsChecks
{
    private const string Area = "Aggregates";

    public static readonly StartupCheck NamedTwice = new(Area,
        "{0} names its inputs {1} twice. Fix: one HasInputs(\"{1}\", ...) on {0}, its child rows' with WithParts; another value's inputs under a name of its own.");

    public static readonly RunTimeCheck NotAMember = new(Area,
        "{0} names something other than members of its parameter. Fix: x => x.<YourMember>, or x => new {{ x.<YourMember>, x.<YourOtherMember> }}.");

    public static readonly StartupCheck Unmapped = new(Area,
        "{0}'s inputs {1} name {2}.{3}, which isn't a scalar column its table maps. Fix: name a mapped property of {2}'s own row (not its "
        + "version, a navigation, an array or a value inside a complex type); a value the derived value reads from elsewhere is in its fingerprint of its own.");

    public static readonly RunTimeCheck NameWithColon = new(Area,
        "The inputs name {0} holds a colon, which ends a name in their fingerprint. Fix: name them in letters, digits, dots or underscores.");

    public static readonly StartupCheck NotAPart = new(Area,
        "{0}'s inputs {1} name its {2}, which isn't a collection of {0}'s child rows. Fix: WithParts(x => x.<YourChildRows>, c => new {{ c.<YourMember> }}) "
        + "over a collection the aggregate holds as child rows.");

    public static readonly RunTimeCheck Unknown = new(Area,
        "{0} names no inputs {1} (its model names {2}). Fix: e.HasInputs(\"{1}\", x => new {{ x.<YourMember> }}) on {0} in the model, or name one it has.");

    public static readonly RunTimeCheck Untracked = new(Area,
        "The {0} whose inputs are fingerprinted isn't tracked, so the version it was read at isn't known. Fix: load it with tracking, through its repository.");

    public static readonly RunTimeCheck PartsUnloaded = new(Area,
        "{0}'s {1} weren't loaded whole as its inputs {2} were fingerprinted, so the fingerprint isn't of what the value is computed from. "
        + "Fix: load the {0} through its repository, its child rows with it, as the store holds them.");
}
