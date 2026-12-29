using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Levee.Analyzers;

public sealed partial class OperationGenerator
{
    private static readonly HashSet<string> UntypedNames =
    [
        "System.Text.Json.JsonElement", "System.Text.Json.JsonDocument", "System.Text.Json.Nodes.JsonNode", "System.Text.Json.Nodes.JsonObject",
        "System.Text.Json.Nodes.JsonArray", "System.Text.Json.Nodes.JsonValue", "System.Array",
        "System.Collections.Specialized.OrderedDictionary", "System.Collections.Specialized.HybridDictionary",
        "System.Collections.Specialized.ListDictionary",
    ];

    // Non-generic collections (ArrayList, Hashtable, IEnumerable) and the dynamic types (ExpandoObject) hold objects.
    private static bool IsUntypedNamespace(ITypeSymbol type) =>
        type.ContainingNamespace?.ToDisplayString() is "System.Collections" or "System.Dynamic";

    /// <summary>
    /// A type's full metadata name, as <see cref="ContractLanguage"/> names the framework's (System.Int32,
    /// System.Collections.Generic.List`1, a nested one's holder in it), or null for a type of the app's: declared in source, or
    /// by a roled assembly. The runtime check reads the same from <c>Type.FullName</c>, so the two can't name a type apart.
    /// </summary>
    internal static string? MetadataName(INamedTypeSymbol type) =>
        !type.DeclaringSyntaxReferences.IsEmpty || Roles.Of(type.ContainingAssembly) != Role.None ? null : FullName(type);

    private static string FullName(INamedTypeSymbol type) =>
        type.ContainingType is { } holder ? $"{FullName(holder)}+{type.MetadataName}"
            : type.ContainingNamespace is { IsGlobalNamespace: false } ns ? $"{ns.ToDisplayString()}.{type.MetadataName}" : type.MetadataName;

    private const string Language = "Fix: a contract is values (strings, numbers, bool, Guid, dates and times, enums, value objects), lists and "
        + "dictionaries of them, and plain positional records, record X(A a, B b), whose members are their parameters; a choice of shapes is "
        + "an abstract record with no members whose [JsonDerivedType(typeof(X), \"x\")] subtypes are plain positional records";

