using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Levee.Analyzers;

/// <summary>
/// An assembly's <c>[assembly: Vocabulary(typeof(Terms))]</c>: its terms by the wire name each describes, read from the
/// source as the schemas read them from metadata (<see cref="Vocabularies"/>).
/// </summary>
internal sealed class Vocabulary
{
    private const string Attribute = "Levee.VocabularyAttribute";

    private readonly Dictionary<string, string> _terms;

    private Vocabulary(AttributeData declared, IAssemblySymbol assembly, string named, INamedTypeSymbol? type, bool required)
    {
        Declared = declared;
        Assembly = assembly;
        Named = named;
        Type = type;
        Required = required;
        Fields = type is null ? [] : [.. type.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsImplicitlyDeclared)
            .Select(f => (f, Wire(f), f.IsConst ? f.ConstantValue as string : null))];
        // Another assembly's terms are read from its metadata, where a private one isn't, and may be a later build's at run
        // time: the schemas take none of them, so neither does the catalog (LEVEE122 refuses the registration).
        _terms = Own ? Vocabularies.Terms(Fields.Select(f => (f.Wire, f.Text))) : [];
    }

    private AttributeData Declared { get; }

    private IAssemblySymbol Assembly { get; }

    /// <summary>The registration's argument as written, for a message.</summary>
    private string Named { get; }

    private INamedTypeSymbol? Type { get; }

    public bool Required { get; }

    private IReadOnlyList<(IFieldSymbol Field, string? Wire, string? Text)> Fields { get; }

    private bool Own => Type is not null && SymbolEqualityComparer.Default.Equals(Type.ContainingAssembly, Assembly);

    /// <summary>
    /// The vocabulary <paramref name="assembly"/> declares, or null when it declares none, or names a type the compiler
    /// already refuses.
    /// </summary>
    public static Vocabulary? Of(IAssemblySymbol assembly)
    {
        if (assembly.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == Attribute) is not { } declared
            || declared.ConstructorArguments.FirstOrDefault().Value is ITypeSymbol { TypeKind: TypeKind.Error })
        {
            return null;
        }
        var argument = declared.ConstructorArguments.FirstOrDefault().Value;
        return new Vocabulary(declared, assembly, argument is ITypeSymbol named ? named.ToDisplayString() : "null", argument as INamedTypeSymbol,
            declared.NamedArguments.Any(a => a.Key == "Required" && a.Value.Value is true));
    }

    /// <summary>The term for a member written as <paramref name="wire"/>, or null when there's none.</summary>
    public string? Describe(string wire) => _terms.TryGetValue(wire, out var text) ? text : null;

    /// <summary>A term's wire name, as a member's is: its <c>[JsonPropertyName]</c>, or its name camel cased; null when that attribute names none.</summary>
    private static string? Wire(IFieldSymbol field) =>
        field.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonPropertyNameAttribute") is { } named
            ? named.ConstructorArguments.FirstOrDefault().Value as string
            : ContractShape.CamelCase(field.Name);

    /// <summary>
    /// LEVEE122 on the vocabulary this compilation declares, and on each member of a record its contract reaches
    /// (<paramref name="roots"/>: its operations' inputs and results, its product events): a member's own
    /// <c>[Description]</c> that says otherwise than its term, and, when the vocabulary is <c>Required</c>, a member with none.
    /// </summary>
    public static void Check(SourceProductionContext context, Compilation compilation, IEnumerable<ITypeSymbol> roots)
    {
        if (Of(compilation.Assembly) is not { } vocabulary)
        {
            return;
        }
        if (vocabulary.Problem() is { } problem)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.MalformedVocabulary, problem.Where ?? vocabulary.Where(), vocabulary.Named, problem.Why));
            return;
        }
        var reached = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var root in roots)
        {
            OperationGenerator.Shapeless(root, reached, "", input: false, compilation);
        }
        var records = reached.OfType<INamedTypeSymbol>().Select(t => t.OriginalDefinition).Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default)
            .Where(t => SymbolEqualityComparer.Default.Equals(t.ContainingAssembly, compilation.Assembly) && t is { IsRecord: true, IsAbstract: false, TypeKind: TypeKind.Class }
                && !t.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() is "Levee.ValueObjectAttribute" or "System.Text.Json.Serialization.JsonConverterAttribute"))
            .OrderBy(t => t.ToDisplayString(), StringComparer.Ordinal);
        foreach (var record in records)
        {
            foreach (var member in ContractShape.Positional(record))
            {
                var wire = ContractShape.WireName(record, member);
                var property = record.GetMembers(member.Name).OfType<IPropertySymbol>().FirstOrDefault();
                var named = $"{record.Name}.{member.Name}";
                var term = vocabulary.Describe(wire);
                if (term is null && vocabulary.Required)
                {
                    var identifier = SyntaxFacts.GetKeywordKind(member.Name) == SyntaxKind.None ? member.Name : "@" + member.Name;
                    var declaration = ContractShape.CamelCase(member.Name) == wire
                        ? $"public const string {identifier} = \"<YourDescription>\""
                        : $"[JsonPropertyName({SymbolDisplay.FormatLiteral(wire, quote: true)})] public const string {identifier} = \"<YourDescription>\"";
                    context.ReportDiagnostic(Diagnostic.Create(Descriptors.VocabularyMissing, member.Locations.FirstOrDefault() ?? Location.None,
                        named, wire, vocabulary.Type!.Name, declaration));
                }
                else if (term is not null && ContractShape.Described(property) is { } own && own != term)
                {
                    var said = property!.GetAttributes().First(a => a.AttributeClass?.ToDisplayString() == "System.ComponentModel.DescriptionAttribute");
                    context.ReportDiagnostic(Diagnostic.Create(Descriptors.VocabularyDisagrees,
                        said.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation() ?? member.Locations.FirstOrDefault() ?? Location.None,
                        named, wire, vocabulary.Type!.Name, term, own));
                }
            }
        }
    }

    private Location Where() => Declared.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? Location.None;

    /// <summary>
    /// Why the registration isn't a vocabulary, and where, or null: a static class of this assembly's, its terms each a
    /// const string that says something, one per wire name.
    /// </summary>
    private (string Why, Location? Where)? Problem()
    {
        static Location? At(ISymbol symbol) => symbol.Locations.FirstOrDefault(l => l.IsInSource);
        if (Type is null)
        {
            return ("names no class of terms. Fix: name this project's static class of terms, [assembly: Vocabulary(typeof(<YourTerms>))]", null);
        }
        if (!Own)
        {
            return ($"is {Type.ContainingAssembly.Name}'s, so the schemas a running app shows could read another build of it than this catalog was "
                + $"written from, and none of its private terms. Fix: declare the vocabulary in this project, static class {Type.Name}, its terms each a const string", null);
        }
        if (!Type.IsStatic || Type.TypeKind != TypeKind.Class)
        {
            return ($"isn't a static class, which is all a vocabulary is: its terms. Fix: declare it static class {Type.Name}, each term a const string "
                + "named as the member it describes, public const string <YourMember> = \"<YourDescription>\"", At(Type));
        }
        foreach (var (field, wire, text) in Fields)
        {
            if (!field.IsConst || field.ConstantValue is not string)
            {
                return ($"has {field.Name}, which isn't a const string, so it's no term though it reads as one. Fix: declare it public const string {field.Name} "
                    + $"= \"<YourDescription>\", or move it out of {Type.Name}", At(field));
            }
            if (wire is null)
            {
                return ($"has {field.Name}, whose [JsonPropertyName] names no wire name. Fix: name the member it describes, "
                    + "[JsonPropertyName(\"<your-wire-name>\")], or take the attribute off, so it's its name camel cased", At(field));
            }
            if (text!.Trim().Length == 0)
            {
                return ($"has {field.Name}, which says nothing, though every member written as {wire} would show it. Fix: say what it is, "
                    + $"public const string {field.Name} = \"<YourDescription>\"", At(field));
            }
        }
        if (Fields.GroupBy(f => f.Wire!, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            return ($"has {string.Join(" and ", twice.Select(f => f.Field.Name))}, each a term for {twice.Key}, which the wire reads whatever its case. "
                + $"Fix: keep one term for {twice.Key}", At(twice.Last().Field));
        }
        return null;
    }
}
