using System.Reflection;

namespace Levee;

/// <summary>Which operations name where they run in their input, and an input made a member at a time (Levee.Mcp, Levee.Assistant, each compiling it).</summary>
internal static class ScopeInputs
{
    /// <summary>A partition's operation whose input names the partition, as the dispatcher scopes it.</summary>
    public static bool NamesScope(OperationDescriptor d) =>
        !d.Platform && !d.Unscoped && !d.CallerScoped && d.Level == ScopeLevel.Partition && typeof(IScopedOperation).IsAssignableFrom(d.InputType);

    /// <summary>A parent level's operation whose input names the parent.</summary>
    public static bool NamesParent(OperationDescriptor d) =>
        !d.Platform && !d.Unscoped && !d.CallerScoped && d.Level == ScopeLevel.Parent && typeof(IParentScopedOperation).IsAssignableFrom(d.InputType);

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
