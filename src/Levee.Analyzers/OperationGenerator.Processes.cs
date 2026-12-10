using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

public sealed partial class OperationGenerator
{
    /// <summary>
    /// What each process's job keeps, published on its assembly for the catalog: its input, and each step its code records
    /// (<c>StepAsync</c>, <c>LongStepAsync</c>, and each page of <c>EachPageAsync</c>). A step is found in the process, its base types, and any other
    /// type of the assembly (a helper a process hands its context to), which counts as every process's: a step published
    /// too often is a change seen, one missed is a change no one sees.
    /// </summary>
    private static void PublishProcesses(StringBuilder source, List<(INamedTypeSymbol Process, ITypeSymbol Input)> processes, List<INamedTypeSymbol> own, Compilation compilation)
    {
        if (processes.Count == 0)
        {
            return;
        }
        var owners = new HashSet<INamedTypeSymbol>(processes.SelectMany(p => Lineage(p.Process)).Select(t => t.OriginalDefinition), SymbolEqualityComparer.Default);
        var shared = own.Where(t => !owners.Contains(t)).SelectMany(t => Steps(t, t, compilation)).ToList();
        foreach (var (process, input) in processes.GroupBy(p => p.Input, SymbolEqualityComparer.Default).Select(g => g.First()))
        {
            var steps = Lineage(process).SelectMany(t => Steps(t, process, compilation)).Concat(shared);
            source.AppendLine($"[assembly: global::Levee.LeveeProcess(typeof({input.ToDisplayString(Global)}), {Literal(ContractShape.OfProcess(input, steps, compilation))})]");
        }
    }

    /// <summary>A type and every base it derives from, up to <c>object</c>.</summary>
    private static IEnumerable<INamedTypeSymbol> Lineage(INamedTypeSymbol type)
    {
        for (var at = type; at is { SpecialType: not SpecialType.System_Object }; at = at.BaseType)
        {
            yield return at;
        }
    }

    /// <summary>
    /// The steps <paramref name="declaring"/>'s source records, each by its name and result, its type parameters read as
    /// <paramref name="seenFrom"/> closes them (a generic base's, as the process derives from it). One whose result is still
    /// a method's type parameter is no type the catalog can name, so it's left to LEVEE115 where it's closed.
    /// </summary>
    private static IEnumerable<(string? Name, ITypeSymbol Result)> Steps(INamedTypeSymbol declaring, INamedTypeSymbol seenFrom, Compilation compilation)
    {
        var closed = Lineage(seenFrom).FirstOrDefault(t => SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, declaring.OriginalDefinition)) ?? declaring;
        foreach (var reference in declaring.OriginalDefinition.DeclaringSyntaxReferences)
        {
            var tree = reference.SyntaxTree;
            if (Known.IsLeveeGenerated(tree) || !compilation.ContainsSyntaxTree(tree))
            {
                continue;
            }
            var model = compilation.GetSemanticModel(tree);
            foreach (var invocation in reference.GetSyntax().DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol { ContainingType: { } context } method
                    || context.ToDisplayString() != "Levee.ProcessContext"
                    || model.GetOperation(invocation) is not IInvocationOperation call
                    || call.Arguments.FirstOrDefault(a => a.Parameter?.Name == "name")?.Syntax is not ArgumentSyntax { Expression: var nameArgument })
                {
                    continue;
                }
                var (result, paged) = method.Name switch
                {
                    "StepAsync" when method.TypeArguments.Length == 1 => (method.TypeArguments[0], false),
                    "LongStepAsync" when method.TypeArguments.Length == 2 => (method.TypeArguments[1], false),
                    "EachPageAsync" when method.TypeArguments.Length == 2 => (method.TypeArguments[1], true),
                    _ => (null, false),
                };
                if (result is null || Substituted(result, closed) is not { } named || !Closed(named))
                {
                    continue;
                }
                var name = StepName(nameArgument, model);
                yield return (paged && name is not null ? name + ":{}" : name, named);
            }
        }
    }

    /// <summary>A type with the type parameters of <paramref name="closed"/>'s definition replaced by its arguments.</summary>
    private static ITypeSymbol Substituted(ITypeSymbol type, INamedTypeSymbol closed)
    {
        if (type is ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Type } parameter
            && SymbolEqualityComparer.Default.Equals(parameter.ContainingType?.OriginalDefinition, closed.OriginalDefinition)
            && parameter.Ordinal < closed.TypeArguments.Length)
        {
            return closed.TypeArguments[parameter.Ordinal];
        }
        return type is INamedTypeSymbol { IsGenericType: true } named && named.TypeArguments.Any(a => a is ITypeParameterSymbol || a is INamedTypeSymbol { IsGenericType: true })
            ? named.ConstructedFrom.Construct([.. named.TypeArguments.Select(a => Substituted(a, closed))], [.. named.TypeArgumentNullableAnnotations])
            : type;
    }


    /// <summary>
    /// A step's name as the catalog keys it: a constant as it is, an interpolation as its constant parts with <c>{}</c> where
    /// each hole is (<c>publish:{}</c>), anything else null, matched by its result alone.
    /// </summary>
    private static string? StepName(ExpressionSyntax name, SemanticModel model)
    {
        if (model.GetConstantValue(name) is { HasValue: true, Value: string constant })
        {
            return constant;
        }
        if (name is InterpolatedStringExpressionSyntax interpolated)
        {
            var template = new StringBuilder();
            foreach (var part in interpolated.Contents)
            {
                template.Append(part is InterpolatedStringTextSyntax text ? text.TextToken.ValueText : "{}");
            }
            return template.ToString();
        }
        return null;
    }
}
