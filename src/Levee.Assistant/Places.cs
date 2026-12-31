using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Levee.Assistant;

/// <summary>Which operations run at a place, and which of an operation's inputs carry it.</summary>
internal static class Places
{
    private static readonly ConcurrentDictionary<(Type, bool), string?> Carriers = new();

    /// <summary>A partition's operation whose input names the partition, as the dispatcher scopes it.</summary>
    public static bool NamesScope(OperationDescriptor d) =>
        !d.Platform && !d.Unscoped && !d.CallerScoped && d.Level == ScopeLevel.Partition && typeof(IScopedOperation).IsAssignableFrom(d.InputType);

    /// <summary>A parent level's operation whose input names the parent.</summary>
    public static bool NamesParent(OperationDescriptor d) =>
        !d.Platform && !d.Unscoped && !d.CallerScoped && d.Level == ScopeLevel.Parent && typeof(IParentScopedOperation).IsAssignableFrom(d.InputType);

    /// <summary>
    /// Whether <paramref name="d"/> is a tool at <paramref name="place"/>: at a project, what names a partition; at an
    /// organization, what names a parent; at none, everything else, whose input chooses no place of its own.
    /// </summary>
    public static bool AppliesAt(OperationDescriptor d, AssistantPlace place) =>
        place.Scope is not null ? NamesScope(d)
        : place.Parent is not null ? NamesParent(d)
        : !NamesScope(d) && !NamesParent(d);

    /// <summary>
    /// Where <paramref name="person"/> is listed for tools at <paramref name="place"/>: a member at it, by their roles there; a
    /// credential bound to a place at it, refused elsewhere; anyone else (staff, an app's own record) as they always are, the
    /// place bound by the assistant apart. As <c>GET /ops</c> decides it for the assistant's listing.
    /// </summary>
    public static ListingPlace? ListedAt(Principal person, AssistantPlace place) =>
        person is IMemberPrincipal or IScopedPrincipal or IParentScopedPrincipal ? place.Held : null;

    /// <summary>The value the place fills into the inputs that carry it, and its key.</summary>
    public static string? Key(AssistantPlace place) => place.Scope ?? place.Parent;

    /// <summary>
    /// The wire name of <paramref name="d"/>'s top-level member its <see cref="IScopedOperation.ScopeKey"/> (or, at a parent,
    /// <see cref="IParentScopedOperation.ParentKey"/>) reads as it is, or none: every text member set to a value of its own on an
    /// instance made without its constructor (so what the constructor requires doesn't matter), and the key matched to one of
    /// them. A key joined from two, or read through a member's own members, matches none.
    /// </summary>
    public static string? Carrying(OperationDescriptor d, bool parent) => Carriers.GetOrAdd((d.InputType, parent), key =>
    {
        try
        {
            var instance = RuntimeHelpers.GetUninitializedObject(key.Item1);
            Dictionary<string, string> set = [];
            foreach (var property in LeveeJson.Options.GetTypeInfo(key.Item1).Properties)
            {
                if (property.PropertyType != typeof(string) && property.PropertyType != typeof(Guid))
                {
                    continue;
                }
                var marker = Guid.NewGuid();
                if (Set(instance, property.AttributeProvider as MemberInfo, property.PropertyType == typeof(Guid) ? marker : marker.ToString()))
                {
                    set[marker.ToString()] = property.Name;
                }
            }
            var read = key.Item2 ? ((IParentScopedOperation)instance).ParentKey : ((IScopedOperation)instance).ScopeKey;
            return read is not null && set.TryGetValue(read, out var carrier) ? carrier : null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // A key read through what wasn't set (a nested member's own): no one member carries it.
            return null;
        }
    });

    private static bool Set(object instance, MemberInfo? member, object value)
    {
        switch (member)
        {
            case PropertyInfo { SetMethod: not null } property:
                property.SetValue(instance, value);
                return true;
            case PropertyInfo property when property.DeclaringType?.GetField($"<{property.Name}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic) is { } backing:
                backing.SetValue(instance, value);
                return true;
            case FieldInfo field:
                field.SetValue(instance, value);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Where <paramref name="operation"/> runs, as the place sees it: its input's scope, or its parent.</summary>
    public static string? Named(IOperation operation, AssistantPlace place) =>
        place.Scope is not null ? (operation as IScopedOperation)?.ScopeKey
        : place.Parent is not null ? (operation as IParentScopedOperation)?.ParentKey
        : null;
}
