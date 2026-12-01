using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers;

/// <summary>
/// An operation's contract as the published catalog (<c>catalog.json</c>) shows it, written into the build for
/// <c>dotnet levee catalog</c>: what the wire holds, read where a reference's nullability still is, the source. Only the
/// contract language reaches here (LEVEE104 refused the rest): scalars, lists, maps, enums, value objects, plain positional
/// records and choices of them.
/// </summary>
internal sealed class ContractShape
{
    private readonly SortedDictionary<string, string> _types = new(StringComparer.Ordinal);
    private readonly Dictionary<IAssemblySymbol, Dictionary<string, string>> _vocabularies = new(SymbolEqualityComparer.Default);

    /// <summary>
    /// The contract as JSON: its input's type, its result's, whether a key's retry is answered what was kept
    /// (<paramref name="replayable"/>), and the shape of every named type they reach.
    /// </summary>
    public static string Of(INamedTypeSymbol operation, ITypeSymbol result, bool replayable)
    {
        var shape = new ContractShape();
        var input = shape.Core(operation, register: true);
        var answer = shape.Ref(result, held: true, register: true);
        var json = new StringBuilder().Append("{\"input\":").Append(Json(input)).Append(",\"result\":").Append(Json(answer))
            .Append(",\"replayable\":").Append(replayable ? "true" : "false").Append(",\"types\":{");
        json.Append(string.Join(",", shape._types.Select(t => $"{Json(t.Key)}:{t.Value}")));
        return json.Append("}}").ToString();
    }

    /// <summary>A product event as JSON: its record's type, and the shape of every named type it reaches.</summary>
    public static string OfEvent(INamedTypeSymbol record)
    {
        var shape = new ContractShape();
        var type = shape.Core(record, register: true);
        return new StringBuilder().Append("{\"type\":").Append(Json(type)).Append(",\"types\":{")
            .Append(string.Join(",", shape._types.Select(t => $"{Json(t.Key)}:{t.Value}"))).Append("}}").ToString();
    }

