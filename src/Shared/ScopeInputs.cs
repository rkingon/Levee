using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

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

    private static readonly ConcurrentDictionary<Type, string?> Parents = new();

    /// <summary>
    /// <see cref="Carrying"/> at a parent, only where the key is read from that member and from nothing else of the input, shown by the
    /// getter's own code: filling it then can't outrank another input that names a parent. One that reads any other
    /// (<c>Override ?? Organization</c>), hands the input to a helper, or whose code can't be read, has none.
    /// </summary>
    public static string? ParentAlone(OperationDescriptor d) => Parents.GetOrAdd(d.InputType, input =>
        Carrying(d, parent: true) is { } carrier && LeveeJson.Options.GetTypeInfo(input).Properties.Single(p => p.Name == carrier).AttributeProvider is MemberInfo member
            && ReadsAlone(input, member) ? carrier : null);

    private static bool ReadsAlone(Type input, MemberInfo member)
    {
        try
        {
            var map = input.GetInterfaceMap(typeof(IParentScopedOperation));
            var getter = map.TargetMethods[Array.FindIndex(map.InterfaceMethods, m => m.Name == $"get_{nameof(IParentScopedOperation.ParentKey)}")];
            // The input loaded once, and by that one load the member's own value read.
            return Instructions(getter) is { } code && code.Count(i => i.Op == OpCodes.Ldarg_0) == 1 && !code.Any(i => i.Op == OpCodes.Ldarg || i.Op == OpCodes.Ldarg_S
                    || i.Op == OpCodes.Ldarga || i.Op == OpCodes.Ldarga_S)
                && code.SkipWhile(i => i.Op != OpCodes.Ldarg_0).Skip(1).First() is var (op, token) && getter.Module is var module
                && (op == OpCodes.Ldfld || op == OpCodes.Ldflda ? Holds(module.ResolveField(token, getter.DeclaringType!.GetGenericArguments(), null)!, member)
                    : (op == OpCodes.Call || op == OpCodes.Callvirt) && module.ResolveMethod(token, getter.DeclaringType!.GetGenericArguments(), null) is { } read
                        && member is PropertyInfo { GetMethod: { } own } && read.Name == own.Name && read.DeclaringType == own.DeclaringType
                        && own.IsDefined(typeof(CompilerGeneratedAttribute)));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Code whose tokens don't resolve: nothing shown of what it reads.
            return false;
        }
    }

    private static bool Holds(FieldInfo field, MemberInfo member) =>
        field.DeclaringType == member.DeclaringType && (field.Name == member.Name || field.Name == $"<{member.Name}>k__BackingField");

    private static readonly Dictionary<short, OpCode> Codes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => f.GetValue(null)).OfType<OpCode>().ToDictionary(o => o.Value);

    // A method's instructions, each with its operand where that's a token; null where its body can't be read.
    private static List<(OpCode Op, int Token)>? Instructions(MethodInfo method)
    {
        if (method.GetMethodBody()?.GetILAsByteArray() is not { } il)
        {
            return null;
        }
        List<(OpCode, int)> read = [];
        for (var at = 0; at < il.Length;)
        {
            var value = il[at] == 0xFE ? (short)(0xFE00 | il[at + 1]) : il[at];
            if (!Codes.TryGetValue(value, out var op))
            {
                return null;
            }
            at += op.Size;
            var token = op.OperandType is OperandType.InlineField or OperandType.InlineMethod ? BitConverter.ToInt32(il, at) : 0;
            read.Add((op, token));
            at += op.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, at),
                _ => 4,
            };
        }
        return read;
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
