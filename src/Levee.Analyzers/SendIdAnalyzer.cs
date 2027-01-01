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
/// depth, which the operation that decided to send made. Any of them that's a <c>Guid</c> is passed as its text too, the same
/// every time it's written. A method implementing an interface's is held by the interface's
/// mark, its callers' only one; and a method or lambda that marks one is never made a delegate that doesn't.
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
        ImmutableArray.Create(Descriptors.SendIdMade, Descriptors.SendIdInHandler, Descriptors.SendIdRewritten, Descriptors.SendIdPortUnmarked,
            Descriptors.SendIdConverted);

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
            start.RegisterOperationAction(c => Known.Unless(c, () => OnDelegate(c)), OperationKind.DelegateCreation);
        });
    }

    internal static bool Marked(IParameterSymbol parameter) =>
        parameter.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == Attribute);

    /// <summary>Marked, and by every interface method its method implements: what holds every caller of it.</summary>
    internal static bool Holds(IParameterSymbol parameter) => Marked(parameter) && UnmarkedPort(parameter) is null;

    /// <summary>An interface's method <paramref name="parameter"/>'s method implements that doesn't mark it, or null.</summary>
    private static IMethodSymbol? UnmarkedPort(IParameterSymbol parameter) =>
        parameter.ContainingSymbol is IMethodSymbol method
            ? Implemented(method).FirstOrDefault(m => m.Parameters.Length > parameter.Ordinal && !Marked(m.Parameters[parameter.Ordinal]))
            : null;

    private static void OnArgument(OperationAnalysisContext context, Role role)
    {
        var argument = (IArgumentOperation)context.Operation;
        if (argument.Parameter is not { ContainingSymbol: IMethodSymbol target } parameter || !Marked(parameter))
        {
            return;
        }
        var method = ProviderAnalyzer.Caller(context.ContainingSymbol) as IMethodSymbol;
        var name = $"{method?.ContainingType?.Name}.{method?.Name}";
        var value = Plain(Worded(Plain(argument.Value)) ?? argument.Value);
        var operation = Handled(method, role);
        if (value is IParameterReferenceOperation { Parameter: var from } && UnmarkedPort(from) is { } port)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.SendIdPortUnmarked, argument.Value.Syntax.GetLocation(), name, from.Name,
                $"{target.ContainingType?.Name}.{target.Name}", parameter.Name, $"{port.ContainingType.Name}.{port.Name}",
                from.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
            return;
        }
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

    /// <summary>
    /// A method or lambda whose parameter is marked, made a delegate whose parameter isn't: a call through it is held by the
    /// delegate's parameters, so the mark would hold nothing.
    /// </summary>
    private static void OnDelegate(OperationAnalysisContext context)
    {
        var creation = (IDelegateCreationOperation)context.Operation;
        var method = creation.Target switch
        {
            IMethodReferenceOperation reference => reference.Method,
            IAnonymousFunctionOperation function => function.Symbol,
            _ => null,
        };
        if (method is null || creation.Type is not INamedTypeSymbol { DelegateInvokeMethod: { } invoke } type
            || method.Parameters.FirstOrDefault(p => Marked(p) && !(invoke.Parameters.Length > p.Ordinal && Marked(invoke.Parameters[p.Ordinal]))) is not { } lost)
        {
            return;
        }
        var caller = ProviderAnalyzer.Caller(context.ContainingSymbol);
        string Shown(ITypeSymbol t) => t.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        var parameters = string.Join(", ", method.Parameters.Select(p =>
            $"{(Marked(p) ? "[SendId] " : "")}{(p.RefKind == RefKind.None ? "" : $"{p.RefKind.ToString().ToLowerInvariant()} ")}{Shown(p.Type)} {p.Name}"));
        context.ReportDiagnostic(Diagnostic.Create(Descriptors.SendIdConverted, creation.Target.Syntax.GetLocation(),
            $"{caller?.ContainingType?.Name}.{caller?.Name}", method.MethodKind == MethodKind.AnonymousFunction ? "a lambda" : $"{method.ContainingType?.Name}.{method.Name}",
            Shown(type), lost.Name, method.ReturnsVoid ? "void" : Shown(method.ReturnType), parameters));
    }

    /// <summary>LEVEE023's own check of a key's parameters: written anywhere in the body the argument is written in.</summary>
    private static bool Written(IOperation argument, IParameterSymbol parameter, IMethodSymbol? method) =>
        ProviderAnalyzer.Writes(ProviderAnalyzer.Body(argument), parameter, method);

    /// <summary>
    /// Whether <paramref name="parameter"/> holds a send id its method was handed: marked itself, or, in an Adapter or
    /// Infrastructure project, of a method implementing an interface's (implicitly or explicitly) whose parameter is. One whose
    /// interface doesn't mark it is told apart before.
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

    /// <summary>
    /// The <c>Guid</c> whose text <paramref name="value"/> is and nothing more (<c>id.ToString()</c>, <c>$"{id}"</c>, either
    /// in a constant format), or null. A Guid's alone: another type's text may turn on the culture of the run that writes it.
    /// </summary>
    private static IOperation? Worded(IOperation value)
    {
        static bool Constant(IOperation? format) => format is null || format.ConstantValue.HasValue;
        var held = value switch
        {
            IInvocationOperation { TargetMethod.Name: "ToString", Instance: { } instance } written
                when written.Arguments.All(a => a.Parameter?.Type.SpecialType != SpecialType.System_String || Constant(a.Value)) => instance,
            IInterpolatedStringOperation { Parts.Length: 1 } text when text.Parts[0] is IInterpolationOperation { Alignment: null } part && Constant(part.FormatString) => part.Expression,
            _ => null,
        };
        return held?.Type is INamedTypeSymbol { MetadataName: "Guid", ContainingType: null, ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } ? held : null;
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
