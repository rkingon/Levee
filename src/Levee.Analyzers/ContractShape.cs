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

    /// <summary>
    /// The contract as JSON: its input's type, its result's, whether a key's retry is answered what was kept
    /// (<paramref name="replayable"/>), and the shape of every named type they reach.
    /// </summary>
    public static string Of(INamedTypeSymbol operation, ITypeSymbol result, bool replayable)
    {
        var shape = new ContractShape();
        var input = shape.Core(operation, register: true);
        var answer = shape.Ref(result, register: true);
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
    /// What a process's job keeps as JSON: its input's type, each step's name (null where it's computed) and result, and the
    /// shape of every named type they reach. Each is read back by its type alone, whose own arguments are lost at run time,
    /// so they're published taking null (<see cref="Erased"/>), as the wire holds them.
    /// </summary>
    public static string OfProcess(ITypeSymbol input, IEnumerable<(string? Name, ITypeSymbol Result)> steps, Compilation compilation)
    {
        var shape = new ContractShape();
        var kept = shape.Core(Erased(input, compilation), register: true);
        var json = new StringBuilder().Append("{\"input\":").Append(Json(kept)).Append(",\"steps\":[");
        json.Append(string.Join(",", steps
            .Select(s => (s.Name, Result: shape.Ref(Erased(s.Result, compilation), register: true)))
            .Distinct()
            .OrderBy(s => s.Name ?? "", StringComparer.Ordinal).ThenBy(s => s.Result, StringComparer.Ordinal)
            .Select(s => $"{{\"name\":{(s.Name is null ? "null" : Json(s.Name))},\"result\":{Json(s.Result)}}}")));
        json.Append("],\"types\":{").Append(string.Join(",", shape._types.Select(t => $"{Json(t.Key)}:{t.Value}")));
        return json.Append("}}").ToString();
    }

    /// <summary>A type read back by its runtime type alone: every reference among its arguments, at any depth, takes null.</summary>
    internal static ITypeSymbol Erased(ITypeSymbol type, Compilation compilation)
    {
        ITypeSymbol Opened(ITypeSymbol argument) =>
            Erased(argument, compilation) is var erased && erased.IsReferenceType ? erased.WithNullableAnnotation(NullableAnnotation.Annotated) : erased;
        return type switch
        {
            INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } => type,
            IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte } => type,
            IArrayTypeSymbol array => compilation.CreateArrayTypeSymbol(Opened(array.ElementType),
                    elementNullableAnnotation: array.ElementType.IsReferenceType ? NullableAnnotation.Annotated : NullableAnnotation.NotAnnotated)
                .WithNullableAnnotation(type.NullableAnnotation),
            // A parameter held to not-null (class, notnull) takes none whatever its argument, at every place it's used.
            INamedTypeSymbol { IsGenericType: true } named => named.ConstructedFrom.Construct(
                [.. named.TypeArguments.Select((t, i) => Refuses(named.TypeParameters[i]) ? Erased(t, compilation) : Opened(t))],
                [.. named.TypeArguments.Select((t, i) => t.IsReferenceType && !Refuses(named.TypeParameters[i]) ? NullableAnnotation.Annotated : NullableAnnotation.NotAnnotated)])
                .WithNullableAnnotation(type.NullableAnnotation),
            _ => type,
        };
    }

    /// <summary>
    /// A type as the catalog names it, <c>?</c> where the wire takes null: a value type that's <c>Nullable</c>, and a reference
    /// unless it's annotated not null, at every depth (a list's items, a map's values, a generic record's arguments), as the
    /// contract wire holds it.
    /// </summary>
    private string Ref(ITypeSymbol type, bool register)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            return Core(nullable.TypeArguments[0], register) + "?";
        }
        var core = Core(type, register);
        return type.IsReferenceType && type.NullableAnnotation != NullableAnnotation.NotAnnotated ? core + "?" : core;
    }

    /// <summary>
    /// Where a type takes null at every depth, as the descriptor carries it (<c>ContractNulls</c>): <c>!</c> or <c>?</c> for
    /// the place, then its arguments in angle brackets, an array's item, else its generic arguments, an outer type's first.
    /// </summary>
    internal static string Nulls(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            return "?" + Below(nullable.TypeArguments[0]);
        }
        return (type.IsReferenceType && type.NullableAnnotation != NullableAnnotation.NotAnnotated ? "?" : "!") + Below(type);

        static string Below(ITypeSymbol type)
        {
            var arguments = type switch
            {
                IArrayTypeSymbol array => [array.ElementType],
                INamedTypeSymbol named => AllArguments(named),
                _ => [],
            };
            return arguments.Count == 0 ? "" : $"<{string.Join(",", arguments.Select(Nulls))}>";
        }

        static List<ITypeSymbol> AllArguments(INamedTypeSymbol named) =>
            [.. named.ContainingType is { } outer ? AllArguments(outer) : [], .. named.TypeArguments];
    }

    private string Core(ITypeSymbol type, bool register)
    {
        if (type is IArrayTypeSymbol { Rank: 1, ElementType.SpecialType: SpecialType.System_Byte })
        {
            return ContractLanguage.BinaryName;
        }
        if (type is IArrayTypeSymbol array)
        {
            return $"list<{Ref(array.ElementType, register)}>";
        }
        var named = (INamedTypeSymbol)type;
        if (OperationGenerator.MetadataName(named) is { } name && ContractLanguage.ScalarNames.TryGetValue(name, out var scalar))
        {
            return scalar;
        }
        if (OperationGenerator.MetadataName(named.OriginalDefinition) is { } collection && ContractLanguage.Collections.Contains(collection))
        {
            return named.TypeArguments.Length == 1
                ? $"list<{Ref(named.TypeArguments[0], register)}>"
                // A key is never null: it's a property name.
                : $"map<{Core(named.TypeArguments[0], register)}, {Ref(named.TypeArguments[1], register)}>";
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
            name.Append('<').Append(string.Join(", ", type.TypeArguments.Select(a => Ref(a, register: false)))).Append('>');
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
            var unit = UnitOf(type) is { } counted ? $",\"unit\":{Json(counted)}" : "";
            return $"{{\"kind\":\"value\",\"wire\":{Json(Core(scalar, register: true))},\"format\":{Named("Format")},\"pattern\":{Named("Pattern")}{unit}}}";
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
            var said = Described(type.GetMembers(p.Name).OfType<IPropertySymbol>().FirstOrDefault()) ?? VocabularyOf(type.ContainingAssembly)?.Describe(wire);
            var description = said is null ? "" : $",\"description\":{Json(said)}";
            var unit = UnitOf(type, p) is { } counted && !(Counted(p.Type) is { } number && UnitOf(number) == counted) ? $",\"unit\":{Json(counted)}" : "";
            var marks = type.GetMembers(p.Name).OfType<IPropertySymbol>().FirstOrDefault() is { } property
                ? $"{(Marked(property, "Levee.SecretAttribute") ? ",\"secret\":true" : "")}{(Marked(property, "Levee.PersonalAttribute") ? ",\"personal\":true" : "")}" : "";
            return $"{{\"name\":{Json(wire)},\"type\":{Json(Member(p))}{fallback}{description}{unit}{marks}}}";
        });
        var retired = Retired(type).OfType<string>().OrderBy(n => n, StringComparer.Ordinal).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var history = retired.Count == 0 ? "" : $",\"retired\":[{string.Join(",", retired.Select(Json))}]";
        return $"{{\"kind\":\"record\",\"members\":[{string.Join(",", members)}]{history}}}";
    }

    private readonly Dictionary<IAssemblySymbol, Vocabulary?> _vocabularies = new(SymbolEqualityComparer.Default);

    private Vocabulary? VocabularyOf(IAssemblySymbol assembly)
    {
        if (!_vocabularies.TryGetValue(assembly, out var vocabulary))
        {
            _vocabularies[assembly] = vocabulary = Vocabulary.Of(assembly);
        }
        return vocabulary;
    }

    private static bool Marked(IPropertySymbol member, string attribute) => member.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == attribute);

    /// <summary>A member's own <c>[Description]</c>, as the schemas read it: an empty one says nothing.</summary>
    internal static string? Described(ISymbol? symbol) =>
        symbol?.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "System.ComponentModel.DescriptionAttribute")?.ConstructorArguments
            .FirstOrDefault().Value is string { Length: > 0 } text ? text : null;

    /// <summary>What a member's numbers are counted in, its property's <c>[Unit]</c>; null with none.</summary>
    internal static string? UnitOf(INamedTypeSymbol record, IParameterSymbol member) =>
        record.GetMembers(member.Name).OfType<IPropertySymbol>().FirstOrDefault() is { } property ? UnitOf(property) : null;

    /// <summary>A property's or a value object's <c>[Unit]</c>: null with none, and empty where it names none, for LEVEE104 to refuse.</summary>
    internal static string? UnitOf(ISymbol symbol) =>
        symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "Levee.UnitAttribute") is { } unit
            ? unit.ConstructorArguments.FirstOrDefault().Value as string ?? ""
            : null;

    /// <summary>
    /// What a member's unit counts, as the catalog lists it: the member when it's a number (or a value object written as
    /// one), else a list's items when they are; null for anything else. <c>byte[]</c> is the scalar <c>bytes</c>, and a
    /// dictionary isn't a list.
    /// </summary>
    internal static ITypeSymbol? Counted(ITypeSymbol type)
    {
        var place = Underlying(type);
        if (Counts(place))
        {
            return place;
        }
        var item = place switch
        {
            IArrayTypeSymbol { Rank: 1 } array when array.ElementType.SpecialType != SpecialType.System_Byte => array.ElementType,
            INamedTypeSymbol { TypeArguments.Length: 1 } named when OperationGenerator.MetadataName(named.OriginalDefinition) is { } collection
                && ContractLanguage.Collections.Contains(collection) => named.TypeArguments[0],
            _ => null,
        };
        return item is not null && Counts(Underlying(item)) ? Underlying(item) : null;

        static bool Counts(ITypeSymbol type) =>
            Number(type) || type.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "Levee.ValueObjectAttribute") is { } value
                && value.ConstructorArguments.FirstOrDefault().Value is ITypeSymbol wire && Number(Underlying(wire));
    }

    internal static ITypeSymbol Underlying(ITypeSymbol type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : type;

    internal static bool Number(ITypeSymbol type) =>
        type.SpecialType is SpecialType.System_SByte or SpecialType.System_Byte or SpecialType.System_Int16 or SpecialType.System_UInt16
            or SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64
            or SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal;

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
        member.Type.IsReferenceType ? Core(member.Type, register: true) + (TakesNull(member) ? "?" : "") : Ref(member.Type, register: true);

    /// <summary>
    /// Whether the wire takes null for a record's member: a <c>Nullable</c> value, a reference unless annotated not null, and
    /// a member its record declares as a type parameter as <c>T?</c>, or by its argument (<c>Box&lt;string&gt;</c>'s takes none)
    /// unless the parameter is constrained <c>class</c> or <c>notnull</c>, which takes none whatever the argument.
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
        return member.OriginalDefinition.Type.NullableAnnotation == NullableAnnotation.Annotated
            || !Refuses(parameter) && member.Type.NullableAnnotation != NullableAnnotation.NotAnnotated;
    }

    /// <summary>Whether a type parameter is held to not-null by its constraint (<c>class</c>, <c>notnull</c>), whatever its argument.</summary>
    private static bool Refuses(ITypeParameterSymbol parameter) =>
        parameter.HasReferenceTypeConstraint && parameter.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.NotAnnotated
        || parameter.HasNotNullConstraint;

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
    internal static string CamelCase(string name)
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
