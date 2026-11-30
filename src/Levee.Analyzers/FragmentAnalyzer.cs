using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE035, over the compilation as Razor made it: a component marked [Fragment] has a route the build can write a URL for,
/// each of its values a [Parameter] the component declares, of a type a route carries, and the URL written
/// (<see cref="FragmentGenerator"/>); a fragment's URL is never made by hand. Razor's output is generated code, so this
/// reads generated code, all but Levee's own.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class FragmentAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Descriptors.FragmentShape, Descriptors.FragmentParameter, Descriptors.FragmentUrlByHand);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (!start.Compilation.ReferencedAssemblyNames.Any(a => a.Name == "Levee.Web") || Roles.IsTest(Roles.Of(start.Options))
                || start.Compilation.GetTypeByMetadataName("Levee.Web.FragmentAttribute") is not { } fragment
                || start.Compilation.GetTypeByMetadataName("Levee.Web.FragmentUrl") is not { } url)
            {
                return;
            }
            var known = new Symbols(fragment, url,
                start.Compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Components.ParameterAttribute"),
                start.Compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Components.IComponent"),
                start.Compilation.GetTypeByMetadataName("System.IParsable`1"));
            start.RegisterSymbolAction(c => OnType(c, known), SymbolKind.NamedType);
            start.RegisterOperationAction(c => OnInvocation(c, known), OperationKind.Invocation);
        });
    }

    private sealed record Symbols(INamedTypeSymbol Fragment, INamedTypeSymbol Url, INamedTypeSymbol? Parameter, INamedTypeSymbol? Component, INamedTypeSymbol? Parsable);

    private static void OnType(SymbolAnalysisContext context, Symbols known)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.GetAttributes().FirstOrDefault(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, known.Fragment)) is not { } marked)
        {
            return;
        }
        var location = marked.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation() ?? type.Locations.FirstOrDefault() ?? Location.None;
        var route = marked.ConstructorArguments.FirstOrDefault().Value as string;
        void Shape(string problem) =>
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.FragmentShape, location, type.Name, route, problem));

        if (known.Component is not null && !type.AllInterfaces.Contains(known.Component, SymbolEqualityComparer.Default))
        {
            Shape("it isn't a component (a .razor file, or a class deriving ComponentBase)");
            return;
        }
        if (type.TypeParameters.Length > 0)
        {
            Shape("it has type parameters (@typeparam), which no route says");
            return;
        }
        var (names, problem) = FragmentRoute.Read(route);
        if (problem is not null)
        {
            Shape(problem);
            return;
        }
        var bound = true;
        foreach (var name in names)
        {
            var property = type.GetMembers().OfType<IPropertySymbol>().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            var pascal = char.ToUpperInvariant(name[0]) + name.Substring(1);
            string? unbound = property is null
                ? "the component declares no [Parameter] of that name"
                : !property.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, known.Parameter))
                    ? $"its {property.Name} isn't a [Parameter]"
                    : !Routable(property.Type, known)
                        ? $"its [Parameter] {property.Name} is a {property.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}, which a route can't carry"
                        : null;
            if (unbound is not null)
            {
                bound = false;
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.FragmentParameter, location, type.Name, name, unbound, property?.Name ?? pascal));
            }
        }
        if (bound && !type.GetMembers("For").OfType<IMethodSymbol>().Any(m => m.IsStatic
            && SymbolEqualityComparer.Default.Equals(m.ReturnType, known.Url) && m.Locations.Any(l => Known.IsLeveeGenerated(l.SourceTree))))
        {
            Shape($"the build couldn't read the [Parameter]s its route names where it reads them (the component's @code block, or a partial class "
                + $"of its code-behind), so it wrote no {type.Name}.For");
        }
    }

    /// <summary>What a route carries: text, or a type that reads itself back from text (IParsable&lt;T&gt;: a number, a Guid, a date, a value object).</summary>
    private static bool Routable(ITypeSymbol type, Symbols known) =>
        type.SpecialType == SpecialType.System_String
        || (known.Parsable is not null && type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T
            && type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, known.Parsable)
                && SymbolEqualityComparer.Default.Equals(i.TypeArguments[0], type.WithNullableAnnotation(NullableAnnotation.NotAnnotated))));

    private static void OnInvocation(OperationAnalysisContext context, Symbols known)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (invocation.TargetMethod.Name == "FromRoute" && SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, known.Url)
            && !Known.IsLeveeGenerated(invocation.Syntax.SyntaxTree))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.FragmentUrlByHand, invocation.Syntax.GetLocation(), "FragmentUrl.FromRoute"));
        }
    }
}
