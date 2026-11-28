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

    /// <summary>The contract as JSON: its input's type, its result's, and the shape of every named type they reach.</summary>
    public static string Of(INamedTypeSymbol operation, ITypeSymbol result)
    {
        var shape = new ContractShape();
        var input = shape.Core(operation, register: true);
        var answer = shape.Ref(result, held: true, register: true);
        var json = new StringBuilder().Append("{\"input\":").Append(Json(input)).Append(",\"result\":").Append(Json(answer)).Append(",\"types\":{");
        json.Append(string.Join(",", shape._types.Select(t => $"{Json(t.Key)}:{t.Value}")));
        return json.Append("}}").ToString();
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
        if (ContractLanguage.ScalarNames.TryGetValue(OperationGenerator.MetadataName(named), out var scalar))
        {
            return scalar;
        }
        if (ContractLanguage.Collections.Contains(OperationGenerator.MetadataName(named.OriginalDefinition)))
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
            var values = type.GetMembers().OfType<IFieldSymbol>().Where(f => f.IsConst)
                .Select(f => Argument(f, "System.Text.Json.Serialization.JsonStringEnumMemberNameAttribute") ?? CamelCase(f.Name));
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
        // A plain positional record: its members are its constructor's parameters, the compiler's copy constructor aside.
        var constructor = type.InstanceConstructors
            .Where(c => !(c.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(c.Parameters[0].Type.OriginalDefinition, type.OriginalDefinition)))
            .OrderByDescending(c => c.Parameters.Length)
            .FirstOrDefault();
        var members = (constructor?.Parameters ?? []).Select(p =>
        {
            var property = type.GetMembers(p.Name).OfType<IPropertySymbol>().FirstOrDefault();
            var name = (property is null ? null : Argument(property, "System.Text.Json.Serialization.JsonPropertyNameAttribute")) ?? CamelCase(property?.Name ?? p.Name);
            // What a generic record declares as its type parameter, the wire reads without its argument's annotation.
            var held = p.OriginalDefinition.Type is not ITypeParameterSymbol;
            return $"{{\"name\":{Json(name)},\"type\":{Json(Ref(p.Type, held, register: true))},\"required\":{(p.HasExplicitDefaultValue ? "false" : "true")}}}";
        });
        return $"{{\"kind\":\"record\",\"members\":[{string.Join(",", members)}]}}";
    }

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