    /// <summary>
    /// A type as the catalog names it, <c>?</c> where the wire takes null: a value type that's <c>Nullable</c>, and a reference
    /// unless the wire holds it to its annotation, which it does only for a member or the result itself (<paramref name="held"/>),
    /// not for a list's items, a map's values, or a generic record's members.
    /// </summary>
    private string Ref(ITypeSymbol type, bool held, bool register)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            return Core(nullable.TypeArguments[0], register) + "?";
        }
        var core = Core(type, register);
        return type.IsReferenceType && (!held || type.NullableAnnotation != NullableAnnotation.NotAnnotated) ? core + "?" : core;
    }

    private string Core(ITypeSymbol type, bool register)
    {
        if (type is IArrayTypeSymbol { Rank: 1, ElementType.SpecialType: SpecialType.System_Byte })
        {
            return ContractLanguage.BinaryName;
        }
        if (type is IArrayTypeSymbol array)
        {
            return $"list<{Ref(array.ElementType, held: false, register)}>";
        }
        var named = (INamedTypeSymbol)type;
        if (OperationGenerator.MetadataName(named) is { } name && ContractLanguage.ScalarNames.TryGetValue(name, out var scalar))
        {
            return scalar;
        }
        if (OperationGenerator.MetadataName(named.OriginalDefinition) is { } collection && ContractLanguage.Collections.Contains(collection))
        {
            return named.TypeArguments.Length == 1
                ? $"list<{Ref(named.TypeArguments[0], held: false, register)}>"
                // A key is never null: it's a property name.
                : $"map<{Core(named.TypeArguments[0], register)}, {Ref(named.TypeArguments[1], held: false, register)}>";
        }
        var label = Label(named);
        if (register && !_types.ContainsKey(label))
        {
            // Claimed before it's described, so a record that holds itself is described once.
            _types[label] = "";
            _types[label] = Describe(named);
        }
        return label;
    }

    /// <summary>
    /// A named type's full name, with no arity, and its arguments as the catalog names them; a nested type's under the type
    /// that holds it, as constructed, so <c>Outer&lt;int&gt;.Row</c> and <c>Outer&lt;string&gt;.Row</c> are two. One in the
    /// global namespace is <c>global::</c> so it can't read as a scalar.
    /// </summary>
    private string Label(INamedTypeSymbol type)
    {
        var name = new StringBuilder(type.ContainingType is { } outer ? Label(outer) + "."
            : type.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() + "." : "global::");
        name.Append(type.Name);
        if (type.TypeArguments.Length > 0)
        {
            name.Append('<').Append(string.Join(", ", type.TypeArguments.Select(a => Ref(a, held: false, register: false)))).Append('>');
        }
        return name.ToString();
    }

    private string Describe(INamedTypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Enum)
        {
            var values = type.GetMembers().OfType<IFieldSymbol>().Where(f => f.IsConst).Select(EnumName);
            return $"{{\"kind\":\"enum\",\"values\":[{string.Join(",", values.Select(Json))}]}}";
        }
        if (type.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "Levee.ValueObjectAttribute") is { } value)
        {
            var wire = (ITypeSymbol)value.ConstructorArguments[0].Value!;
            var scalar = wire is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : wire;
            string Named(string key) => value.NamedArguments.FirstOrDefault(n => n.Key == key).Value.Value is string s ? Json(s) : "null";
            return $"{{\"kind\":\"value\",\"wire\":{Json(Core(scalar, register: true))},\"format\":{Named("Format")},\"pattern\":{Named("Pattern")}}}";
        }
        if (type.IsAbstract)
        {
            var cases = type.GetAttributes()
                .Where(a => a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonDerivedTypeAttribute" && a.ConstructorArguments.Length == 2)
                .Select(a => $"{{\"discriminator\":{Discriminator(a.ConstructorArguments[1])},\"type\":{Json(Core((ITypeSymbol)a.ConstructorArguments[0].Value!, register: true))}}}");
            return $"{{\"kind\":\"choice\",\"cases\":[{string.Join(",", cases)}]}}";
        }
        var members = Positional(type).Select(p =>
        {
            var fallback = p.HasExplicitDefaultValue ? $",\"default\":{Default(p)}" : "";
            var wire = WireName(type, p);
            var said = Described(type.GetMembers(p.Name).OfType<IPropertySymbol>().FirstOrDefault())
                ?? (Vocabulary(type.ContainingAssembly).TryGetValue(wire, out var term) ? term : null);
            var description = said is null ? "" : $",\"description\":{Json(said)}";
            return $"{{\"name\":{Json(wire)},\"type\":{Json(Member(p))}{fallback}{description}}}";
        });
        var retired = Retired(type).OfType<string>().OrderBy(n => n, StringComparer.Ordinal).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var history = retired.Count == 0 ? "" : $",\"retired\":[{string.Join(",", retired.Select(Json))}]";
        return $"{{\"kind\":\"record\",\"members\":[{string.Join(",", members)}]{history}}}";
    }

    /// <summary>A symbol's own <c>[Description]</c>, as the schemas read it: an empty one says nothing.</summary>
    private static string? Described(ISymbol? symbol) =>
        symbol?.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "System.ComponentModel.DescriptionAttribute")?.ConstructorArguments
            .FirstOrDefault().Value is string { Length: > 0 } text ? text : null;

    /// <summary>
    /// The terms of the vocabulary <paramref name="assembly"/> names (<c>[assembly: Vocabulary(typeof(...))]</c>), by wire name:
    /// each <c>const string</c> of it with a <c>[Description]</c>, the first of a wire name kept.
    /// </summary>
    private Dictionary<string, string> Vocabulary(IAssemblySymbol assembly)
    {
        if (_vocabularies.TryGetValue(assembly, out var known))
        {
            return known;
        }
        var terms = new Dictionary<string, string>(StringComparer.Ordinal);
        if (assembly.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "Levee.VocabularyAttribute")?.ConstructorArguments
            .FirstOrDefault().Value is INamedTypeSymbol holder)
        {
            foreach (var field in holder.GetMembers().OfType<IFieldSymbol>().Where(f => f.IsConst))
            {
                if (field.ConstantValue is string wire && Described(field) is { } text && !terms.ContainsKey(wire))
                {
                    terms[wire] = text;
                }
            }
        }
        return _vocabularies[assembly] = terms;
    }

    /// <summary>The wire names a record retired (<c>[Retired]</c>), which no member of it takes again; null as written, for LEVEE104 to refuse.</summary>
    internal static IReadOnlyList<string?> Retired(INamedTypeSymbol record) =>
        [.. record.GetAttributes().Where(a => a.AttributeClass?.ToDisplayString() == "Levee.RetiredAttribute")
            .Select(a => a.ConstructorArguments.FirstOrDefault().Value as string)];

    /// <summary>A plain positional record's members: its constructor's parameters, the compiler's copy constructor aside.</summary>
    internal static IEnumerable<IParameterSymbol> Positional(INamedTypeSymbol record) =>
        record.InstanceConstructors
            .Where(c => !(c.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(c.Parameters[0].Type.OriginalDefinition, record.OriginalDefinition)))
            .OrderByDescending(c => c.Parameters.Length)
            .FirstOrDefault()?.Parameters ?? [];

    /// <summary>A member's type, <c>?</c> where the wire takes null (<see cref="TakesNull"/>).</summary>
    private string Member(IParameterSymbol member) =>
        member.Type.IsReferenceType ? Core(member.Type, register: true) + (TakesNull(member) ? "?" : "") : Ref(member.Type, held: true, register: true);

    /// <summary>
    /// Whether the wire takes null for a record's member, as <c>RespectNullableAnnotations</c> reads it: a <c>Nullable</c>
    /// value, a reference unless annotated not null, and a member its record declares as a type parameter by the parameter,
    /// not its argument (which isn't in the type at run time), so unless the parameter is constrained <c>class</c> or
    /// <c>notnull</c> and the member isn't <c>T?</c>.
    /// </summary>
    internal static bool TakesNull(IParameterSymbol member)
    {
        if (member.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T })
        {
            return true;
        }
        if (!member.Type.IsReferenceType)
        {
            return false;
        }
        if (member.OriginalDefinition.Type is not ITypeParameterSymbol parameter)
        {
            return member.Type.NullableAnnotation != NullableAnnotation.NotAnnotated;
        }
        return !(parameter.HasReferenceTypeConstraint && parameter.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.NotAnnotated
            || parameter.HasNotNullConstraint) || member.OriginalDefinition.NullableAnnotation == NullableAnnotation.Annotated;
    }

    /// <summary>A record's member as the wire names it: its <c>[JsonPropertyName]</c>, or its name camel cased.</summary>
    internal static string WireName(INamedTypeSymbol record, IParameterSymbol member)
    {
        var property = record.GetMembers(member.Name).OfType<IPropertySymbol>().FirstOrDefault();
        return (property is null ? null : Argument(property, "System.Text.Json.Serialization.JsonPropertyNameAttribute")) ?? CamelCase(property?.Name ?? member.Name);
    }

    /// <summary>
    /// What the wire reads a member as when it's left out, as JSON: the parameter's default. LEVEE104 refused one the wire
    /// can't write (a struct's zero, an enum value with no name, a number that isn't finite), so each here is a value.
    /// </summary>
    private static string Default(IParameterSymbol member)
    {
        var type = member.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : member.Type;
        return member.ExplicitDefaultValue switch
        {
            null => "null",
            var value when type.TypeKind == TypeKind.Enum => Json(EnumName(Named(type, value))),
            string text => Json(text),
            char single => Json(single.ToString()),
            bool flag => flag ? "true" : "false",
            float number => number.ToString("R", CultureInfo.InvariantCulture),
            double number => number.ToString("R", CultureInfo.InvariantCulture),
            IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
            var value => throw new InvalidOperationException($"{member.Name}'s default {value} isn't a constant the contract language has."),
        };
    }

    /// <summary>The enum's member that is <paramref name="value"/>: one, since LEVEE104 refuses an alias.</summary>
    private static IFieldSymbol Named(ITypeSymbol enumType, object value) =>
        enumType.GetMembers().OfType<IFieldSymbol>().Single(f => f.HasConstantValue && Equals(f.ConstantValue, value));

    /// <summary>An enum's member as the wire writes it: its name camel cased (LEVEE104 refuses one named otherwise).</summary>
    internal static string EnumName(IFieldSymbol member) => CamelCase(member.Name);

    private static string? Argument(ISymbol symbol, string attribute) =>
        symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == attribute)?.ConstructorArguments.FirstOrDefault().Value as string;

    /// <summary>As the wire writes it in <c>$type</c>: <c>[JsonDerivedType]</c> takes a string or a number.</summary>
    private static string Discriminator(TypedConstant value) =>
        value.Value is int number ? number.ToString(CultureInfo.InvariantCulture) : Json(value.Value as string ?? "");

    /// <summary>System.Text.Json's camel case (<c>JsonNamingPolicy.CamelCase</c>), the wire's: <c>URLValue</c> is <c>urlValue</c>.</summary>
    private static string CamelCase(string name)
    {
        if (name.Length == 0 || !char.IsUpper(name[0]))
        {
            return name;
        }
        var chars = name.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (i == 1 && !char.IsUpper(chars[i]))
            {
                break;
            }
            var hasNext = i + 1 < chars.Length;
            if (i > 0 && hasNext && !char.IsUpper(chars[i + 1]))
            {
                if (chars[i + 1] == ' ')
                {
                    chars[i] = char.ToLowerInvariant(chars[i]);
                }
                break;
            }
            chars[i] = char.ToLowerInvariant(chars[i]);
        }
        return new string(chars);
    }

    private static string Json(string value)
    {
        var json = new StringBuilder("\"");
        foreach (var c in value)
        {
            json.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                < ' ' => $"\\u{(int)c:x4}",
                _ => c.ToString(),
            });
        }
        return json.Append('"').ToString();
    }
}
