using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE235 where a module of Levee's own is configured (<c>o.Webhooks(...)</c>) and its package isn't referenced: the call
/// doesn't bind (CS1061), and the compiler can't say which package declares it. <c>LeveeOptions</c> names each module's
/// options and its package, so the build says which reference composes it.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ModuleOptionsAnalyzer : DiagnosticAnalyzer
{
    private const string Options = "Levee.LeveeOptions";

    private const string ModuleOptionsAttribute = "Levee.ModuleOptionsAttribute";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.OptionsUncomposed);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (Roles.Of(start.Options) == Role.None || start.Compilation.GetTypeByMetadataName(Options) is not { } options)
            {
                return;
            }
            var modules = options.GetAttributes().Where(a => a.AttributeClass?.ToDisplayString() == ModuleOptionsAttribute && a.ConstructorArguments.Length == 2)
                .Select(a => (Method: a.ConstructorArguments[0].Value as string, Package: a.ConstructorArguments[1].Value as string))
                .Where(m => m.Method is not null && m.Package is not null)
                .ToDictionary(m => m.Method!, m => m.Package!, StringComparer.Ordinal);
            var referenced = new HashSet<string>(start.Compilation.ReferencedAssemblyNames.Select(a => a.Name), StringComparer.Ordinal);
            start.RegisterSyntaxNodeAction(c => OnCall(c, options, modules, referenced), SyntaxKind.InvocationExpression);
        });
    }

    private static void OnCall(SyntaxNodeAnalysisContext context, INamedTypeSymbol options, Dictionary<string, string> modules, HashSet<string> referenced)
    {
        var call = (InvocationExpressionSyntax)context.Node;
        if (call.Expression is not MemberAccessExpressionSyntax { Name: { } name } member
            || !modules.TryGetValue(name.Identifier.ValueText, out var package)
            // A package referenced is a call that failed for another reason (its arguments), which the compiler says.
            || referenced.Contains(package)
            || context.SemanticModel.GetSymbolInfo(member, context.CancellationToken) is { Symbol: not null } or { CandidateSymbols.Length: > 0 }
            || !OnOptions(member.Expression, context.SemanticModel, options, modules, context.CancellationToken))
        {
            return;
        }
        context.ReportDiagnostic(Diagnostic.Create(Descriptors.OptionsUncomposed, name.GetLocation(), context.Compilation.AssemblyName, name.Identifier.ValueText, package));
    }

    /// <summary>
    /// Whether <paramref name="receiver"/> is the options, or a call configuring a module that didn't bind on them, whose answer
    /// the compiler can't type: the chain's later modules are each told of too.
    /// </summary>
    private static bool OnOptions(ExpressionSyntax receiver, SemanticModel model, INamedTypeSymbol options, Dictionary<string, string> modules, CancellationToken ct) =>
        SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(receiver, ct).Type, options)
        || (receiver is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax inner } && modules.ContainsKey(inner.Name.Identifier.ValueText)
            && model.GetSymbolInfo(inner, ct).Symbol is null && OnOptions(inner.Expression, model, options, modules, ct));
}
