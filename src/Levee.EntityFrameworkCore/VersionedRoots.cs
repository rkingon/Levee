using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Levee.EntityFrameworkCore;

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
