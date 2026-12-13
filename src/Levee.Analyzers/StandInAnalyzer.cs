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
/// fakes and are held to none of it.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class StandInAnalyzer : DiagnosticAnalyzer
{
    private const string ProviderAttribute = "Levee.Http.ProviderAttribute";
    private const string ActionAttribute = "Levee.Http.ProviderActionAttribute";
    private const string StandInAttribute = "Levee.Http.StandInAttribute";
    private const string ProviderClient = "Levee.Http.ProviderClient`1";

    // Levee.Http.DevUses: 0 is undeclared.
    private const int StandIn = 1;
    private const int Real = 4;
    private const int Drop = 6;

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Descriptors.DevUndeclared, Descriptors.DropAnswers, Descriptors.RealUnexplained);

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
                            if (dev is 0 or StandIn)
                            {
                                // A provider whose every action is a declared delivery is answered by its captures: that's its declaration.
                                if (!AllDelivered(type))
                                {
                                    standing[type] = (attribute, dev);
                                }
                            }
                            else if (dev == Real && string.IsNullOrWhiteSpace(attribute.NamedArguments.FirstOrDefault(a => a.Key == "Because").Value.Value as string))
                            {
                                c.ReportDiagnostic(Diagnostic.Create(Descriptors.RealUnexplained, Where(attribute, type, c.CancellationToken), type.Name, Named(attribute)));
                            }
                            else if (dev == Drop)
                            {
                                Dropped(c, type, attribute);
                            }
                            break;
                        case StandInAttribute when attribute.ConstructorArguments.FirstOrDefault().Value is INamedTypeSymbol provider
                            && attribute.NamedArguments.FirstOrDefault(a => a.Key == "Scenario").Value.Value is null:
                            answered[provider.OriginalDefinition] = true;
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
                        dev == 0 ? "declares nothing for Development" : "declares a stand-in (Dev = DevUses.StandIn)"));
                }
            });
        });
    }

    private static bool AllDelivered(INamedTypeSymbol type) =>
        type.GetMembers().OfType<IMethodSymbol>().Where(m => m.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == ActionAttribute)).ToList() is { Count: > 0 } actions
        && actions.All(m => m.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "Levee.Http.DeliversAttribute"));

    /// <summary>Each action of a dropped provider's that answers something.</summary>
    private static void Dropped(SymbolAnalysisContext context, INamedTypeSymbol type, AttributeData declared)
    {
        foreach (var method in type.GetMembers().OfType<IMethodSymbol>().Where(m => m.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == ActionAttribute)))
        {
            if (Answer(method.ReturnType) is { } answer && answer.ToDisplayString() != "Levee.Unit")
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.DropAnswers, method.Locations.FirstOrDefault() ?? Where(declared, type, context.CancellationToken),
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
            || (declared.NamedArguments.FirstOrDefault(a => a.Key == "Dev").Value.Value is int dev ? dev : 0) != Drop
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
