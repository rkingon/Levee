using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Levee;

/// <summary>
/// Where a contract takes null, at one place and at every depth below it: the place itself, then its type's arguments in
/// order (an array's item, a list's item, a map's key and value, a generic record's parameters, an outer type's first).
/// Written <c>!</c> or <c>?</c>, each followed by its arguments in angle brackets: <c>List&lt;string?&gt;</c> is <c>!&lt;?&gt;</c>.
/// </summary>
internal sealed record ContractNulls(bool TakesNull, IReadOnlyList<ContractNulls> Arguments)
{
    /// <summary>
    /// What a type alone says, its own place aside: a reference argument takes null, since <c>List&lt;string&gt;</c> and
    /// <c>List&lt;string?&gt;</c> are one type at run time, and a value type's only when it's <c>Nullable</c>.
    /// </summary>
    public static ContractNulls Of(Type type, bool takesNull) => new(takesNull, [.. ArgumentsOf(type).Select(a => Of(a, !a.IsValueType || Nullable.GetUnderlyingType(a) is not null))]);

    /// <summary>A tree as the generator writes it; null for none.</summary>
    /// <exception cref="FormatException">It isn't one.</exception>
    public static ContractNulls? Parse(string? written)
    {
        if (written is null)
        {
            return null;
        }
        var at = 0;
        var read = Read(written, ref at);
        return at == written.Length ? read : throw new FormatException($"'{written}' isn't a tree of nulls: '{written[at..]}' is left over.");
    }

    private static ContractNulls Read(string text, ref int at)
    {
        if (at >= text.Length || text[at] is not ('!' or '?'))
        {
            throw new FormatException($"'{text}' isn't a tree of nulls: ! or ? expected at {at}.");
        }
        var takesNull = text[at++] == '?';
        List<ContractNulls> arguments = [];
        if (at < text.Length && text[at] == '<')
        {
            do
            {
                at++;
                arguments.Add(Read(text, ref at));
            }
            while (at < text.Length && text[at] == ',');
            if (at >= text.Length || text[at++] != '>')
            {
                throw new FormatException($"'{text}' isn't a tree of nulls: > expected at {at - 1}.");
            }
        }
        return new(takesNull, arguments);
    }

    public override string ToString() => (TakesNull ? "?" : "!") + (Arguments.Count == 0 ? "" : $"<{string.Join(",", Arguments)}>");

    /// <summary>Every argument of a type as its own place: an array's item, else its generic arguments, an outer type's first.</summary>
    private static Type[] ArgumentsOf(Type type) =>
        Nullable.GetUnderlyingType(type) is { } underlying ? ArgumentsOf(underlying)
        : type.IsArray ? [type.GetElementType()!]
        : type.IsGenericType ? type.GetGenericArguments()
        : [];

    /// <summary>
    /// Where <paramref name="json"/> holds a null that the contract doesn't take: the path to it, JSON Path as a refusal names
    /// one, or null when there's none. The JSON is what was read or written, never the object, so a value that yields once is
    /// walked once; what isn't the type's shape is the serializer's to refuse, and passed over here.
    /// </summary>
    public static string? Find(JsonElement json, Type type, ContractNulls nulls) => Walk(json, type, nulls, "$", 0);

    private static string? Walk(JsonElement json, Type type, ContractNulls nulls, string path, int depth)
    {
        if (json.ValueKind == JsonValueKind.Null)
        {
            return nulls.TakesNull || Nullable.GetUnderlyingType(type) is not null ? null : path;
        }
        // The serializer refuses a document deeper than its limit before this would.
        if (depth > 64)
        {
            return null;
        }
        type = Nullable.GetUnderlyingType(type) ?? type;
        var info = LeveeJson.Options.GetTypeInfo(type);
        switch (info.Kind)
        {
            case JsonTypeInfoKind.Enumerable when json.ValueKind == JsonValueKind.Array && info.ElementType is { } item:
                var items = ItemOf(type, nulls);
                var index = 0;
                foreach (var each in json.EnumerateArray())
                {
                    if (Walk(each, item, items, $"{path}[{index++}]", depth + 1) is { } found)
                    {
                        return found;
                    }
                }
                return null;
            case JsonTypeInfoKind.Dictionary when json.ValueKind == JsonValueKind.Object && info.ElementType is { } value:
                var values = ItemOf(type, nulls);
                foreach (var each in json.EnumerateObject())
                {
                    if (Walk(each.Value, value, values, $"{path}['{each.Name}']", depth + 1) is { } found)
                    {
                        return found;
                    }
                }
                return null;
            case JsonTypeInfoKind.Object when json.ValueKind == JsonValueKind.Object:
                if (info.PolymorphismOptions is { } choice)
                {
                    return json.TryGetProperty(choice.TypeDiscriminatorPropertyName, out var said)
                        && choice.DerivedTypes.FirstOrDefault(d => Said(d.TypeDiscriminator, said)) is { DerivedType: { } chosen } && chosen != type
                        ? Walk(json, chosen, Of(chosen, takesNull: false), path, depth + 1)
                        : null;
                }
                foreach (var member in json.EnumerateObject())
                {
                    if (Member(info, member.Name) is { } property
                        && Walk(member.Value, property.PropertyType, MemberNulls(type, property, nulls), $"{path}.{member.Name}", depth + 1) is { } found)
                    {
                        return found;
                    }
                }
                return null;
            default:
                return null;
        }
    }

    private static bool Said(object? discriminator, JsonElement said) => discriminator switch
    {
        string text => said.ValueKind == JsonValueKind.String && said.ValueEquals(text),
        int number => said.ValueKind == JsonValueKind.Number && said.TryGetInt32(out var n) && n == number,
        _ => false,
    };

