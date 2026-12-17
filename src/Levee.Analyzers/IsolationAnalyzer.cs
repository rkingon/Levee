using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE189: an isolation's schema passed by position. Before 0.15.0 the third argument of <c>EnableScopeIsolation</c> and its
/// kin was the column's type (<c>"uuid"</c>); it's now the schema Levee's functions are in, so yesterday's call compiles and
/// names a schema that isn't Levee's. By name, a schema can't be mistaken for anything else.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class IsolationAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableDictionary<string, ImmutableHashSet<string>> Installers = new Dictionary<string, ImmutableHashSet<string>>
    {
        ["Levee.EntityFrameworkCore.LeveeMigrationBuilderExtensions"] = ImmutableHashSet.Create(
            "EnableScopeIsolation", "EnableScopePartitionIsolation", "EnableScopePartitionReadOnly", "EnableScopeParentIsolation", "EnableScopeParentWrites"),
        ["Levee.EntityFrameworkCore.LeveeSchema"] = ImmutableHashSet.Create("Isolation", "PartitionIsolation", "PartitionReadOnly", "ParentIsolation", "ParentWrites"),
    }.ToImmutableDictionary();

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.IsolationSchemaByPosition);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (Roles.Of(start.Options) == Role.None || !Roles.UsesLevee(start.Compilation))
            {
                return;
            }
            start.RegisterOperationAction(c => Known.Unless(c, () => OnCall(c)), OperationKind.Invocation);
        });
    }

    private static void OnCall(OperationAnalysisContext context)
    {
        var call = (IInvocationOperation)context.Operation;
        var method = call.TargetMethod.ReducedFrom ?? call.TargetMethod;
        if (method.ContainingType?.ToDisplayString() is not { } owner || !Installers.TryGetValue(owner, out var names) || !names.Contains(method.Name))
        {
            return;
        }
        if (call.Arguments.FirstOrDefault(a => a.Parameter?.Name == "schema" && a.ArgumentKind == ArgumentKind.Explicit) is not { Syntax: ArgumentSyntax { NameColon: null } positional })
        {
            return;
        }
        var shown = owner.EndsWith("LeveeSchema", StringComparison.Ordinal) ? $"LeveeSchema.{method.Name}" : $"migrationBuilder.{method.Name}";
        context.ReportDiagnostic(Diagnostic.Create(Descriptors.IsolationSchemaByPosition, positional.GetLocation(), shown, positional.Expression.ToString()));
    }
}
