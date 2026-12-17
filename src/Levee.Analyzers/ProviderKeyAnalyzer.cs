using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE260: a provider's key record (<c>[Settings(..., KeyOf = typeof(...))]</c>) taken from the container, by a constructor's
/// parameter or a service lookup. Levee reads it for the provider's registration alone, so the key reaches only the sends that
/// reach its vendor; the container refuses it to anything else.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ProviderKeyAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableHashSet<string> Lookups = ImmutableHashSet.Create(StringComparer.Ordinal,
        "GetService", "GetRequiredService", "GetKeyedService", "GetRequiredKeyedService", "GetServices", "GetKeyedServices");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.ProviderKeyTaken);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var role = Roles.Of(start.Options);
            if (role == Role.None || Roles.IsTest(role) || !Roles.UsesLevee(start.Compilation))
            {
                return;
            }
            start.RegisterSymbolAction(OnConstructor, SymbolKind.Method);
            start.RegisterOperationAction(c => Known.Unless(c, () => OnLookup(c)), OperationKind.Invocation);
        });
    }

    /// <summary>The provider <paramref name="type"/> is the key of, or null for any other type.</summary>
    private static INamedTypeSymbol? KeyOf(ITypeSymbol? type) => type?.GetAttributes()
        .FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "Levee.SettingsAttribute")?.NamedArguments
        .FirstOrDefault(a => a.Key == "KeyOf").Value.Value as INamedTypeSymbol;

    private static void OnConstructor(SymbolAnalysisContext context)
    {
        if (context.Symbol is not IMethodSymbol { MethodKind: MethodKind.Constructor } constructor || constructor.IsImplicitlyDeclared)
        {
            return;
        }
        // A key record's own constructor is what its registration binds; nothing else is made with it.
        foreach (var parameter in constructor.Parameters)
        {
            if (KeyOf(parameter.Type) is { } provider && !SymbolEqualityComparer.Default.Equals(parameter.Type, constructor.ContainingType))
            {
                Report(context.ReportDiagnostic, parameter.Locations.FirstOrDefault(), constructor.ContainingType.Name, parameter.Type, provider);
            }
        }
    }

    private static void OnLookup(OperationAnalysisContext context)
    {
        var call = (IInvocationOperation)context.Operation;
        if (!Lookups.Contains(call.TargetMethod.Name))
        {
            return;
        }
        var asked = call.TargetMethod.TypeArguments.FirstOrDefault()
            ?? call.Arguments.Select(a => a.Value).OfType<ITypeOfOperation>().FirstOrDefault()?.TypeOperand;
        if (KeyOf(asked) is { } provider)
        {
            Report(context.ReportDiagnostic, call.Syntax.GetLocation(), context.ContainingSymbol.ContainingType?.Name ?? context.ContainingSymbol.Name, asked!, provider);
        }
    }

    private static void Report(Action<Diagnostic> report, Location? location, string taker, ITypeSymbol key, INamedTypeSymbol provider) =>
        report(Diagnostic.Create(Descriptors.ProviderKeyTaken, location ?? Location.None, taker, key.Name, provider.Name));
}
