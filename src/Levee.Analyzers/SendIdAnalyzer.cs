using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE130: a send id is made where the send is decided. What's passed to a parameter marked <c>[SendId]</c> is a send id
/// the method passing it was handed: a plain reference to a parameter of its own marked so, taken by value and never written
/// there. Two edges take one unmarked: an Adapter's or Infrastructure's method implementing an interface's, passing on the
/// parameter the interface's method marks; and an operation's handler in Application, passing a member of its operation, any
/// depth, which the operation that decided to send made.
/// </summary>
/// <remarks>
/// Judged by the mark, never by following values: the port, the typed client and the handler are each another project's
/// code, so a mark on a referenced method's parameter holds its callers here as one in source does.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SendIdAnalyzer : DiagnosticAnalyzer
{
    private const string Attribute = "Levee.SendIdAttribute";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Descriptors.SendIdMade, Descriptors.SendIdInHandler, Descriptors.SendIdRewritten);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var role = Roles.Of(start.Options);
            if (role == Role.None || Roles.IsTest(role) || !Roles.UsesLevee(start.Compilation) || start.Compilation.GetTypeByMetadataName(Attribute) is null)
            {
                return;
            }
            start.RegisterOperationAction(c => Known.Unless(c, () => OnArgument(c, role)), OperationKind.Argument);
        });
    }

    internal static bool Marked(IParameterSymbol parameter) =>
        parameter.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == Attribute);

    private static void OnArgument(OperationAnalysisContext context, Role role)
    {
        var argument = (IArgumentOperation)context.Operation;
        if (argument.Parameter is not { ContainingSymbol: IMethodSymbol target } parameter || !Marked(parameter))
        {
            return;
        }
        var method = ProviderAnalyzer.Caller(context.ContainingSymbol) as IMethodSymbol;
        var name = $"{method?.ContainingType?.Name}.{method?.Name}";
        var value = Plain(argument.Value);
        var operation = Handled(method, role);
        if (value is IParameterReferenceOperation reference && Carried(reference.Parameter, role))
        {
            var carried = reference.Parameter;
            var how = carried.RefKind != RefKind.None ? $"takes by {carried.RefKind.ToString().ToLowerInvariant()}"
                : Written(argument, carried, method) ? "writes" : null;
            if (how is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.SendIdRewritten, argument.Value.Syntax.GetLocation(), name, carried.Name, how,
                    carried.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
            }
            return;
        }
        // An operation the handler writes is one it made: what's read of it is made there too.
        if (operation is not null && Read(value, operation) && !Written(argument, operation, method))
        {
            return;
        }
        var passed = argument.ArgumentKind == ArgumentKind.Explicit ? argument.Value.Syntax.ToString() : "its default";
        var to = $"{target.ContainingType?.Name}.{target.Name}";
        var at = argument.ArgumentKind == ArgumentKind.Explicit ? argument.Value.Syntax.GetLocation() : argument.Parent?.Syntax.GetLocation() ?? argument.Syntax.GetLocation();
        // A parameter passed on unmarked is the one to mark, by its own name; anything made takes the name it's passed as.
        var declared = value is IParameterReferenceOperation unmarked ? unmarked.Parameter : parameter;
        context.ReportDiagnostic(operation is not null
            ? Diagnostic.Create(Descriptors.SendIdInHandler, at, name, passed, to, parameter.Name, operation.Type.Name, operation.Name)
            : Diagnostic.Create(Descriptors.SendIdMade, at, name, passed, to, parameter.Name,
                declared.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat), declared.Name));
    }

    /// <summary>LEVEE023's own check of a key's parameters: written anywhere in the body the argument is written in.</summary>
    private static bool Written(IOperation argument, IParameterSymbol parameter, IMethodSymbol? method) =>
        ProviderAnalyzer.Writes(ProviderAnalyzer.Body(argument), parameter, method);

    /// <summary>
    /// Whether <paramref name="parameter"/> holds a send id its method was handed: marked itself, or, in an Adapter or
    /// Infrastructure project, of a method implementing an interface's (implicitly or explicitly) whose parameter is.
    /// </summary>
    private static bool Carried(IParameterSymbol parameter, Role role) =>
        Marked(parameter)
        || role is Role.Adapter or Role.Infrastructure && parameter.ContainingSymbol is IMethodSymbol method
            && Implemented(method).Any(m => m.Parameters.Length > parameter.Ordinal && Marked(m.Parameters[parameter.Ordinal]));

    private static IEnumerable<IMethodSymbol> Implemented(IMethodSymbol method) =>
        method.ExplicitInterfaceImplementations.Concat(method.ContainingType is { } type
            ? type.AllInterfaces.SelectMany(i => i.GetMembers().OfType<IMethodSymbol>())
                .Where(m => SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(m), method))
            : []);

    /// <summary>The operation parameter of an Application handler's <c>HandleAsync</c>, or null for any other method.</summary>
    private static IParameterSymbol? Handled(IMethodSymbol? method, Role role) =>
        role == Role.Application && method is { Parameters.Length: > 0 }
            && Implemented(method).Any(m => m.Name == "HandleAsync" && Known.Is(m.ContainingType, "IOperationHandler", 2))
            ? method.Parameters[0]
            : null;

    /// <summary>Whether <paramref name="value"/> reads a member of <paramref name="operation"/>, at any depth: what its input carries.</summary>
    private static bool Read(IOperation value, IParameterSymbol operation)
    {
        var at = value;
        var members = 0;
        while (true)
        {
            switch (Plain(at))
            {
                case IPropertyReferenceOperation { Instance: { } instance, Arguments.Length: 0 }:
                    at = instance;
                    break;
                case IFieldReferenceOperation { Instance: { } instance }:
                    at = instance;
                    break;
                case IParameterReferenceOperation reference:
                    return members > 0 && SymbolEqualityComparer.Default.Equals(reference.Parameter, operation);
                default:
                    return false;
            }
            members++;
        }
    }

    /// <summary>A value as it's written, through the conversions the compiler adds that call nothing (a nullable's, an identity).</summary>
    private static IOperation Plain(IOperation value)
    {
        while (value is IConversionOperation { IsImplicit: true, OperatorMethod: null } conversion)
        {
            value = conversion.Operand;
        }
        return value;
    }
}
