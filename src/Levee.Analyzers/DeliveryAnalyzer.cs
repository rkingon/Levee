using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE208: a delivery's capture (<c>AddLeveeDelivery&lt;TClient, …&gt;(nameof(TClient.M), …)</c>) names an action of the
/// client marked <c>[Delivers]</c>. LEVEE209: <c>[Delivers]</c> is on a provider action. Each judged only where the source
/// says it whole: a client named by its type (not a type parameter) and an action by a constant; a capture that's computed,
/// or one never registered, is the Host's to refuse as it registers or sends.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DeliveryAnalyzer : DiagnosticAnalyzer
{
    private const string Delivers = "Levee.Http.DeliversAttribute";
    private const string Action = "Levee.Http.ProviderActionAttribute";
    private const string Registration = "Levee.Http.LeveeDeliveryServiceCollectionExtensions";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.DeliveryUndeclared, Descriptors.DeliversWithoutAction);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var role = Roles.Of(start.Options);
            if (role == Role.None || Roles.IsTest(role) || start.Compilation.GetTypeByMetadataName(Delivers) is null)
            {
                return;
            }
            start.RegisterSymbolAction(OnMethod, SymbolKind.Method);
            start.RegisterOperationAction(c => Known.Unless(c, () => OnRegistered(c)), OperationKind.Invocation);
        });
    }

    private static void OnMethod(SymbolAnalysisContext context)
    {
        var method = (IMethodSymbol)context.Symbol;
        if (method.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == Delivers) is not { } delivers
            || method.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == Action))
        {
            return;
        }
        if (delivers.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken) is { } declared)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.DeliversWithoutAction, declared.GetLocation(), method.ContainingType.Name, method.Name));
        }
    }

    private static void OnRegistered(OperationAnalysisContext context)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (invocation.TargetMethod is not { Name: "AddLeveeDelivery", ContainingType: var type } target || type.ToDisplayString() != Registration
            || target.TypeArguments.FirstOrDefault() is not INamedTypeSymbol client
            || invocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "action") is not { Value.ConstantValue: { HasValue: true, Value: string action } } argument)
        {
            return;
        }
        var delivered = client.GetMembers(action).OfType<IMethodSymbol>().Any(m =>
            m.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == Delivers) && m.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == Action));
        if (!delivered)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.DeliveryUndeclared, argument.Syntax.GetLocation(), client.Name, action));
        }
    }
}