    /// <summary>
    /// The path to the first type in a contract outside the contract language, with what's wrong, or null. The language is small
    /// enough that a type's schema is its parameter list: values, lists and dictionaries of them, plain positional records, and
    /// a choice of them. Whatever else C# can say about a type (a constructor, an initializer, a base, a JSON attribute) is
    /// outside it, so there's nothing for the schema and the wire to disagree about.
    /// </summary>
    // stored: judged for a job to keep, where a record a Contracts project's operations carry is that project's (LEVEE104
    // judged it there), not this one's to own. own: the assembly whose records are the contract's own; this compilation's, unless
    // another's walk is being retraced. lending: judged as a [SharedRecord], which another project's contract carries whole, so
    // every record it reaches is marked too.
    internal static (string Path, string Problem)? Shapeless(ITypeSymbol type, HashSet<ITypeSymbol> seen, string path, bool input, Compilation compilation,
        bool stored = false, IAssemblySymbol? own = null, bool lending = false)
    {
        var mine = own ?? compilation.Assembly;
        var here = path.Length == 0 ? type.ToDisplayString() : path;
        if (!seen.Add(type))
        {
            return null;
        }
        if (type is IArrayTypeSymbol array)
        {
            return array.Rank == 1 ? Shapeless(array.ElementType, seen, path, input, compilation, stored, own, lending) : (here, $"is a many-dimensional array. Fix: an array of arrays");
        }
        if (type is not INamedTypeSymbol named)
        {
            return (here, $"is {type.ToDisplayString()}, which isn't in the contract language. {Language}");
        }
        if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return Shapeless(named.TypeArguments[0], seen, path, input, compilation, stored, own, lending);
        }
        var name = MetadataName(named);
        if (named.TypeKind == TypeKind.Enum)
        {
            var values = named.GetMembers().OfType<IFieldSymbol>().Where(f => f.HasConstantValue).ToList();
            var json = named.GetAttributes().Concat(values.SelectMany(f => f.GetAttributes())).FirstOrDefault(a => JsonAttribute(a));
            return ContractLanguage.EnumProblem(named.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.FlagsAttribute"),
                    json?.AttributeClass!.Name, [.. values.Select(f => (f.Name, f.ConstantValue, ContractShape.EnumName(f)))]) is { } problem
                ? (here, problem)
                : null;
        }
        if (name is not null && (ContractLanguage.Scalars.Contains(name)
            || named.ContainingType is null && named.ContainingAssembly.Name == "Levee" && ContractLanguage.LeveeRecords.Contains(name)))
        {
            return null;
        }
        if (MetadataName(named.OriginalDefinition) is { } collection && ContractLanguage.Collections.Contains(collection))
        {
            if (named.TypeArguments.Length == 2 && named.TypeArguments[0] is var key && key.TypeKind != TypeKind.Enum
                && !(key is INamedTypeSymbol keyType && MetadataName(keyType) is { } keyName && ContractLanguage.Key(keyName)))
            {
                return (here, $"is a dictionary keyed by {key.ToDisplayString()}. Fix: key it by a string, number, Guid, date or enum");
            }
            return named.TypeArguments.Select(t => Shapeless(t, seen, path, input, compilation, stored, own, lending)).FirstOrDefault(p => p is not null);
        }
        // A value object: one scalar, written by its own converter, on its type.
        var declared = named.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "Levee.ValueObjectAttribute");
        var converted = named.GetAttributes().Any(a => JsonAttribute(a, "JsonConverterAttribute"));
        if (declared is not null || converted)
        {
            return declared is null
                ? (here, "is written by a converter of its own, which no schema can read. Fix: say what it writes on the type, [ValueObject(typeof(string))] (with Format or Pattern if it has one)")
                : !converted
                    ? (here, "is a [ValueObject] with no converter of its own. Fix: put the converter that writes it as that scalar on the type, [JsonConverter(typeof(<YourConverter>))] beside [ValueObject]")
                    : declared.ConstructorArguments.FirstOrDefault().Value is ITypeSymbol wire
                        && (wire is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : wire) is var scalar
                        ? scalar.TypeKind == TypeKind.Enum
                            ? (here, $"is a value object written as the enum {scalar.Name}, whose names the catalog doesn't show through it. Fix: make the member's "
                                + $"type {scalar.Name} itself, or write the value object as a string, [ValueObject(typeof(string))]")
                            : !(scalar is INamedTypeSymbol wired && MetadataName(wired) is { } wireName && ContractLanguage.ValueWires.Contains(wireName))
                                ? (here, $"is a value object written as {scalar.ToDisplayString()}, which isn't one JSON value. Fix: [ValueObject(typeof(string))], or a number, bool, Guid or date")
                                : Uncounted(named, scalar) is { } uncounted ? (here, uncounted) : null
                        : null;
        }
        if (ContractShape.UnitOf(named) is { } onRecord)
        {
            var unit = string.IsNullOrWhiteSpace(onRecord) ? "<YourUnit>" : onRecord;
            return (here, $"carries [Unit(\"{onRecord}\")], but a record isn't a number: a unit says what a number is counted in. Fix: take the [Unit] off {named.Name}, "
                + $"and say it on the member it counts, [property: Unit(\"{unit}\")]");
        }
        if (named.ContainingNamespace?.ToDisplayString() is "System" || named.ContainingNamespace?.ToDisplayString().StartsWith("System.", StringComparison.Ordinal) == true
            || !named.IsRecord || named.TypeKind != TypeKind.Class)
        {
            return (here, $"is {named.ToDisplayString()}, which isn't in the contract language. {Language}");
        }
        var marked = IsShared(named);
        var foreign = !SymbolEqualityComparer.Default.Equals(named.ContainingAssembly, mine);
        // Its members are walked on under the same rule, so what's reached doesn't turn on which record was met first.
        var lent = foreign && marked && Roles.Of(named.ContainingAssembly) == Role.Contracts;
        if (lending && !marked && !foreign)
        {
            return (here, $"is {named.Name}, which a [SharedRecord] carries and isn't one, so a contract in another project would be refused it. Fix: mark {named.Name} [SharedRecord] too");
        }
        if (stored && foreign && !lent && Roles.Of(named.ContainingAssembly) == Role.Contracts)
        {
            return Judged(named.ContainingAssembly, compilation).Contains(named)
                ? null
                : (here, $"is {named.ContainingAssembly.Name}'s, and no operation there carries it, so LEVEE104 never judged it. Fix: declare what a job keeps "
                    + "as a plain positional record beside the process (record X(A a, B b)), or keep a contract's own record that an operation carries");
        }
        if (foreign && !lent)
        {
            return (here, $"is {named.ContainingAssembly.Name}'s, not this contract's own. Fix: declare the contract's own record beside the operation (mapping in the handler), or carry the value as a value object or an enum; "
                + "a record several Contracts projects carry is declared once, [SharedRecord], in a Contracts project they reference");
        }
        // A choice of shapes says only which subtypes it is; anything more, the subtype says.
        var subtypes = named.GetAttributes().Where(a => JsonAttribute(a, "JsonDerivedTypeAttribute")).ToList();
        if (named.GetAttributes().FirstOrDefault(a => JsonAttribute(a) && !(named.IsAbstract && JsonAttribute(a, "JsonDerivedTypeAttribute"))) is { } attribute)
        {
            return (here, $"carries [{attribute.AttributeClass!.Name.Replace("Attribute", "")}], which changes how the wire reads it apart from what its schema says. {Language}");
        }
        if (named.IsAbstract)
        {
            if (ContractLanguage.RetiredProblem(choice: true, ContractShape.Retired(named), []) is { } retiredChoice)
            {
                return (here, retiredChoice);
            }
            if (named.BaseType?.SpecialType != SpecialType.System_Object || Declares(named) || subtypes.Count == 0
                || named.GetMembers().OfType<IPropertySymbol>().Any(p => !p.IsStatic && Seen(p))
                || subtypes.Any(d => d.ConstructorArguments.Length < 2 || !SymbolEqualityComparer.Default.Equals((d.ConstructorArguments[0].Value as INamedTypeSymbol)?.BaseType, named)))
            {
                return (here, $"isn't a choice of shapes the wire reads: an abstract record with no members and no base, each subtype deriving from it and named by a discriminator. {Language}");
            }
            // A case is one subtype under one discriminator, each way: "1" and 1 are two discriminators on the wire, and two
            // subtypes under one leave a reader no way to tell them apart; one subtype under two the wire refuses to configure.
            if (subtypes.GroupBy(d => (d.ConstructorArguments[1].Type?.SpecialType, d.ConstructorArguments[1].Value)).FirstOrDefault(g => g.Count() > 1) is { } shared)
            {
                return (here, $"names {string.Join(" and ", shared.Select(d => ((ITypeSymbol)d.ConstructorArguments[0].Value!).Name))} by one discriminator, "
                    + $"{shared.First().ConstructorArguments[1].ToCSharpString()}, so a reader can't tell which it was sent. Fix: give each [JsonDerivedType] a discriminator of its own");
            }
            if (subtypes.GroupBy(d => (ISymbol)d.ConstructorArguments[0].Value!, SymbolEqualityComparer.Default).FirstOrDefault(g => g.Count() > 1) is { } twice)
            {
                return (here, $"names {twice.Key.Name} by {string.Join(" and ", twice.Select(d => d.ConstructorArguments[1].ToCSharpString()))}, and the wire can't "
                    + "write one case under two names. Fix: name each subtype by one [JsonDerivedType]");
            }
            if (subtypes.Select(d => (INamedTypeSymbol)d.ConstructorArguments[0].Value!).Select(t => ContractLanguage.CaseProblem(t.Name, ShapeOf(t))).FirstOrDefault(p => p is not null) is { } uncased)
            {
                return (here, uncased);
            }
            return subtypes.Select(d => (ITypeSymbol)d.ConstructorArguments[0].Value!).Select(t => Shapeless(t, seen, path, input, compilation, stored, own, lending)).FirstOrDefault(p => p is not null);
        }
        if (named.BaseType is { SpecialType: not SpecialType.System_Object } baseType
            && !(baseType.IsAbstract && baseType.GetAttributes().Any(a => JsonAttribute(a, "JsonDerivedTypeAttribute") && SymbolEqualityComparer.Default.Equals(a.ConstructorArguments.FirstOrDefault().Value as ITypeSymbol, named))))
        {
            return (here, $"derives from {baseType.Name}: a record's only base is the choice of shapes that names it. {Language}");
        }
        if (lending && named.BaseType is { SpecialType: not SpecialType.System_Object } choice && !IsShared(choice))
        {
            return (here, $"is a case of {choice.Name}, which isn't a [SharedRecord], so what {named.Name} takes from it is judged nowhere. Fix: mark {choice.Name} [SharedRecord] too");
        }
        if (Declares(named))
        {
            return (here, $"declares a member or constructor besides its parameters, which decides on its own what the wire reads or writes. {Language}");
        }
        var positional = ContractShape.Positional(named).ToList();
        if (positional.GroupBy(p => ContractShape.WireName(named, p), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } collide)
        {
            return (here, $"writes {string.Join(" and ", collide.Select(p => p.Name))} under one name, {collide.Key}, which the wire reads whatever its case, so "
                + "it can't tell them apart. Fix: give each member a wire name of its own ([property: JsonPropertyName(\"<your-wire-name>\")])");
        }
        if (ContractLanguage.RetiredProblem(choice: false, ContractShape.Retired(named), [.. positional.Select(p => (p.Name, ContractShape.WireName(named, p)))]) is { } retired)
        {
            return (here, retired);
        }
        foreach (var parameter in positional)
        {
            if ((Unwritable(parameter) ?? Unmeasured(named, parameter)) is { } problem)
            {
                return (path.Length == 0 ? parameter.Name : $"{path}.{parameter.Name}", problem);
            }
        }
        foreach (var member in named.GetMembers().OfType<IPropertySymbol>().Where(p => !p.IsStatic && p.DeclaredAccessibility == Accessibility.Public))
        {
            var at = path.Length == 0 ? member.Name : $"{path}.{member.Name}";
            if (member.GetAttributes().FirstOrDefault(a => JsonAttribute(a) && !ContractLanguage.MemberAttributes.Contains(a.AttributeClass!.Name)) is { } onMember)
            {
                return (at, $"carries [{onMember.AttributeClass!.Name.Replace("Attribute", "")}], which changes how the wire reads it apart from what its schema says. {Language}");
            }
            if (Shapeless(member.Type, seen, at, input, compilation, stored, own, lending) is { } found)
            {
                return found;
            }
        }
        return null;
    }

    /// <summary>
    /// Why a member's <c>[Unit]</c> says nothing a reader can count by, or null: a unit with no name, one on what isn't a number
    /// (an integer, a decimal, a floating point or a value object written as one, nullable or not) or a list of them, or one
    /// its value object's type contradicts.
    /// </summary>
    private static string? Unmeasured(INamedTypeSymbol record, IParameterSymbol member)
    {
        if (ContractShape.UnitOf(record, member) is not { } unit)
        {
            return null;
        }
        if (string.IsNullOrWhiteSpace(unit))
        {
            return "carries a [Unit] that names none, so a reader has nothing to read the value by. Fix: name what it's counted in, [property: Unit(\"<YourUnit>\")]";
        }
        if (ContractShape.Counted(member.Type) is not { } counted)
        {
            var type = ContractShape.Underlying(member.Type);
            return $"carries [Unit(\"{unit}\")] but is a {type.ToDisplayString()}, not a number or a list of them: a unit says what a number is counted in. Fix: take the [Unit] off it, "
                + "or carry the amount as a number (an integer, a decimal or a floating point), or a list of them, with the unit on it";
        }
        // One that agrees says nothing its type doesn't; the catalog publishes it once, on the type.
        return ContractShape.UnitOf(counted) is { } own && !string.IsNullOrWhiteSpace(own) && own != unit
            ? $"carries [Unit(\"{unit}\")], but its type {counted.Name} is counted in {own}, so a reader can't tell which it is. Fix: take the [Unit] off the member; "
                + $"a value in another unit than {counted.Name}'s is a type of its own"
            : null;
    }

    /// <summary>
    /// Why a value object's own <c>[Unit]</c> says nothing a reader can count by, or null: one naming none, or on a value not
    /// written as a number. A unit that varies from one value to the next (an amount and its currency) is data, not a type's.
    /// </summary>
    private static string? Uncounted(INamedTypeSymbol value, ITypeSymbol wire)
    {
        if (ContractShape.UnitOf(value) is not { } unit)
        {
            return null;
        }
        if (string.IsNullOrWhiteSpace(unit))
        {
            return $"carries a [Unit] that names none, so a reader has nothing to read it by. Fix: name what it's counted in, [Unit(\"<YourUnit>\")] on {value.Name}";
        }
        return ContractShape.Number(wire)
            ? null
            : $"is a value object written as {wire.ToDisplayString()} that carries [Unit(\"{unit}\")]: a unit says what a number is counted in. Fix: take the [Unit] off {value.Name}, "
                + "or write it as a number, [ValueObject(typeof(decimal))]; a value whose unit varies from one to the next (an amount and its currency) is a record of both, "
                + "record <YourAmount>(decimal Amount, string Currency)";
    }

    /// <summary>What a type of the app's is to the catalog, as <see cref="ContractShape"/> describes it.</summary>
    private static ContractLanguage.Shape ShapeOf(INamedTypeSymbol type) =>
        type.TypeKind == TypeKind.Enum ? ContractLanguage.Shape.Enum
        : type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "Levee.ValueObjectAttribute" || JsonAttribute(a, "JsonConverterAttribute")) ? ContractLanguage.Shape.Value
        : type.IsAbstract ? ContractLanguage.Shape.Choice
        : ContractLanguage.Shape.Record;

    /// <summary>
    /// Why a member's default isn't a value the wire writes and reads back as itself, so the published catalog can't show what
    /// a caller who leaves it out is sent as, or null: a struct's zero (only its converter knows its JSON), null where the member
    /// takes none (read in, it can't be written back out), an enum value with no name, a number JSON has none for, text JSON
    /// can't carry.
    /// </summary>
    private static string? Unwritable(IParameterSymbol member)
    {
        if (!member.HasExplicitDefaultValue)
        {
            return null;
        }
        var nullable = member.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
        var type = nullable ? ((INamedTypeSymbol)member.Type).TypeArguments[0] : member.Type;
        return member.ExplicitDefaultValue switch
        {
            null when member.Type.IsValueType && !nullable =>
                $"defaults to {type.ToDisplayString()}'s zero (= default), which its converter writes as it likes, so no schema can show what a caller that leaves it out "
                + "is read as. Fix: no default, or make it nullable and default to null",
            null when !ContractShape.TakesNull(member) =>
                "defaults to null, which the member doesn't take: a caller that leaves it out is read with a null the wire refuses to write back. "
                + "Fix: make it nullable, or default to a value",
            string text when Unpaired(text) => "defaults to text with half a surrogate pair, which JSON can't carry. Fix: a default of whole characters, or none",
            char single when char.IsSurrogate(single) => "defaults to half a surrogate pair, which JSON can't carry. Fix: a default of a whole character, or none",
            double number when double.IsNaN(number) || double.IsInfinity(number) => NotFinite(number.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            float number when float.IsNaN(number) || float.IsInfinity(number) => NotFinite(number.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            { } value when type.TypeKind == TypeKind.Enum && !type.GetMembers().OfType<IFieldSymbol>().Any(f => f.HasConstantValue && Equals(f.ConstantValue, value)) =>
                $"defaults to {value}, which names no member of {type.Name}, and the wire writes an enum by its name. Fix: default to one of its members, or have no default",
            _ => null,
        };

        static string NotFinite(string number) =>
            $"defaults to {number}, which the wire can't write: it writes numbers as JSON numbers, and JSON has none for it. Fix: a finite default, or none";

        static bool Unpaired(string text)
        {
            for (var i = 0; i < text.Length; i++)
            {
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    i++;
                }
                else if (char.IsSurrogate(text[i]))
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>A System.Text.Json attribute (of the given name), or one a library derives from one.</summary>
    private static bool JsonAttribute(AttributeData attribute, string? name = null)
    {
        for (var t = attribute.AttributeClass; t is not null; t = t.BaseType)
        {
            if (t.ContainingNamespace?.ToDisplayString() == "System.Text.Json.Serialization" && (name is null || t.Name == name))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Whether a record declares anything the wire would see besides its positional parameters: a public property or field (or
    /// one [JsonInclude] adds), or a constructor of its own. A private member, or an interface's implemented explicitly, it doesn't.
    /// </summary>
    private static bool Declares(INamedTypeSymbol record) =>
        record.GetMembers().Any(m => !m.IsStatic && m.DeclaringSyntaxReferences.Any(r => r.GetSyntax() switch
        {
            Microsoft.CodeAnalysis.CSharp.Syntax.PropertyDeclarationSyntax property => property.ExplicitInterfaceSpecifier is null && Seen(m),
            Microsoft.CodeAnalysis.CSharp.Syntax.VariableDeclaratorSyntax => m is IFieldSymbol && Seen(m),
            Microsoft.CodeAnalysis.CSharp.Syntax.ConstructorDeclarationSyntax => true,
            _ => false,
        }));

    private static bool Seen(ISymbol member) =>
        member.DeclaredAccessibility == Accessibility.Public || member.GetAttributes().Any(a => JsonAttribute(a, "JsonIncludeAttribute"));

    /// <summary>The path to the first member of an input, at any depth, typed as anything at all (object, raw JSON, dynamic), or null.</summary>
    private static string? Untyped(ITypeSymbol type, HashSet<ITypeSymbol> seen, string path)
    {
        if (type.SpecialType == SpecialType.System_Object || type.TypeKind == TypeKind.Dynamic || UntypedNames.Contains(type.OriginalDefinition.ToDisplayString())
            || IsUntypedNamespace(type))
        {
            return path.Length == 0 ? type.ToDisplayString() : path;
        }
        if (!seen.Add(type))
        {
            return null;
        }
        if (type is IArrayTypeSymbol array)
        {
            return Untyped(array.ElementType, seen, path);
        }
        if (type is not INamedTypeSymbol named)
        {
            return null;
        }
        foreach (var argument in named.TypeArguments)
        {
            if (Untyped(argument, seen, path) is { } inArgument)
            {
                return inArgument;
            }
        }
        // The BCL's own types (string, DateTimeOffset, collections) are typed; the app's are walked.
        if (named.ContainingNamespace?.ToDisplayString() is { } ns && (ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal)))
        {
            return null;
        }
        // An interface's members include those it inherits.
        var declared = named.TypeKind == TypeKind.Interface ? named.AllInterfaces.Prepend(named).SelectMany(i => i.GetMembers()) : named.GetMembers();
        foreach (var member in declared)
        {
            var at = path.Length == 0 ? member.Name : $"{path}.{member.Name}";
            if (Wired(member) is { } memberType && Untyped(memberType, seen, at) is { } found)
            {
                return found;
            }
        }
        foreach (var derived in named.GetAttributes().Where(a => a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonDerivedTypeAttribute"))
        {
            if (derived.ConstructorArguments.FirstOrDefault().Value is ITypeSymbol subtype && Untyped(subtype, seen, path) is { } inDerived)
            {
                return inDerived;
            }
        }
        if (named.BaseType is { SpecialType: not SpecialType.System_Object } baseType && Untyped(baseType, seen, path) is { } inBase)
        {
            return inBase;
        }
        // A collection of the app's own carries its items by the interface it implements (IEnumerable<object>), or none at all.
        if (named.AllInterfaces.Any(i => i.ToDisplayString() == "System.Collections.IEnumerable")
            && !named.AllInterfaces.Any(i => i.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.IEnumerable<T>"))
        {
            return path.Length == 0 ? type.ToDisplayString() : path;
        }
        foreach (var contract in named.AllInterfaces.Where(i => i.ContainingNamespace?.ToDisplayString() != "Levee"))
        {
            foreach (var argument in contract.TypeArguments)
            {
                if (Untyped(argument, seen, path) is { } inContract)
                {
                    return inContract;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// The member's type if System.Text.Json carries it, as its default member selection does: a public property, or a field
    /// or non-public property [JsonInclude] adds, unless [JsonIgnore] always drops it. Null for anything else.
    /// </summary>
    private static ITypeSymbol? Wired(ISymbol member)
    {
        if (member.IsStatic || member.IsImplicitlyDeclared)
        {
            return null;
        }
        var attributes = member.GetAttributes();
        // A condition other than Always (WhenWritingNull, WhenWritingDefault) still carries the member some of the time.
        if (attributes.Any(a => a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonIgnoreAttribute"
            && a.NamedArguments.All(n => n.Key != "Condition" || n.Value.Value is 1)))
        {
            return null;
        }
        var included = attributes.Any(a => a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonIncludeAttribute");
        return member switch
        {
            IPropertySymbol { IsIndexer: false } p when p.DeclaredAccessibility == Accessibility.Public || included => p.Type,
            IFieldSymbol f when included => f.Type,
            _ => null,
        };
    }

    private static IEnumerable<INamedTypeSymbol> Bases(INamedTypeSymbol type)
    {
        for (var t = type.BaseType; t is not null; t = t.BaseType)
        {
            yield return t;
        }
    }

    private static bool IsShared(INamedTypeSymbol type) => type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == Known.SharedRecordAttribute);

    /// <summary>
    /// Each <c>[SharedRecord]</c> this project declares, judged here whether or not an operation carries it: a constructor or a
    /// member of its own shows in its source alone, which no project referencing it has.
    /// </summary>
    private static List<INamedTypeSymbol> SharedRecords(List<INamedTypeSymbol> own, Role role, Compilation compilation, SourceProductionContext context)
    {
        var declared = new List<INamedTypeSymbol>();
        foreach (var type in own.Where(IsShared))
        {
            void Report(string problem) => context.ReportDiagnostic(Diagnostic.Create(Descriptors.MalformedOperation, type.Locations.FirstOrDefault() ?? Location.None,
                type.ToDisplayString(), problem));
            if (role != Role.Contracts)
            {
                Report($"a [SharedRecord] is part of the contracts that carry it, but it's declared in a {role} project. Fix: declare it in a Contracts project the others "
                    + "reference; a type with rules of its own stays here, unmarked, and a handler maps one to the other");
            }
            else if (ShapeOf(type) is ContractLanguage.Shape.Value)
            {
                Report("a value object travels in any contract already. Fix: take the [SharedRecord] off it");
            }
            else if (type.IsGenericType)
            {
                Report($"a [SharedRecord] is judged as it's declared, and a generic one is another record for each type it's given. Fix: declare one for each, record <YourItem>{type.Name}(...)");
            }
            else if (Untyped(type, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default), "") is { } untyped)
            {
                Report($"its {untyped} is untyped, so its schema, redaction and the strict wire can't see what it holds. Fix: give it a type of its own");
            }
            else if (Shapeless(type, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default), "", input: true, compilation, lending: true) is { } shapeless)
            {
                Report($"its {shapeless.Path} {shapeless.Problem}");
            }
            else
            {
                declared.Add(type);
            }
        }
        return declared;
    }

    /// <summary>
    /// What LEVEE104 judged as a Contracts project built: every type its walk of that project's operations reached, the
    /// walk itself retraced, so another project may take exactly those as judged and nothing the walk didn't reach.
    /// </summary>
    private static HashSet<ITypeSymbol> Judged(IAssemblySymbol contracts, Compilation compilation)
    {
        var judged = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var operation in AllTypes(contracts.GlobalNamespace).Where(t => t.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == Known.OperationAttribute)))
        {
            Shapeless(operation, judged, "", input: true, compilation, own: contracts);
            foreach (var contract in operation.AllInterfaces.Where(i => Known.Is(i, "IOperation", 1) || Known.Is(i, "ISubscription", 1)))
            {
                Shapeless(contract.TypeArguments[0], judged, "", input: false, compilation, own: contracts);
            }
        }
        return judged;
    }
}
