using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE254: a person's consent for a holder (<c>Holders = Holders.Consent</c>) is begun and finished under one access word, by
/// operations that both consent for the holder: each begin a consent mapping maps (<c>MapLeveeConsent</c>'s, and each form added
/// with <c>.Form(...)</c>, on the call or on the builder it returned) against the finish that mapping sends, as the delegates
/// make them (a lambda's returned type, a method group's declared one). One that can't be told from what it's handed, beside
/// one that consents for a holder, can't be proven to match, so it fires too.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class HolderConsentMappingAnalyzer : DiagnosticAnalyzer
{
    private const string Consent = "Holders.Consent";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.HolderConsentMapped);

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
            start.RegisterOperationAction(c => Known.Unless(c, () => OnMapping(c)), OperationKind.Invocation);
        });
    }

    private static void OnMapping(OperationAnalysisContext context)
    {
        var call = (IInvocationOperation)context.Operation;
        if (Kind(call.TargetMethod) is not { } kind)
        {
            return;
        }
        var begin = Argument(call, "begin");
        var finish = kind == Mapping.Map ? Argument(call, "finish") : FinishOf(call);
        if (begin is null)
        {
            return;
        }
        var begun = Made(begin);
        var finished = finish is null ? null : Made(finish);
        if (Judged(begun, finished) is not { } why)
        {
            return;
        }
        context.ReportDiagnostic(Diagnostic.Create(Descriptors.HolderConsentMapped, call.Syntax.GetLocation(), Named(begun), Named(finished), why,
            Word(begun) ?? Word(finished) ?? "<your-access>"));
    }

    private enum Mapping
    {
        Map,
        Form,
    }

    private static Mapping? Kind(IMethodSymbol method) =>
        method.ContainingNamespace?.ToDisplayString() is "Levee.Web" or "Levee.AspNetCore"
            ? (method.ContainingType.Name, method.Name) switch
            {
                ("LeveeConsentEndpointRouteBuilderExtensions", "MapLeveeConsent") => Mapping.Map,
                ("LeveeConsentBuilder", "Form") => Mapping.Form,
                _ => null,
            }
            : null;

    private static IOperation? Argument(IInvocationOperation call, string name) =>
        call.Arguments.FirstOrDefault(a => a.Parameter?.Name == name)?.Value;

    /// <summary>
    /// The finish a form is added under: the mapping its builder came from, followed through a chain of calls, or a local
    /// assigned once from one in the same body; null where it can't be followed.
    /// </summary>
    private static IOperation? FinishOf(IInvocationOperation form)
    {
        var receiver = Unwrapped(form.Instance);
        for (var hops = 0; hops < 16 && receiver is not null; hops++)
        {
            switch (receiver)
            {
                case IInvocationOperation chained when Kind(chained.TargetMethod) is { } kind:
                    if (kind == Mapping.Map)
                    {
                        return Argument(chained, "finish");
                    }
                    receiver = Unwrapped(chained.Instance);
                    break;
                case ILocalReferenceOperation local:
                    receiver = Unwrapped(Assigned(form, local.Local));
                    break;
                default:
                    return null;
            }
        }
        return null;
    }

    private static IOperation? Unwrapped(IOperation? operation) => operation is IConversionOperation conversion ? Unwrapped(conversion.Operand) : operation;

    /// <summary>What <paramref name="local"/> is given in the body <paramref name="at"/> is in: its one initializer or assignment, else none.</summary>
    private static IOperation? Assigned(IOperation at, ILocalSymbol local)
    {
        var body = at;
        while (body.Parent is { } up)
        {
            body = up;
        }
        var given = body.Descendants().Select(o => o switch
        {
            IVariableDeclaratorOperation declared when SymbolEqualityComparer.Default.Equals(declared.Symbol, local) => declared.Initializer?.Value,
            ISimpleAssignmentOperation { Target: ILocalReferenceOperation target } assigned when SymbolEqualityComparer.Default.Equals(target.Local, local) => assigned.Value,
            _ => null,
        }).Where(v => v is not null).ToList();
        return given.Count == 1 ? given[0] : null;
    }

    /// <summary>The operation type a begin's or finish's delegate makes: each type its lambda returns, or its method's; none where it's an interface or can't be read.</summary>
    private static INamedTypeSymbol? Made(IOperation handed)
    {
        var value = Unwrapped(handed);
        if (value is IDelegateCreationOperation created)
        {
            value = created.Target;
        }
        if (value is ILocalReferenceOperation local && Assigned(handed, local.Local) is { } given)
        {
            return Made(given);
        }
        return value switch
        {
            IMethodReferenceOperation method => Concrete(method.Method.ReturnType),
            IAnonymousFunctionOperation lambda => One(lambda.Body.Descendants().OfType<IReturnOperation>()
                .Where(r => r.ReturnedValue is not null && Enclosing(r) == lambda)
                .Select(r => Concrete(Unwrapped(r.ReturnedValue)!.Type))),
            _ => null,
        };
    }

    private static IAnonymousFunctionOperation? Enclosing(IOperation operation)
    {
        for (var up = operation.Parent; up is not null; up = up.Parent)
        {
            if (up is IAnonymousFunctionOperation lambda)
            {
                return lambda;
            }
        }
        return null;
    }

    private static INamedTypeSymbol? One(IEnumerable<INamedTypeSymbol?> types)
    {
        var all = types.ToList();
        return all.Count > 0 && all.All(t => t is not null && SymbolEqualityComparer.Default.Equals(t, all[0])) ? all[0] : null;
    }

    private static INamedTypeSymbol? Concrete(ITypeSymbol? type) =>
        type is INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct } named && Declared(named) is not null ? named : null;

    private static AttributeData? Declared(INamedTypeSymbol type) =>
        type.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "Levee.OperationAttribute");

    private static bool Consents(INamedTypeSymbol? type) =>
        type is not null && Declared(type)?.NamedArguments.Any(n => n.Key == "Holders" && n.Value.Value is 2) == true;

    private static string? Word(INamedTypeSymbol? type) =>
        type is not null && Declared(type) is { ConstructorArguments.Length: >= 2 } declared ? declared.ConstructorArguments[1].Value as string : null;

    private static string Named(INamedTypeSymbol? type) => type?.Name ?? "an operation it can't tell from what it's handed (an interface, or more than one)";

    /// <summary>Why the pair doesn't hold, where either consents for a holder: null where neither does, or both do under one word.</summary>
    private static string? Judged(INamedTypeSymbol? begun, INamedTypeSymbol? finished)
    {
        var (begins, finishes) = (Consents(begun), Consents(finished));
        if (!begins && !finishes)
        {
            return null;
        }
        if (begun is null || finished is null)
        {
            return $"one of them consents for a holder ({Consent}) and the other can't be told";
        }
        if (begins != finishes)
        {
            return $"{(begins ? begun.Name : finished.Name)} consents for a holder ({Consent}) and {(begins ? finished.Name : begun.Name)} doesn't";
        }
        return Word(begun) == Word(finished) ? null : $"declare the access words '{Word(begun)}' and '{Word(finished)}'";
    }
}
