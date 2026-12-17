using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE211: a pipeline test's database that installs the app's modules, where a module a drain reads is referenced
/// (Levee.Events), says which drains it grants. It grants only what it's told, as the Tool grants only the drains the app
/// declares: a fixture told neither would leave a Host that composes a drain without its role, refused as it starts.
/// Before 0.18 the fixture made a <c>drain</c> role from the modules alone; the build names the setting that replaces it.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class FixtureDrainsAnalyzer : DiagnosticAnalyzer
{
    private const string Options = "Levee.Testing.LeveePostgresOptions";
    private const string DrainsRead = "Levee.Events";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.FixtureDrainsUnsaid);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (start.Compilation.GetTypeByMetadataName(Options) is not { } options
                || !start.Compilation.ReferencedAssemblyNames.Any(a => a.Name == DrainsRead))
            {
                return;
            }
            start.RegisterOperationAction(c => Known.Unless(c, () =>
            {
                var creation = (IObjectCreationOperation)c.Operation;
                if (!SymbolEqualityComparer.Default.Equals(creation.Type, options) || creation.Initializer is not { } initializer)
                {
                    return;
                }
                var set = initializer.Initializers.OfType<ISimpleAssignmentOperation>()
                    .Select(a => (a.Target as IPropertyReferenceOperation)?.Property.Name).OfType<string>().ToImmutableHashSet(StringComparer.Ordinal);
                if (set.Contains("Modules") && !set.Contains("Plan") && !set.Contains("DrainRole"))
                {
                    c.ReportDiagnostic(Diagnostic.Create(Descriptors.FixtureDrainsUnsaid, creation.Syntax.GetLocation()));
                }
            }), OperationKind.ObjectCreation);
        });
    }
}
