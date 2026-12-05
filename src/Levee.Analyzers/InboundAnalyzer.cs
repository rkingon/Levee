using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE126: a source's <c>Connect</c> that reaches Data Protection (its provider, a protector, an unprotect) in the delegate
/// assigned to it, which is how a webhook key the app keeps protected is opened by hand. The shape, not the value: whatever
/// it opens, a lookup that holds the key ring is one <c>ConnectFrom</c> replaces.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class InboundAnalyzer : DiagnosticAnalyzer
{
    private const string DataProtection = "Microsoft.AspNetCore.DataProtection";

    private static readonly ImmutableHashSet<string> KeyRing = ImmutableHashSet.Create(
        "IDataProtectionProvider", "IDataProtector", "IPersistedDataProtector", "ITimeLimitedDataProtector");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.ConnectOpensByHand);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (Roles.Of(start.Options) == Role.None || start.Compilation.GetTypeByMetadataName("Levee.InboundOptions") is not { } options)
            {
                return;
            }
            // Every way a property is set: =, ??= and a delegate's +=, in a statement or an object initializer.
            start.RegisterOperationAction(c =>
            {
                var assignment = (IAssignmentOperation)c.Operation;
                if (assignment.Target is not IPropertyReferenceOperation { Property: { Name: "Connect" } property }
                    || !SymbolEqualityComparer.Default.Equals(property.ContainingType, options))
                {
                    return;
                }
                var body = Body(assignment.Value);
                if (body is null || Reached(body) is not { } reached)
                {
                    return;
                }
                c.ReportDiagnostic(Diagnostic.Create(Descriptors.ConnectOpensByHand, reached.Syntax.GetLocation(), Source(assignment), Named(reached)));
            }, OperationKind.SimpleAssignment, OperationKind.CoalesceAssignment, OperationKind.CompoundAssignment);
        });
    }

    /// <summary>The delegate's own body: a lambda's, or a local function's or method's a method group names in this compilation.</summary>
    private static IOperation? Body(IOperation value)
    {
        while (value is IConversionOperation or IDelegateCreationOperation)
        {
            value = value is IConversionOperation conversion ? conversion.Operand : ((IDelegateCreationOperation)value).Target;
        }
        return value switch
        {
            IAnonymousFunctionOperation lambda => lambda.Body,
            IMethodReferenceOperation { Method: var method } reference => Declared(reference, method),
            _ => null,
        };
    }

    private static IOperation? Declared(IOperation from, IMethodSymbol method)
    {
        var syntax = method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
        // A method group in the same tree is read from it; one declared elsewhere is the app's helper, outside the shape this rule holds.
        return syntax is not null && syntax.SyntaxTree == from.Syntax.SyntaxTree ? from.SemanticModel?.GetOperation(syntax) : null;
    }

    /// <summary>
    /// The first operation in <paramref name="body"/> that holds or calls Data Protection's key ring, followed into a local
    /// function or a method of the same file it calls or names.
    /// </summary>
    private static IOperation? Reached(IOperation body, HashSet<IMethodSymbol>? followed = null)
    {
        followed ??= new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        foreach (var operation in body.Descendants())
        {
            if (operation is IInvocationOperation { TargetMethod: var method } && method.ContainingNamespace?.ToDisplayString() == DataProtection)
            {
                return operation;
            }
            if (operation.Type is INamedTypeSymbol type && KeyRing.Contains(type.Name) && type.ContainingNamespace?.ToDisplayString() == DataProtection)
            {
                return operation;
            }
            var called = operation switch
            {
                IInvocationOperation invocation => invocation.TargetMethod,
                IMethodReferenceOperation reference => reference.Method,
                _ => null,
            };
            if (called is not null && followed.Add(called.OriginalDefinition) && Declared(operation, called.OriginalDefinition) is { } declared
                && Reached(declared, followed) is { } inner)
            {
                return inner;
            }
        }
        return null;
    }

    // The key ring's own type where it's what's held (a protector resolved from services), else the call that reaches it.
    private static string Named(IOperation reached) => reached is IInvocationOperation { TargetMethod: var method } && method.ContainingNamespace?.ToDisplayString() == DataProtection
        ? $"{method.ContainingType.Name}.{method.Name}"
        : reached.Type!.Name;

    /// <summary>The source the options are for, from the <c>AddLeveeInbound&lt;TSource, TRecord&gt;</c> they configure; a placeholder where none is seen.</summary>
    private static string Source(IOperation assignment)
    {
        for (var at = assignment.Parent; at is not null; at = at.Parent)
        {
            if (at is IInvocationOperation { TargetMethod: { Name: "AddLeveeInbound", TypeArguments.Length: 2 } add })
            {
                return add.TypeArguments[0].Name;
            }
        }
        return "<YourSource>";
    }
}
