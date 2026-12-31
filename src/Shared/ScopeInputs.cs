using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Levee;

/// <summary>Which operations name where they run in their input, and which input carries it (Levee.Mcp, Levee.Assistant, each compiling it).</summary>
internal static class ScopeInputs
{
    private static readonly ConcurrentDictionary<(Type, bool), string?> Carriers = new();

    /// <summary>A partition's operation whose input names the partition, as the dispatcher scopes it.</summary>
    public static bool NamesScope(OperationDescriptor d) =>
        !d.Platform && !d.Unscoped && !d.CallerScoped && d.Level == ScopeLevel.Partition && typeof(IScopedOperation).IsAssignableFrom(d.InputType);

    /// <summary>A parent level's operation whose input names the parent.</summary>
    public static bool NamesParent(OperationDescriptor d) =>
        !d.Platform && !d.Unscoped && !d.CallerScoped && d.Level == ScopeLevel.Parent && typeof(IParentScopedOperation).IsAssignableFrom(d.InputType);

    /// <summary>
    /// The wire name of <paramref name="d"/>'s top-level member its <see cref="IScopedOperation.ScopeKey"/> (or, at a parent,
    /// <see cref="IParentScopedOperation.ParentKey"/>) reads as it is, or none: every member text names (an id type of the app's included) set to a value of its own on an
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
                var marker = Guid.CreateVersion7().ToString();
                if (Marked(property.PropertyType, marker) is { } value && Set(instance, property.AttributeProvider as MemberInfo, value))
                {
                    set[marker] = property.Name;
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

    // A value of a type of its own that no other member holds, text or an id type of the app's, read as the wire reads it.
    private static object? Marked(Type type, string marker)
    {
        if (type == typeof(string))
        {
            return marker;
        }
        try
        {
            return JsonSerializer.SerializeToElement(marker).Deserialize(type, LeveeJson.Options);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Not a type text names.
            return null;
        }
    }

    /// <summary>Sets <paramref name="member"/> of <paramref name="instance"/>, by its setter or an auto-property's own field; false where it has neither.</summary>
    public static bool Set(object instance, MemberInfo? member, object? value)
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
