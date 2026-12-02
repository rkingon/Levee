using Microsoft.EntityFrameworkCore.Metadata;

namespace Levee.EntityFrameworkCore;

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
