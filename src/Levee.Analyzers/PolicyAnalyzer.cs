using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE113: an access policy reads the key of the scope it authorizes. An input-scoped operation runs in the scope its
/// input names, so a policy that grants by the access word alone, or asks only whether the scope is the platform's, lets a
/// caller into every tenant. A grant to a caller held to a parent (<c>IParentScopedPrincipal</c>) or a member
/// (<c>IMemberPrincipal</c>) is credited branch by branch: the database holds its work to its parent's partitions, and its
/// parent-level reads to that parent, or a member's to the partitions it belongs to.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class PolicyAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.ScopeUnread);

    private static readonly string[] HeldCallers = ["Levee.IParentScopedPrincipal", "Levee.IMemberPrincipal"];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var role = Roles.Of(start.Options);
            // A test's policy is a fake, there to let its operations through.
            if (role == Role.None || Roles.IsTest(role)
                || start.Compilation.GetTypeByMetadataName("Levee.IAccessPolicy") is not { } policy
                || start.Compilation.GetTypeByMetadataName("Levee.WorkScope") is not { } scope)
            {
                return;
            }
            // Callers the database holds where they reach: to a parent's partitions, or to a member's own.
            var parent = HeldCallers.Select(start.Compilation.GetTypeByMetadataName).OfType<INamedTypeSymbol>().ToImmutableArray();
            start.RegisterSymbolStartAction(symbol => OnType(symbol, policy, scope, parent), SymbolKind.NamedType);
        });
    }

    private static void OnType(SymbolStartAnalysisContext context, INamedTypeSymbol policy, INamedTypeSymbol scope, ImmutableArray<INamedTypeSymbol> parent)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        // Judged where AuthorizeAsync is written: a policy that inherits it is its base's.
        if (!type.AllInterfaces.Contains(policy, SymbolEqualityComparer.Default)
            || policy.GetMembers("AuthorizeAsync").FirstOrDefault() is not { } authorize
            || !SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(authorize)?.ContainingType, type))
        {
            return;
        }
        var read = 0;
        var deniesAll = 0;
        var implementation = type.FindImplementationForInterfaceMember(authorize);
        context.RegisterOperationBlockAction(b =>
        {
            if (SymbolEqualityComparer.Default.Equals(b.OwningSymbol, implementation)
                && b.OperationBlocks.All(block => Returns(block, parent).All(value => Refuses(value, parent))))
            {
                Interlocked.Exchange(ref deniesAll, 1);
            }
        });
        context.RegisterOperationAction(c =>
        {
            if (ReadsKey(c.Operation, scope))
            {
                Interlocked.Exchange(ref read, 1);
            }
        }, OperationKind.PropertyReference, OperationKind.DeconstructionAssignment, OperationKind.RecursivePattern);
        context.RegisterSymbolEndAction(end =>
        {
            if (Volatile.Read(ref read) == 0 && Volatile.Read(ref deniesAll) == 0 && type.Locations.FirstOrDefault(l => l.IsInSource) is { } location && !Known.IsLeveeGenerated(location.SourceTree))
            {
                end.ReportDiagnostic(Diagnostic.Create(Descriptors.ScopeUnread, location, type.Name));
            }
        });
    }

    /// <summary>
    /// The scope's Key, in a member access or a property pattern, or bound by a deconstruction. Platform alone is only
    /// whether there's a key: a policy that reads nothing else grants every tenant alike.
    /// </summary>
    private static bool ReadsKey(IOperation operation, INamedTypeSymbol scope) => operation switch
    {
        IPropertyReferenceOperation { Property.Name: "Key" } p => SymbolEqualityComparer.Default.Equals(p.Property.ContainingType, scope)
            && p.Parent is not IPropertySubpatternOperation { Pattern: IDiscardPatternOperation },
        IDeconstructionAssignmentOperation d => SymbolEqualityComparer.Default.Equals(d.Value.Type, scope)
            && (d.Target is IDeclarationExpressionOperation { Expression: ITupleOperation declared } ? declared : d.Target as ITupleOperation) is { } tuple
            && tuple.Elements.Length > 0 && tuple.Elements[0] is not IDiscardOperation,
        IRecursivePatternOperation { DeconstructSymbol: IMethodSymbol deconstruct } r => SymbolEqualityComparer.Default.Equals(deconstruct.ContainingType, scope)
            && r.DeconstructionSubpatterns.Length > 0 && r.DeconstructionSubpatterns[0] is not IDiscardPatternOperation,
        _ => false,
    };

    /// <summary>
    /// What the method returns, not what a lambda or local function in it does, nor what an <c>if</c> returns only for a
    /// caller held to a parent.
    /// </summary>
    private static IEnumerable<IOperation> Returns(IOperation operation, ImmutableArray<INamedTypeSymbol> parent)
    {
        foreach (var child in operation.ChildOperations)
        {
            if (child is IReturnOperation { ReturnedValue: { } value })
            {
                yield return value;
            }
            else if (child is IConditionalOperation { Type: null or { SpecialType: SpecialType.System_Void } } branch && HeldToParent(branch.Condition, parent))
            {
                foreach (var nested in branch.WhenFalse is { } otherwise ? Returns(otherwise, parent) : [])
                {
                    yield return nested;
                }
            }
            else if (child is not (IAnonymousFunctionOperation or ILocalFunctionOperation))
            {
                foreach (var nested in Returns(child, parent))
                {
                    yield return nested;
                }
            }
        }
    }

    /// <summary>A condition true only for a caller held to a parent: a pattern that requires one, alone or and-ed with others.</summary>
    private static bool HeldToParent(IOperation condition, ImmutableArray<INamedTypeSymbol> parent) => !parent.IsEmpty && condition switch
    {
        IIsPatternOperation test => Requires(test.Pattern, parent),
        IIsTypeOperation { IsNegated: false } test => Is(test.TypeOperand, parent),
        IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalAnd } both => HeldToParent(both.LeftOperand, parent) || HeldToParent(both.RightOperand, parent),
        IParenthesizedOperation inner => HeldToParent(inner.Operand, parent),
        _ => false,
    };

    /// <summary>A pattern that matches only a caller held to a parent: its type, or one of a tuple's or a property's patterns, never negated.</summary>
    private static bool Requires(IPatternOperation pattern, ImmutableArray<INamedTypeSymbol> parent) => pattern switch
    {
        IDeclarationPatternOperation declared => Is(declared.MatchedType, parent),
        ITypePatternOperation typed => Is(typed.MatchedType, parent),
        IRecursivePatternOperation recursive => Is(recursive.MatchedType, parent)
            || recursive.DeconstructionSubpatterns.Any(p => Requires(p, parent))
            || recursive.PropertySubpatterns.Any(p => Requires(p.Pattern, parent)),
        IBinaryPatternOperation { OperatorKind: BinaryOperatorKind.And } both => Requires(both.LeftPattern, parent) || Requires(both.RightPattern, parent),
        IBinaryPatternOperation { OperatorKind: BinaryOperatorKind.Or } either => Requires(either.LeftPattern, parent) && Requires(either.RightPattern, parent),
        _ => false,
    };

    private static bool Is(ITypeSymbol? type, ImmutableArray<INamedTypeSymbol> parent) =>
        type is not null && parent.Any(held => SymbolEqualityComparer.Default.Equals(type, held) || type.AllInterfaces.Contains(held, SymbolEqualityComparer.Default));

    /// <summary>
    /// A value that's never a grant: one of Error's factories, a static readonly Error, a throw, or only those through a conditional, a switch or
    /// a completed task. A policy that returns nothing else grants no scope, so it needn't read one. A grant in a branch that holds only
    /// for a caller held to a parent is credited: the database holds that caller's work to its parent.
    /// </summary>
    private static bool Refuses(IOperation value, ImmutableArray<INamedTypeSymbol> parent)
    {
        while (value is IConversionOperation conversion)
        {
            value = conversion.Operand;
        }
        return value switch
        {
            IThrowOperation => true,
            // A refusal made once and returned every time: an Error held where nothing can swap it for null.
            IFieldReferenceOperation { Field: { IsStatic: true, IsReadOnly: true, NullableAnnotation: NullableAnnotation.NotAnnotated,
                Type: { Name: "Error", ContainingNamespace: { Name: "Levee", ContainingNamespace.IsGlobalNamespace: true } } } } => true,
            IInvocationOperation { TargetMethod: { IsStatic: true, ContainingType: { Name: "Error", ContainingNamespace: { Name: "Levee", ContainingNamespace.IsGlobalNamespace: true } } } } => true,
            IInvocationOperation { TargetMethod: { Name: "FromResult", ContainingType.Name: "ValueTask" or "Task" }, Arguments.Length: 1 } wrap => Refuses(wrap.Arguments[0].Value, parent),
            IObjectCreationOperation { Type.Name: "ValueTask", Arguments.Length: 1 } wrap => Refuses(wrap.Arguments[0].Value, parent),
            IConditionalOperation { WhenFalse: { } whenFalse } conditional =>
                (HeldToParent(conditional.Condition, parent) || Refuses(conditional.WhenTrue, parent)) && Refuses(whenFalse, parent),
            ISwitchExpressionOperation switched => switched.Arms.All(a => (!parent.IsEmpty && Requires(a.Pattern, parent)) || Refuses(a.Value, parent)),
            _ => false,
        };
    }
}