    /// <summary>The place a collection's items are, or a map's values: its last argument.</summary>
    internal static ContractNulls ItemOf(Type type, ContractNulls nulls) =>
        nulls.Arguments.Count > 0 ? nulls.Arguments[^1] : Of(ArgumentsOf(type) is [.., var last] ? last : typeof(object), takesNull: true);

    private static readonly ConcurrentDictionary<JsonTypeInfo, Dictionary<string, JsonPropertyInfo>> Members = new();

    /// <summary>The member a JSON name reads into, whatever its case, as the wire reads it.</summary>
    private static JsonPropertyInfo? Member(JsonTypeInfo info, string name) =>
        Members.GetOrAdd(info, i => i.Properties.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase))
            .GetValueOrDefault(name);

    private static readonly ConcurrentDictionary<(Type Record, string Member), Declaration?> Declared = new();

    /// <summary>
    /// Where a record's member takes null: by its declaration, read from its record's definition so a generic record's
    /// parameters are the places <paramref name="record"/>'s own arguments say (<c>Box&lt;string&gt;</c>'s <c>Item</c> takes
    /// none, <c>Box&lt;string?&gt;</c>'s does).
    /// </summary>
    internal static ContractNulls MemberNulls(Type record, JsonPropertyInfo property, ContractNulls nulls)
    {
        var definition = record.IsGenericType ? record.GetGenericTypeDefinition() : record;
        var declared = Declared.GetOrAdd((definition, property.AttributeProvider is MemberInfo m ? m.Name : property.Name), key =>
            key.Record.GetProperty(key.Member, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance) is { } member ? Declaration.Of(member) : null);
        return declared is null ? Of(property.PropertyType, takesNull: true) : declared.Place(nulls.Arguments);
    }

    /// <summary>
    /// A member's type as the compiler marked it: each place's mark, read in the order it writes them (the place, then an array's
    /// item or each generic argument; a value type has none of its own, a generic one a slot it leaves empty): 1 not null,
    /// 2 nullable, 0 oblivious.
    /// </summary>
    private sealed record Declaration(Type Type, byte Mark, IReadOnlyList<Declaration> Arguments)
    {
        public static Declaration Of(PropertyInfo member)
        {
            var marks = Marks(member) ?? [Context(member.DeclaringType)];
            var index = 0;
            return Read(member.PropertyType, marks, ref index);
        }

        private static Declaration Read(Type type, byte[] marks, ref int index)
        {
            byte mark = 1;
            var underlying = type;
            if (type.IsValueType)
            {
                if (Nullable.GetUnderlyingType(type) is { } inner)
                {
                    underlying = inner;
                    mark = 2;
                }
                if (underlying.IsGenericType)
                {
                    index++;
                }
            }
            else
            {
                mark = marks.Length == 1 ? marks[0] : index < marks.Length ? marks[index] : (byte)0;
                index++;
            }
            List<Declaration> arguments = [];
            if (underlying.IsArray)
            {
                arguments.Add(Read(underlying.GetElementType()!, marks, ref index));
            }
            else if (underlying.IsGenericType)
            {
                foreach (var argument in underlying.GetGenericArguments())
                {
                    arguments.Add(Read(argument, marks, ref index));
                }
            }
            return new(underlying, mark, arguments);
        }

        /// <summary>The place, its type parameters read as <paramref name="arguments"/> say.</summary>
        public ContractNulls Place(IReadOnlyList<ContractNulls> arguments)
        {
            if (Type.IsGenericParameter)
            {
                var argument = Type.GenericParameterPosition < arguments.Count ? arguments[Type.GenericParameterPosition] : null;
                // T? takes null whatever T is; a T held to not-null (class, notnull, struct) takes none whatever its argument says.
                var takesNull = Mark == 2 || (!RefusesNull(Type) && (argument?.TakesNull ?? true));
                return new(takesNull, argument?.Arguments ?? []);
            }
            return new(Mark != 1, [.. Arguments.Select(a => a.Place(arguments))]);
        }

        private static byte[]? Marks(MemberInfo member) =>
            member.CustomAttributes.FirstOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.NullableAttribute")?.ConstructorArguments
                .FirstOrDefault() is { } said
                ? said.Value switch
                {
                    byte one => [one],
                    IReadOnlyCollection<CustomAttributeTypedArgument> many => [.. many.Select(b => (byte)b.Value!)],
                    _ => null,
                }
                : null;
    }

    /// <summary>The mark a type's members carry unless they say their own: its context's, or the type holding it's; 0 with none.</summary>
    private static byte Context(Type? holder)
    {
        for (; holder is not null; holder = holder.DeclaringType)
        {
            if (holder.CustomAttributes.FirstOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.NullableContextAttribute")?.ConstructorArguments
                .FirstOrDefault().Value is byte context)
            {
                return context;
            }
        }
        return 0;
    }

    /// <summary>
    /// Whether a type parameter is held to not-null by its constraint (<c>class</c>, <c>notnull</c>), as the compiler records it:
    /// its own nullable mark, else its declaring type's context, 1 for not-null.
    /// </summary>
    private static bool RefusesNull(Type parameter)
    {
        if (parameter.GenericParameterAttributes.HasFlag(GenericParameterAttributes.NotNullableValueTypeConstraint))
        {
            return true;
        }
        var mark = parameter.CustomAttributes.FirstOrDefault(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.NullableAttribute")?.ConstructorArguments
            .FirstOrDefault().Value as byte? ?? Context(parameter.DeclaringType);
        return mark == 1;
    }
}
