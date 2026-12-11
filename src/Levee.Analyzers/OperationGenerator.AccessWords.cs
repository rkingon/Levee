using Microsoft.CodeAnalysis;

namespace Levee.Analyzers;

public sealed partial class OperationGenerator
{
    private const string AccessWordAttribute = "Levee.AccessWordAttribute";

    /// <summary>An access word's line as an assembly declares it, and where.</summary>
    private sealed record WordLine(string Word, string Line, string Assembly, Location Location);

    /// <summary>
    /// This project's own lines, each checked where it's written (LEVEE154): one line, once in the project, beside an operation
    /// of the project that declares its word. What's malformed is reported and left out.
    /// </summary>
    private static List<WordLine> OwnWords(SourceProductionContext context, Compilation compilation, List<OperationModel> operations)
    {
        var own = Lines(compilation.Assembly);
        var declared = new HashSet<string>(operations.Select(o => o.Access), StringComparer.Ordinal);
        var kept = new List<WordLine>();
        foreach (var line in own)
        {
            if (AccessLines.Unfit(line.Word, line.Line) is { } why)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.AccessWordUnfit, line.Location, line.Word, why));
            }
            else if (!declared.Contains(line.Word))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.AccessWordUndeclared, line.Location, line.Word, line.Assembly));
            }
            else
            {
                kept.Add(line);
            }
        }
        foreach (var twice in kept.GroupBy(l => l.Word, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            foreach (var line in twice)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.AccessWordTwice, line.Location, line.Word, $"{twice.Count()} times in {line.Assembly}"));
            }
        }
        return [.. kept.GroupBy(l => l.Word, StringComparer.Ordinal).Where(g => g.Count() == 1).Select(g => g.Single())];
    }

    /// <summary>
    /// The lines for <paramref name="words"/>, this project's own and its references': a word two assemblies describe is
    /// reported on this project's line, or once where neither is its own. Each kept once, in the catalog's order.
    /// </summary>
    private static List<WordLine> WordsFor(SourceProductionContext context, Compilation compilation, List<WordLine> own, IEnumerable<string> words)
    {
        var needed = new HashSet<string>(words, StringComparer.Ordinal);
        var all = own.Concat(compilation.SourceModule.ReferencedAssemblySymbols.Where(a => Roles.Of(a) != Role.None).SelectMany(a => Judged(context, a)))
            .Where(l => needed.Contains(l.Word))
            .ToList();
        foreach (var twice in all.GroupBy(l => l.Word, StringComparer.Ordinal).Where(g => g.Select(l => l.Assembly).Distinct(StringComparer.Ordinal).Count() > 1))
        {
            var where = "in " + string.Join(" and ", twice.Select(l => l.Assembly).Distinct(StringComparer.Ordinal).OrderBy(a => a, StringComparer.Ordinal));
            var mine = twice.Where(l => own.Contains(l)).ToList();
            foreach (var line in mine.Count > 0 ? mine : [twice.First() with { Location = Location.None }])
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.AccessWordTwice, line.Location, line.Word, where));
            }
        }
        return [.. all.GroupBy(l => l.Word, StringComparer.Ordinal).Select(g => g.First()).OrderBy(l => l.Word, StringComparer.Ordinal)];
    }

    /// <summary>
    /// A referenced assembly's lines, judged as its own build judges them (it may not have been, or by an earlier Levee), and
    /// reported here once, naming it: only the lines that pass are composed.
    /// </summary>
    private static List<WordLine> Judged(SourceProductionContext context, IAssemblySymbol assembly)
    {
        var lines = Lines(assembly).ToList();
        if (lines.Count == 0)
        {
            return lines;
        }
        var declared = new HashSet<string>(AllTypes(assembly.GlobalNamespace).Where(t => t.DeclaredAccessibility == Accessibility.Public)
            .Select(t => t.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == Known.OperationAttribute))
            .Select(a => a?.ConstructorArguments.Length == 2 ? a.ConstructorArguments[1].Value as string : null)
            .OfType<string>(), StringComparer.Ordinal);
        var kept = new List<WordLine>();
        foreach (var line in lines)
        {
            if (AccessLines.Unfit(line.Word, line.Line) is { } why)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.AccessWordUnfit, Location.None, line.Word, why + $" (in {line.Assembly})"));
            }
            else if (!declared.Contains(line.Word))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.AccessWordUndeclared, Location.None, line.Word, line.Assembly));
            }
            else
            {
                kept.Add(line);
            }
        }
        foreach (var twice in kept.GroupBy(l => l.Word, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.AccessWordTwice, Location.None, twice.Key, $"{twice.Count()} times in {assembly.Name}"));
        }
        return [.. kept.GroupBy(l => l.Word, StringComparer.Ordinal).Where(g => g.Count() == 1).Select(g => g.Single())];
    }

    private static IEnumerable<WordLine> Lines(IAssemblySymbol assembly) => assembly.GetAttributes()
        .Where(a => a.AttributeClass?.ToDisplayString() == AccessWordAttribute && a.ConstructorArguments.Length == 2)
        .Select(a => new WordLine(a.ConstructorArguments[0].Value as string ?? "", a.ConstructorArguments[1].Value as string ?? "", assembly.Name,
            a.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? Location.None));

    /// <summary>The lines as the generated catalog's constructor takes them.</summary>
    private static string WordsArgument(List<WordLine> lines) =>
        "new global::System.Collections.Generic.KeyValuePair<string, string>[] { "
        + string.Join(", ", lines.Select(l => $"new({Literal(l.Word)}, {Literal(l.Line)})")) + " }";
}
