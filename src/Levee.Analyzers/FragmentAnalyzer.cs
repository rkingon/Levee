using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE035, over the compilation as Razor made it: a component marked [Fragment] has a route the build can write a URL for,
/// each of its values a [Parameter] the component declares, of a type a route carries, and the URL written
/// (<see cref="FragmentGenerator"/>); a fragment's URL is never made by hand. LEVEE036: no component overrides the async
/// lifecycle static rendering renders before (OnInitializedAsync, OnParametersSetAsync); what it shows is loaded by
/// Fragment&lt;TData&gt;'s LoadAsync. Razor's output is generated code, so this reads generated code, all but Levee's own.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class FragmentAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Descriptors.FragmentShape, Descriptors.FragmentParameter, Descriptors.FragmentField, Descriptors.FragmentUrlByHand, Descriptors.HxEventShape,
            Descriptors.LoadBeforeRender, Descriptors.ImageMadeByHand);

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
            if (start.Compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Components.ComponentBase") is { } componentBase)
            {
                start.RegisterOperationBlockAction(c => OnLifecycle(c, componentBase));
            }
            start.RegisterOperationAction(c => OnInvocation(c, known), OperationKind.Invocation);
            start.RegisterSyntaxNodeAction(OnEventMember, SyntaxKind.VariableDeclarator, SyntaxKind.PropertyDeclaration);
        });
    }

    /// <summary>
    /// An HxEvent the generator can type for an element (<see cref="EventTypes"/>), made where it's declared; one made
    /// otherwise (a static constructor, a value computed) has no name the build can read, and is said so.
    /// </summary>
    private static void OnEventMember(SyntaxNodeAnalysisContext context)
    {
        var (member, initializer) = context.Node switch
        {
            VariableDeclaratorSyntax v => (context.SemanticModel.GetDeclaredSymbol(v, context.CancellationToken), v.Initializer?.Value),
            PropertyDeclarationSyntax p => (context.SemanticModel.GetDeclaredSymbol(p, context.CancellationToken), p.Initializer?.Value),
            _ => (null, null),
        };
        if (member is null)
        {
            return;
        }
        var declared = EventTypes.Read(member, initializer is null ? null : context.SemanticModel.GetOperation(initializer, context.CancellationToken));
        if (declared?.Problem is { } problem)
        {
            var detail = (member is IFieldSymbol f ? f.Type : ((IPropertySymbol)member).Type) is INamedTypeSymbol { Arity: 1 } made
                && made.TypeArguments[0] is INamedTypeSymbol { IsRecord: true } record ? record.Name : "<YourDetail>";
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.HxEventShape, context.Node.GetLocation(), declared.Field, problem,
                member.ContainingType.Name, member.Name, detail, declared.Name ?? "<your-event-name>"));
        }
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
        if (marked.NamedArguments.Any(a => a.Key == "Method" && a.Value.Value is 1))
        {
            Fields(context, type, names, known, route, location);
        }
        if (bound && !type.GetMembers("For").OfType<IMethodSymbol>().Any(m => m.IsStatic
            && SymbolEqualityComparer.Default.Equals(m.ReturnType, known.Url) && m.Locations.Any(l => Known.IsLeveeGenerated(l.SourceTree))))
        {
            Shape($"the build couldn't read the [Parameter]s its route names where it reads them (the component's @code block, or a partial class "
                + $"of its code-behind), so it wrote no {type.Name}.For");
        }
    }

    /// <summary>
    /// An override of ComponentBase's async lifecycle, which static rendering renders the markup before it ends: whatever
    /// the override awaits, the markup reads unloaded first. Fragment&lt;TData&gt; seals both, so what derives from it never
    /// gets here.
    /// </summary>
    private static void OnLifecycle(OperationBlockAnalysisContext context, INamedTypeSymbol componentBase)
    {
        if (context.OwningSymbol is not IMethodSymbol method)
        {
            return;
        }
        if (!method.IsOverride || method.Name is not ("OnInitializedAsync" or "OnParametersSetAsync") || method.Parameters.Length != 0
            || method.Locations.FirstOrDefault(l => l.IsInSource) is not { } location || Known.IsLeveeGenerated(location.SourceTree))
        {
            return;
        }
        for (var overridden = method.OverriddenMethod; overridden is not null; overridden = overridden.OverriddenMethod)
        {
            if (SymbolEqualityComparer.Default.Equals(overridden.ContainingType, componentBase))
            {
                var (data, client, operation) = Loads(context.OperationBlocks);
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.LoadBeforeRender, location, method.ContainingType.Name, method.Name, data, client, operation));
                return;
            }
        }
    }

    /// <summary>
    /// What the override loads, as its LoadAsync would: the first send it awaits a Result from, its data's type, the client it
    /// sends through and the operation, written as the component wrote them; what it doesn't send is a placeholder.
    /// </summary>
    private static (string Data, string Client, string Operation) Loads(ImmutableArray<IOperation> blocks)
    {
        foreach (var send in blocks.SelectMany(b => b.DescendantsAndSelf()).OfType<IInvocationOperation>())
        {
            if (send.TargetMethod.Name == "SendAsync" && send.Instance is { } client && send.Arguments.Length > 0
                && send.TargetMethod.ReturnType is INamedTypeSymbol { Arity: 1 } task && task.TypeArguments[0] is INamedTypeSymbol { Name: "Result", Arity: 1 } result)
            {
                return (result.TypeArguments[0].ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat), client.Syntax.ToString(),
                    send.Arguments[0].Value.Syntax.ToString());
            }
        }
        return ("<YourData>", "<YourClient>", "new <YourOperation>(<YourInput>)");
    }

    /// <summary>
    /// LEVEE158: a post fragment's form fields are its public, settable [Parameter]s and its bases' (each name once, as the most
    /// derived declares it) but the ones bound to its route's values, as MapLeveeWeb binds them: for each value, the first of
    /// the component's own by that name in any case; each is a type a field binds.
    /// </summary>
    private static void Fields(SymbolAnalysisContext context, INamedTypeSymbol type, IReadOnlyList<string> route, Symbols known, string? template, Location location)
    {
        bool Parameter(IPropertySymbol property) => !property.IsStatic && property.DeclaredAccessibility == Accessibility.Public && property.SetMethod is not null
            && property.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, known.Parameter));
        var own = type.GetMembers().OfType<IPropertySymbol>().Where(Parameter).ToList();
        var routed = new HashSet<string>(route.Select(r => own.FirstOrDefault(p => string.Equals(p.Name, r, StringComparison.OrdinalIgnoreCase))?.Name)
            .OfType<string>(), StringComparer.Ordinal);
        var named = new HashSet<string>(StringComparer.Ordinal);
        for (var at = type; at is not null; at = at.BaseType)
        {
            foreach (var property in at.GetMembers().OfType<IPropertySymbol>())
            {
                if (!Parameter(property) || !named.Add(property.Name) || routed.Contains(property.Name) || Field(property.Type, known))
                {
                    continue;
                }
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.FragmentField, location, type.Name, template, property.Name,
                    property.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
            }
        }
    }

    /// <summary>What a form's field binds: a value a route carries, a Nullable&lt;T&gt; of one, or a T[], IReadOnlyList&lt;T&gt;, IReadOnlyCollection&lt;T&gt; or IEnumerable&lt;T&gt; of either.</summary>
    private static bool Field(ITypeSymbol type, Symbols known)
    {
        bool One(ITypeSymbol one) => Routable(one, known)
            || (one is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable && Routable(nullable.TypeArguments[0], known));
        var element = type switch
        {
            IArrayTypeSymbol { IsSZArray: true } array => array.ElementType,
            INamedTypeSymbol { IsGenericType: true } generic when generic.OriginalDefinition.SpecialType
                is SpecialType.System_Collections_Generic_IReadOnlyList_T or SpecialType.System_Collections_Generic_IReadOnlyCollection_T
                or SpecialType.System_Collections_Generic_IEnumerable_T => generic.TypeArguments[0],
            _ => null,
        };
        return One(type) || (element is not null && One(element));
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
            var component = invocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "component")?.Value is ITypeOfOperation { TypeOperand: { } of } ? of.Name : "<YourFragment>";
            var route = invocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "route")?.Value.ConstantValue is { HasValue: true, Value: string text } ? text : "/<your-route>";
            var values = invocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "values")?.Value is IArrayCreationOperation { Initializer: { } handed }
                ? string.Join(", ", handed.ElementValues.Select(v => (v is IConversionOperation c ? c.Operand : v).Syntax.ToString()))
                : "<YourRouteValues>";
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.FragmentUrlByHand, invocation.Syntax.GetLocation(), "FragmentUrl.FromRoute", component, route, values));
        }
        else if (invocation.TargetMethod is { Name: "FromBuild", ContainingType: { Name: "ComponentImage", ContainingAssembly.Name: "Levee.Web" } }
            && !Known.IsLeveeGenerated(invocation.Syntax.SyntaxTree))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.ImageMadeByHand, invocation.Syntax.GetLocation(), Where(invocation)));
        }
    }

    /// <summary>The member a call is in, as a message names it: <c>TicketCard.OnInitialized</c>.</summary>
    private static string Where(IInvocationOperation invocation) =>
        invocation.SemanticModel?.GetEnclosingSymbol(invocation.Syntax.SpanStart) is { } at
            ? $"{at.ContainingType?.Name}.{at.Name}".TrimStart('.')
            : Path.GetFileName(invocation.Syntax.SyntaxTree.FilePath);
}
