using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE188: a web's client typed by one Contracts project's catalog where the web references others, whose operations it
/// would then refuse as they're sent. Judged only where it's provably short: a web referencing one catalog sends all of it,
/// and a catalog taken as a parameter is its caller's to judge.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class WebCatalogAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.WebClientShort, Descriptors.SharedWebClientShort);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (Roles.Of(start.Options) != Role.Web || start.Compilation.GetTypeByMetadataName("Levee.Client.LeveeClient") is not { } client
                || OperationGenerator.ContractsCatalogs(start.Compilation) is not { Count: > 1 } catalogs)
            {
                return;
            }
            var shared = start.Compilation.Options.OutputKind == OutputKind.DynamicallyLinkedLibrary;
            start.RegisterOperationAction(c =>
            {
                var (method, arguments) = c.Operation switch
                {
                    IInvocationOperation invocation => (invocation.TargetMethod, invocation.Arguments),
                    IObjectCreationOperation creation => (creation.Constructor, creation.Arguments),
                    _ => (null, ImmutableArray<IArgumentOperation>.Empty),
                };
                if (method is null || !SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, client.ContainingAssembly))
                {
                    return;
                }
                foreach (var argument in arguments)
                {
                    var value = argument.Value;
                    while (value is IConversionOperation conversion)
                    {
                        value = conversion.Operand;
                    }
                    if (argument.Parameter?.Type.ToDisplayString() != "Levee.OperationCatalog"
                        || value is not IPropertyReferenceOperation { Property: { Name: "Catalog", ContainingType: { } catalog } }
                        || !OperationGenerator.IsContractsCatalog(catalog))
                    {
                        continue;
                    }
                    var others = string.Join(", ", catalogs.Where(o => !SymbolEqualityComparer.Default.Equals(o, catalog)).Select(o => o.ContainingAssembly.Name));
                    c.ReportDiagnostic(Diagnostic.Create(shared ? Descriptors.SharedWebClientShort : Descriptors.WebClientShort, value.Syntax.GetLocation(),
                        $"{catalog.ToDisplayString()}.Catalog", catalog.ContainingAssembly.Name, others));
                }
            }, OperationKind.Invocation, OperationKind.ObjectCreation);
        });
    }
}
