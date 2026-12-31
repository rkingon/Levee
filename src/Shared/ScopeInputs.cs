using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Levee;

/// <summary>Which operations name where they run in their input, and which input carries it (Levee.Mcp, Levee.Assistant, each compiling it).</summary>
internal static class ScopeInputs
{
    private static readonly ConcurrentDictionary<(Type, bool), string?> Carriers = new();

    private static readonly ConcurrentDictionary<Type, string?> Sole = new();

    /// <summary>A partition's operation whose input names the partition, as the dispatcher scopes it.</summary>
    public static bool NamesScope(OperationDescriptor d) =>
        !d.Platform && !d.Unscoped && !d.CallerScoped && d.Level == ScopeLevel.Partition && typeof(IScopedOperation).IsAssignableFrom(d.InputType);

    /// <summary>A parent level's operation whose input names the parent.</summary>
    public static bool NamesParent(OperationDescriptor d) =>
        !d.Platform && !d.Unscoped && !d.CallerScoped && d.Level == ScopeLevel.Parent && typeof(IParentScopedOperation).IsAssignableFrom(d.InputType);

    /// <summary>
    /// The wire name of <paramref name="d"/>'s top-level member its <see cref="IScopedOperation.ScopeKey"/> (or, at a parent,
    /// <see cref="IParentScopedOperation.ParentKey"/>) reads as it is, or none: every text member set to a value of its own on an
    /// instance made without its constructor (so what the constructor requires doesn't matter), and the key matched to one of
    /// them. A key joined from two, or read through a member's own members, matches none.
    /// </summary>
    public static string? Carrying(OperationDescriptor d, bool parent) => Carriers.GetOrAdd((d.InputType, parent), key => Read(key.Item1, key.Item2, unset: null));

    /// <summary>
    /// As <see cref="Carrying"/> at a parent, where the key is read from that member whatever else is sent: none where another
    /// stands in for it unset (<c>Override ?? Organization</c>), since filling the one would silently outrank the other.
    /// </summary>
    public static string? CarryingParentAlone(OperationDescriptor d) => Sole.GetOrAdd(d.InputType, input =>
        Carrying(d, parent: true) is { } carrier && Read(input, parent: true, unset: carrier) is null ? carrier : null);

    // The member the key is read from, every text member set but unset; none where it's no one of them.
    private static string? Read(Type input, bool parent, string? unset)
    {
        try
        {
            var instance = RuntimeHelpers.GetUninitializedObject(input);
            Dictionary<string, string> set = [];
            foreach (var property in LeveeJson.Options.GetTypeInfo(input).Properties)
            {
                if (property.PropertyType != typeof(string) && property.PropertyType != typeof(Guid) || property.Name == unset)
                {
                    continue;
                }
                var marker = Guid.NewGuid();
                if (Set(instance, property.AttributeProvider as MemberInfo, property.PropertyType == typeof(Guid) ? marker : marker.ToString()))
                {
                    set[marker.ToString()] = property.Name;
                }
            }
            var read = parent ? ((IParentScopedOperation)instance).ParentKey : ((IScopedOperation)instance).ScopeKey;
            return read is not null && set.TryGetValue(read, out var carrier) ? carrier : null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // A key read through what wasn't set (a nested member's own): no one member carries it.
            return null;
        }
    }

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
}
