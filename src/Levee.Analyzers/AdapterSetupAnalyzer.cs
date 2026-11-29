using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE118: an <c>[AdapterSetup]</c> is called by its project's generated registration alone, which runs it once per
/// collection. A call written by hand (another setup's, a helper's) would run it a second time.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AdapterSetupAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.AdapterSetupCalled);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(OnCall, OperationKind.Invocation, OperationKind.MethodReference);
    }

    private static void OnCall(OperationAnalysisContext context)
    {
        var method = context.Operation switch
        {
            IInvocationOperation i => i.TargetMethod,
            IMethodReferenceOperation m => m.Method,
            _ => null,
        };
        if (method is null || !method.OriginalDefinition.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "Levee.AdapterSetupAttribute")
            || Registration(context.Operation.Syntax.SyntaxTree.FilePath))
        {
            return;
        }
        context.ReportDiagnostic(Diagnostic.Create(Descriptors.AdapterSetupCalled, context.Operation.Syntax.GetLocation(), $"{method.ContainingType.Name}.{method.Name}"));
    }

    /// <summary>The generator's own registration, by the path the compiler gives what a generator adds: no file of the app's has it.</summary>
    private static bool Registration(string path) =>
        path.Replace('\\', '/').EndsWith("Levee.Analyzers.OperationGenerator/Levee.Assembly.g.cs", StringComparison.Ordinal);
}
