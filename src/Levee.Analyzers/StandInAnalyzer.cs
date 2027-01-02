using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE205-207: a provider says on its declaration what its sends reach in Development, so no handler branches on the
/// environment: a stand-in the project declares beside it (the default), or one of the five other ways; <c>Drop</c> only
/// where every action answers nothing, since it answers as sent; <c>Real</c> with why. Test projects declare their own
/// fakes and are held to none of it. LEVEE213: a platform's stand-in interface answers nothing by default, so an answer
/// left in the shape it had before (an upgrade, a rerun of <c>connect</c>) would compile as a method nothing calls.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class StandInAnalyzer : DiagnosticAnalyzer
{
    private const string ProviderAttribute = "Levee.Http.ProviderAttribute";
    private const string ActionAttribute = "Levee.Http.ProviderActionAttribute";
    private const string StandInAttribute = "Levee.Http.StandInAttribute";
    private const string ProviderClient = "Levee.Http.ProviderClient`1";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Descriptors.DevUndeclared, Descriptors.DropAnswers, Descriptors.RealUnexplained, Descriptors.StandInUnasked);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var role = Roles.Of(start.Options);
            if (role == Role.None || Roles.IsTest(role) || !Roles.UsesLevee(start.Compilation) || start.Compilation.GetTypeByMetadataName(ProviderAttribute) is null)
            {
                return;
            }
            var standing = new ConcurrentDictionary<INamedTypeSymbol, (AttributeData Declared, int Dev)>(SymbolEqualityComparer.Default);
            var answered = new ConcurrentDictionary<INamedTypeSymbol, bool>(SymbolEqualityComparer.Default);
            var client = start.Compilation.GetTypeByMetadataName(ProviderClient);
            start.RegisterSymbolAction(c =>
            {
                var type = (INamedTypeSymbol)c.Symbol;
                foreach (var attribute in type.GetAttributes())
                {
                    switch (attribute.AttributeClass?.ToDisplayString())
                    {
                        case ProviderAttribute:
                            var dev = attribute.NamedArguments.FirstOrDefault(a => a.Key == "Dev").Value.Value is int declared ? declared : 0;
                            if (!StandInRule.Declarable(dev))
                            {
                                c.ReportDiagnostic(Diagnostic.Create(Descriptors.DevUndeclared, Where(attribute, type, c.CancellationToken), type.Name, Named(attribute),
                                    $"declares (DevUses){dev}, which isn't one of the six ways"));
                            }
                            // A test's project returned above: what's held here ships.
                            else if (StandInRule.NeedsStandIn(ships: true, dev, ProviderActionMethods.AllDelivered(type)))
                            {
                                standing[type] = (attribute, dev);
                            }
                            else if (dev == StandInRule.Real && string.IsNullOrWhiteSpace(attribute.NamedArguments.FirstOrDefault(a => a.Key == "Because").Value.Value as string))
                            {
                                c.ReportDiagnostic(Diagnostic.Create(Descriptors.RealUnexplained, Where(attribute, type, c.CancellationToken), type.Name, Named(attribute)));
                            }
                            else if (dev == StandInRule.Drop)
                            {
                                Dropped(c, type, attribute);
                            }
                            break;
                        case StandInAttribute when attribute.ConstructorArguments.FirstOrDefault().Value is INamedTypeSymbol provider:
                            if (attribute.NamedArguments.FirstOrDefault(a => a.Key == "Scenario").Value.Value is null)
                            {
                                answered[provider.OriginalDefinition] = true;
                            }
                            Unasked(c, type, provider);
                            break;
                    }
                }
            }, SymbolKind.NamedType);
            if (client is not null)
            {
                start.RegisterOperationAction(c => SentThroughSdk(c, client), OperationKind.Invocation);
            }
            start.RegisterCompilationEndAction(end =>
            {
                foreach (var pair in standing.Where(p => !answered.ContainsKey(p.Key)))
                {
                    var (declared, dev) = pair.Value;
                    end.ReportDiagnostic(Diagnostic.Create(Descriptors.DevUndeclared, Where(declared, pair.Key, end.CancellationToken), pair.Key.Name, Named(declared),
                        (dev == 0 ? "declares nothing for Development" : "declares a stand-in (Dev = DevUses.StandIn)") + ", and no stand-in in this project answers it"));
                }
            });
        });
    }

    /// <summary>
    /// Each member of the stand-in's generated interface that answers nothing by default (another Levee platform's) and that
    /// the stand-in leaves to that default while it has an answer of that name in another shape: public, returning a
    /// stand-in's answer and taking the request, as one written against an earlier interface would.
    /// </summary>
    private static void Unasked(SymbolAnalysisContext context, INamedTypeSymbol standIn, INamedTypeSymbol provider)
    {
        var name = $"I{provider.Name}StandIn";
        if (standIn.AllInterfaces.FirstOrDefault(i => i.Name == name && SymbolEqualityComparer.Default.Equals(i.ContainingNamespace, provider.ContainingNamespace)) is not { } asked)
        {
            return;
        }
        foreach (var member in asked.GetMembers().OfType<IMethodSymbol>().Where(m => !m.IsStatic && !m.IsAbstract && m.MethodKind == MethodKind.Ordinary))
        {
            if (standIn.FindImplementationForInterfaceMember(member) is { } answering && !SymbolEqualityComparer.Default.Equals(answering, member))
            {
                continue;
            }
            for (var type = standIn; type is not null && type.SpecialType != SpecialType.System_Object; type = type.BaseType)
            {
                foreach (var stale in type.GetMembers(member.Name).OfType<IMethodSymbol>().Where(Answers))
                {
                    context.ReportDiagnostic(Diagnostic.Create(Descriptors.StandInUnasked, stale.Locations.FirstOrDefault(l => l.IsInSource) ?? standIn.Locations.FirstOrDefault() ?? Location.None,
                        $"{standIn.Name}.{stale.Name}({string.Join(", ", stale.Parameters.Select(p => p.Type.ToDisplayString(Shown)))})", asked.Name, member.ToDisplayString(Shown)));
                }
            }
        }

        static bool Answers(IMethodSymbol method) =>
            method is { MethodKind: MethodKind.Ordinary, IsStatic: false, DeclaredAccessibility: Accessibility.Public }
            && method.ReturnType.OriginalDefinition.ToDisplayString() is "Levee.Http.StandInAnswer" or "Levee.Http.StandInAnswer<T>" or "Levee.Http.StandInItems<T>"
            && method.Parameters.Length is 1 or 2 && method.Parameters[method.Parameters.Length - 1].Type.ToDisplayString() == "Levee.Http.StandInRequest";
    }

    private static readonly SymbolDisplayFormat Shown = SymbolDisplayFormat.MinimallyQualifiedFormat
        .WithMemberOptions(SymbolDisplayMemberOptions.IncludeType | SymbolDisplayMemberOptions.IncludeParameters)
        .WithParameterOptions(SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName)
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>Each action of a dropped provider's that answers something.</summary>
    private static void Dropped(SymbolAnalysisContext context, INamedTypeSymbol type, AttributeData declared)
    {
        foreach (var method in ProviderActionMethods.Of(type))
        {
            if (Answer(method.ReturnType) is { } answer && answer.ToDisplayString() != "Levee.Unit")
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.DropAnswers, method.Locations.FirstOrDefault(l => l.IsInSource) ?? Where(declared, type, context.CancellationToken),
                    type.Name, method.Name, $"answers {answer.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}"));
            }
        }
    }

    /// <summary>The <c>T</c> of an action's <c>Task&lt;Result&lt;T&gt;&gt;</c> (or <c>ValueTask</c>), or null where it's no such answer.</summary>
    private static ITypeSymbol? Answer(ITypeSymbol returned) =>
        returned is INamedTypeSymbol { Name: "Task" or "ValueTask", TypeArguments.Length: 1 } task
        && task.TypeArguments[0] is INamedTypeSymbol { Name: "Result", TypeArguments.Length: 1 } result
            ? result.TypeArguments[0]
            : null;

    /// <summary>An SDK call (<c>SendAsync(t =&gt; ...)</c>) in an action of a dropped provider's that answers nothing: the SDK reads its answer itself.</summary>
    private static void SentThroughSdk(OperationAnalysisContext context, INamedTypeSymbol client)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (!SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType?.OriginalDefinition, client) || invocation.TargetMethod.Name != "SendAsync"
            || invocation.TargetMethod.Parameters.FirstOrDefault()?.Type.Name != "Func"
            || context.ContainingSymbol is not IMethodSymbol { ContainingType: { } type } method
            || !method.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == ActionAttribute)
            || type.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == ProviderAttribute) is not { } declared
            || (declared.NamedArguments.FirstOrDefault(a => a.Key == "Dev").Value.Value is int dev ? dev : 0) != StandInRule.Drop
            || Answer(method.ReturnType)?.ToDisplayString() != "Levee.Unit")
        {
            return;
        }
        context.ReportDiagnostic(Diagnostic.Create(Descriptors.DropAnswers, invocation.Syntax.GetLocation(), type.Name, method.Name,
            "is sent through its vendor's SDK, which reads its answer itself"));
    }

    private static string Named(AttributeData provider) => provider.ConstructorArguments.FirstOrDefault().Value as string ?? "<your-provider>";

    private static Location Where(AttributeData attribute, INamedTypeSymbol type, CancellationToken ct) =>
        attribute.ApplicationSyntaxReference?.GetSyntax(ct).GetLocation() ?? type.Locations.FirstOrDefault() ?? Location.None;
}
