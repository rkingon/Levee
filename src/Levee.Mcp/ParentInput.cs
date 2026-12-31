using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Levee.Mcp;

/// <summary>
/// The one input an operation at a parent's level reads its parent from, whatever its type (text, an id type of the app's), where its
/// <see cref="IParentScopedOperation.ParentKey"/> reads that one and nothing else of the input, by the getter's own code: filling
/// it then can't outrank another that names a parent (nor does a constructor's alias: a contract is a plain positional record,
/// LEVEE104). A key read from more (<c>Override ?? Organization</c>, one joined from two), by a helper handed the input, or from
/// a part of its value (<c>Path.Split('/')[0]</c>), has none.
/// </summary>
internal sealed class ParentInput
{
    private readonly OperationDescriptor _descriptor;
    private readonly JsonPropertyInfo _property;

    private ParentInput(OperationDescriptor descriptor, JsonPropertyInfo property) => (_descriptor, _property) = (descriptor, property);

    /// <summary>Its name on the wire.</summary>
    public string Name => _property.Name;

    public static ParentInput? Of(OperationDescriptor descriptor)
    {
        if (!ScopeInputs.NamesParent(descriptor))
        {
            return null;
        }
        try
        {
            return Read(descriptor.InputType) is { } member
                && LeveeJson.Options.GetTypeInfo(descriptor.InputType).Properties.FirstOrDefault(p => Same(p.AttributeProvider as MemberInfo, member)) is { } property
                && !member.IsDefined(typeof(JsonConverterAttribute)) ? new(descriptor, property) : null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Code whose tokens don't resolve: nothing shown of what it reads.
            return null;
        }
    }

    /// <summary>What the input holds to name <paramref name="parent"/>, as its wire carries it; null where none reads back as exactly that.</summary>
    public JsonNode? For(string parent)
    {
        foreach (var form in (JsonNode?[])[JsonValue.Create(parent), Number(parent)])
        {
            try
            {
                if (form.Deserialize(_property.PropertyType, LeveeJson.Options) is { } value && Key(value) == parent)
                {
                    return form;
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // Not one this input's type takes, by whatever its converter throws: the tool asks for it, and every other is still listed.
            }
        }
        return null;
    }

    private static JsonValue? Number(string parent)
    {
        try
        {
            return JsonNode.Parse(parent) is JsonValue value && value.GetValueKind() == JsonValueKind.Number ? value : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The parent the operation names with this input alone, holding value.
    private string? Key(object? value)
    {
        try
        {
            var instance = RuntimeHelpers.GetUninitializedObject(_descriptor.InputType);
            return ScopeInputs.Set(instance, _property.AttributeProvider as MemberInfo, value) ? ((IParentScopedOperation)instance).ParentKey : null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null;
        }
    }

    // The auto-property or field the getter reads, the input loaded once and for that alone, and its value given whole.
    private static MemberInfo? Read(Type input)
    {
        var map = input.GetInterfaceMap(typeof(IParentScopedOperation));
        var getter = map.TargetMethods[Array.FindIndex(map.InterfaceMethods, m => m.Name == $"get_{nameof(IParentScopedOperation.ParentKey)}")];
        if (Instructions(getter) is not { } code || code.Count(i => i.Op == OpCodes.Ldarg_0) != 1
            || code.Any(i => i.Op == OpCodes.Ldarg || i.Op == OpCodes.Ldarg_S || i.Op == OpCodes.Ldarga || i.Op == OpCodes.Ldarga_S))
        {
            return null;
        }
        var at = code.FindIndex(i => i.Op == OpCodes.Ldarg_0) + 1;
        var (op, token) = code[at];
        var generics = getter.DeclaringType!.GetGenericArguments();
        var member = op == OpCodes.Ldfld || op == OpCodes.Ldflda ? getter.Module.ResolveField(token, generics, null)
            : Calls(op) && getter.Module.ResolveMethod(token, generics, null) is MethodInfo read && read.IsDefined(typeof(CompilerGeneratedAttribute))
                && read.DeclaringType is { } declaring && declaring.IsAssignableFrom(input)
                ? declaring.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).FirstOrDefault(p => p.GetMethod == read) : (MemberInfo?)null;
        var type = (member as PropertyInfo)?.PropertyType ?? (member as FieldInfo)?.FieldType;
        // Anything else called, or a field of its value read, may take a part of it (Path.Split('/')[0]), the rest still the client's to say.
        return !code.Where((i, n) => n != at && (i.Op == OpCodes.Ldfld || i.Op == OpCodes.Ldflda)).Any() && code.Where((i, n) => n != at && (Calls(i.Op) || i.Op == OpCodes.Newobj)).All(i => getter.Module.ResolveMethod(i.Token, generics, null) is { } called
            && (called.Name == nameof(ToString) || called.DeclaringType == typeof(CultureInfo) || called.Name == "get_Value" && called.DeclaringType == type)) ? member : null;
    }

    private static bool Calls(OpCode op) => op == OpCodes.Call || op == OpCodes.Callvirt;

    private static bool Same(MemberInfo? property, MemberInfo read) =>
        property is not null && property.DeclaringType == read.DeclaringType && (property.Name == read.Name || read.Name == $"<{property.Name}>k__BackingField");

    private static readonly Dictionary<short, OpCode> Codes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => f.GetValue(null)).OfType<OpCode>().ToDictionary(o => o.Value);

    // A method's instructions, each with its operand where that's a member's token; null where its body can't be read.
    private static List<(OpCode Op, int Token)>? Instructions(MethodInfo method)
    {
        if (method.GetMethodBody()?.GetILAsByteArray() is not { } il)
        {
            return null;
        }
        List<(OpCode, int)> read = [];
        for (var at = 0; at < il.Length;)
        {
            var op = Codes[il[at] == 0xFE ? (short)(0xFE00 | il[at + 1]) : il[at]];
            at += op.Size;
            read.Add((op, op.OperandType is OperandType.InlineField or OperandType.InlineMethod ? BitConverter.ToInt32(il, at) : 0));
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
}
