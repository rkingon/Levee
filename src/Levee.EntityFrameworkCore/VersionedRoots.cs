using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// The root a versioned operation names (<see cref="IVersionedOperation{TId}"/>), or the one a write was derived from
/// (<see cref="IReadVersionedOperation{TId}"/>), found in the model by its id's type: the one root keyed by that type alone.
/// An id that keys no root, or more than one, can't say which root the call is held to, so it's refused, at start and as the
/// operation runs, never let through to a weaker hold.
/// </summary>
internal static class VersionedRoots
{
    private static readonly ConditionalWeakTable<IModel, ConcurrentDictionary<(Type, bool), (IEntityType? Root, string? Problem)>> Found = [];

    /// <summary>The root <paramref name="operation"/> names, or what keeps it from naming one, with the fix.</summary>
    public static (IEntityType? Root, string? Problem) Of(DbContext db, Type operation) =>
        Found.GetValue(db.Model, _ => new()).GetOrAdd((operation, false), o => Find(db.Model, db.GetType().Name, o.Item1, Edited));

    /// <summary>The root <paramref name="operation"/> read, or what keeps it from naming one, with the fix.</summary>
    public static (IEntityType? Root, string? Problem) ReadOf(DbContext db, Type operation) =>
        Found.GetValue(db.Model, _ => new()).GetOrAdd((operation, true), o => Find(db.Model, db.GetType().Name, o.Item1, Read));

    public static object RootId(IVersionedOperation operation)
    {
        var id = Edited.Ids(operation.GetType()).Single();
        return typeof(IVersionedOperation<>).MakeGenericType(id).GetProperty(nameof(IVersionedOperation<>.RootId))!.GetValue(operation)!;
    }

    /// <summary>How one hold names its root: its interface, and what the root is to the call.</summary>
    private sealed record Hold(string Interface, string Verb, string Version, string Once, Func<Type, Type[]> Ids);

    private static readonly Hold Edited = new("IVersionedOperation", "edits", "the version its caller saw",
        "for the root it changes; what follows in another aggregate is an operation of its own, enqueued as a job in this one",
        o => [.. o.GetInterfaces().Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IVersionedOperation<>)).Select(i => i.GenericTypeArguments[0])]);

    private static readonly Hold Read = new("IReadVersionedOperation", "read", "the version it read",
        "for the one root its write is derived from", ReadVersioned.IdsOf);

    private static (IEntityType?, string?) Find(IModel model, string context, Type operation, Hold hold)
    {
        var name = operation.Name;
        var ids = hold.Ids(operation);
        var (verb, held) = (hold.Verb, hold.Interface);
        if (ids is [])
        {
            return (null, $"{name} is held to the version its caller saw (IVersionedOperation) but doesn't name the root it edits, so a stale edit "
                + "can't be refused before it acts. Fix: implement IVersionedOperation<TId> over the root's id, "
                + "TId IVersionedOperation<TId>.RootId => Id; (LEVEE114).");
        }
        if (ids is not [var id])
        {
            return (null, $"{name} names more than one root it {verb} ({string.Join(", ", ids.Select(i => $"{held}<{i.Name}>"))}), where its "
                + $"version is one root's. Fix: implement {held}<TId> once, {hold.Once}.");
        }
        return KeyedRoot.Of(model, id) switch
        {
            KeyedRoot.One one => (one.Root, null),
            KeyedRoot.Several several => (null, $"{name} names the root it {verb} by a {id.Name}, which keys {string.Join(" and ", several.Roots.Select(k => k.ClrType.Name))} in {context}, "
                + $"so which one it {verb} can't be told. Fix: key each root by an id of its own type, a typed id in Kernel "
                + $"(public readonly record struct {several.Roots[0].ClrType.Name}Id(Guid Value), its key mapped with HasConversion(id => id.Value, "
                + $"value => new {several.Roots[0].ClrType.Name}Id(value))), and name it: {held}<{several.Roots[0].ClrType.Name}Id>."),
            KeyedRoot.Composite { Root: var composite } => (null, $"{name} names the root it {verb} by a {id.Name}, but {composite.ClrType.Name}'s key is composite "
                + $"({string.Join(", ", composite.FindPrimaryKey()!.Properties.Select(p => p.Name))}), which one id can't name. Fix: key "
                + $"{composite.ClrType.Name} by one id, a typed id in Kernel (public readonly record struct {composite.ClrType.Name}Id(Guid Value), its key "
                + $"mapped with HasConversion(id => id.Value, value => new {composite.ClrType.Name}Id(value))), the rest of its key kept as values on its row, "
                + $"and name it: {held}<{composite.ClrType.Name}Id>."),
            _ => (null, $"{name} names the root it {verb} by a {id.Name}, but no aggregate root in {context} is keyed by one, so there's no root to hold "
                + $"to {hold.Version}. Fix: TId is the type of the root's key, a typed id in Kernel when it has one "
                + "(public readonly record struct InvoiceId(Guid Value), its key mapped with HasConversion(id => id.Value, value => new InvoiceId(value)))."),
        };
    }
}
