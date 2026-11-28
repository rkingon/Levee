using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE117: an access policy or an admission holds nothing that acts: the dispatcher, the job queue (a job or a process
/// started), Oxbow's client, or a vendor's typed provider client. A check runs for a call that may be refused, is retried as
/// what that call declares, and runs again on a subscription's recheck, so what it would do is done for no one.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CheckAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.CheckActs);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var role = Roles.Of(start.Options);
            // A test's checks are fakes, there to drive what the dispatcher does with them.
            if (role == Role.None || Roles.IsTest(role)
                || start.Compilation.GetTypeByMetadataName("Levee.IAccessPolicy") is not { } policy
                || start.Compilation.GetTypeByMetadataName("Levee.IAdmission") is not { } admission)
            {
                return;
            }
            var acting = new[]
                {
                    start.Compilation.GetTypeByMetadataName("Levee.Dispatcher"),
                    start.Compilation.GetTypeByMetadataName("Levee.IJobs"),
                    start.Compilation.GetTypeByMetadataName("Oxbow.IOxbowClient"),
                    start.Compilation.GetTypeByMetadataName("Levee.Http.ProviderClient`1"),
                }
                .OfType<INamedTypeSymbol>()
                .ToImmutableArray();
            var provider = start.Compilation.GetTypeByMetadataName("Levee.Http.ProviderAttribute");
            start.RegisterSymbolAction(symbol => OnType(symbol, policy, admission, acting, provider), SymbolKind.NamedType);
        });
    }

    private static void OnType(SymbolAnalysisContext context, INamedTypeSymbol policy, INamedTypeSymbol admission, ImmutableArray<INamedTypeSymbol> acting,
        INamedTypeSymbol? provider)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        var kind = type.AllInterfaces.Contains(policy, SymbolEqualityComparer.Default) ? "an access policy"
            : type.AllInterfaces.Contains(admission, SymbolEqualityComparer.Default) ? "an admission"
            : null;
        if (kind is null || type.TypeKind is not (TypeKind.Class or TypeKind.Struct))
        {
            return;
        }
        // Its own members and what it inherits from source: a base class's dependency is held by every check built on it.
        for (var each = type; each is not null && each.Locations.Any(l => l.IsInSource); each = each.BaseType)
        {
            foreach (var member in each.GetMembers())
            {
                (string Name, ITypeSymbol Type, ImmutableArray<Location> Locations)[] held = member switch
                {
                    IFieldSymbol { IsImplicitlyDeclared: false } field => [(field.Name, field.Type, field.Locations)],
                    IPropertySymbol property => [(property.Name, property.Type, property.Locations)],
                    IMethodSymbol { MethodKind: MethodKind.Constructor } constructor => [.. constructor.Parameters.Select(p => (p.Name, p.Type, p.Locations))],
                    _ => [],
                };
                foreach (var (name, heldType, locations) in held)
                {
                    // Told once, at the first place it holds one: a parameter stored in a field is one dependency.
                    if (Acts(heldType, acting, provider) is { } acts && locations.FirstOrDefault(l => l.IsInSource) is { } location
                        && !Known.IsLeveeGenerated(location.SourceTree))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(Descriptors.CheckActs, location, type.Name, kind, name,
                            acts.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
                        return;
                    }
                }
            }
        }
    }

    /// <summary>The acting type <paramref name="held"/> is, or carries (a <c>Lazy&lt;IJobs&gt;</c>, a <c>Func&lt;Dispatcher&gt;</c>, an array of them); null when none.</summary>
    private static ITypeSymbol? Acts(ITypeSymbol held, ImmutableArray<INamedTypeSymbol> acting, INamedTypeSymbol? provider)
    {
        switch (held)
        {
            case IArrayTypeSymbol array:
                return Acts(array.ElementType, acting, provider);
            case INamedTypeSymbol named:
                if (acting.Any(a => SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, a))
                    || provider is not null && named.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, provider)))
                {
                    return named;
                }
                foreach (var argument in named.TypeArguments)
                {
                    if (Acts(argument, acting, provider) is not null)
                    {
                        return named;
                    }
                }
                return null;
            default:
                return null;
        }
    }
}
