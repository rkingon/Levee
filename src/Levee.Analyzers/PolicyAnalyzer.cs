using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE113: an access policy reads the key of the scope it authorizes, and so does a module's grant (<c>IAccessGrants</c>).
/// An input-scoped operation runs in the scope its input names, so a policy that grants by the access word alone, or asks
/// only whether the scope is the platform's, lets a caller into every tenant. A grant to a caller held to a parent
/// (<c>IParentScopedPrincipal</c>) or a member (<c>IMemberPrincipal</c>) is credited branch by branch: the database holds
/// its work to its parent's partitions, and its parent-level reads to that parent, or a member's to the partitions it
/// belongs to. A policy's branch that grants only what a module granted (<c>request.ModuleGranted</c>) is credited too: the
/// grant was judged where it's written.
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
            var grants = start.Compilation.GetTypeByMetadataName("Levee.IAccessGrants");
            // Callers the database holds where they reach: to a parent's partitions, or to a member's own.
            var parent = HeldCallers.Select(start.Compilation.GetTypeByMetadataName).OfType<INamedTypeSymbol>().ToImmutableArray();
            start.RegisterSymbolStartAction(symbol => OnType(symbol, policy, grants, scope, parent), SymbolKind.NamedType);
        });
    }

    /// <summary>The decision a type writes of <paramref name="contract"/>'s <paramref name="method"/>; null where it inherits it, or doesn't implement it.</summary>
    private static ISymbol? Written(INamedTypeSymbol type, INamedTypeSymbol? contract, string method) =>
        contract is not null && type.AllInterfaces.Contains(contract, SymbolEqualityComparer.Default)
            && contract.GetMembers(method).FirstOrDefault() is { } member
            && type.FindImplementationForInterfaceMember(member) is { } written
            && SymbolEqualityComparer.Default.Equals(written.ContainingType, type)
            ? written
            : null;

    private static void OnType(SymbolStartAnalysisContext context, INamedTypeSymbol policy, INamedTypeSymbol? grants, INamedTypeSymbol scope,
        ImmutableArray<INamedTypeSymbol> parent)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        // Judged where each decision is written: one inherited is its base's.
        var authorize = Written(type, policy, "AuthorizeAsync");
        var grant = Written(type, grants, "GrantsAsync");
        if (authorize is null && grant is null)
        {
            return;
        }
        var read = 0;
        var deniesAll = 0;
        var grantsNone = 0;
        // Which of the type's methods read the key, and which of its own each calls: a grant's credit is what it reaches.
        var reads = new System.Collections.Concurrent.ConcurrentDictionary<ISymbol, bool>(SymbolEqualityComparer.Default);
        var calls = new System.Collections.Concurrent.ConcurrentBag<(ISymbol From, ISymbol To)>();
        context.RegisterOperationBlockAction(b =>
        {
            if (authorize is not null && SymbolEqualityComparer.Default.Equals(b.OwningSymbol, authorize)
                && b.OperationBlocks.All(block => Returns(block, parent, grant: false).All(value => Refuses(value, parent, grant: false))))
            {
                Interlocked.Exchange(ref deniesAll, 1);
            }
            if (grant is not null && SymbolEqualityComparer.Default.Equals(b.OwningSymbol, grant)
                && b.OperationBlocks.All(block => Returns(block, parent, grant: true).All(value => Refuses(value, parent, grant: true))))
            {
                Interlocked.Exchange(ref grantsNone, 1);
            }
        });
        context.RegisterOperationAction(c =>
        {
            if (ReadsKey(c.Operation, scope))
            {
                Interlocked.Exchange(ref read, 1);
                reads[c.ContainingSymbol] = true;
            }
            else if (c.Operation is IInvocationOperation { TargetMethod: var target } && SymbolEqualityComparer.Default.Equals(target.ContainingType?.OriginalDefinition, type))
            {
                calls.Add((c.ContainingSymbol, target.OriginalDefinition));
            }
        }, OperationKind.PropertyReference, OperationKind.DeconstructionAssignment, OperationKind.RecursivePattern, OperationKind.Invocation);
        context.RegisterSymbolEndAction(end =>
        {
            var policyUnread = authorize is not null && Volatile.Read(ref read) == 0 && Volatile.Read(ref deniesAll) == 0;
            var grantUnread = grant is not null && Volatile.Read(ref grantsNone) == 0 && !Reaches(grant, reads, calls);
            if ((policyUnread || grantUnread) && type.Locations.FirstOrDefault(l => l.IsInSource) is { } location && !Known.IsLeveeGenerated(location.SourceTree))
            {
                end.ReportDiagnostic(Diagnostic.Create(Descriptors.ScopeUnread, location, type.Name));
            }
        });
    }

    /// <summary>Whether <paramref name="from"/>, or a method of its type it calls at any depth, reads the key.</summary>
    private static bool Reaches(ISymbol from, System.Collections.Concurrent.ConcurrentDictionary<ISymbol, bool> reads,
        System.Collections.Concurrent.ConcurrentBag<(ISymbol From, ISymbol To)> calls)
    {
        var edges = calls.ToLookup(c => c.From, c => c.To, SymbolEqualityComparer.Default);
        var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var next = new Stack<ISymbol>([from]);
        while (next.Count > 0)
        {
            var method = next.Pop();
            if (!seen.Add(method))
            {
                continue;
            }
            if (reads.ContainsKey(method))
            {
                return true;
            }
            foreach (var called in edges[method])
            {
                next.Push(called);
            }
        }
        return false;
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
    /// caller held to a parent, or (a policy's) only what a module granted.
    /// </summary>
    private static IEnumerable<IOperation> Returns(IOperation operation, ImmutableArray<INamedTypeSymbol> parent, bool grant)
    {
        foreach (var child in operation.ChildOperations)
        {
            foreach (var value in Returned(child, parent, grant))
            {
                yield return value;
            }
        }
    }

    /// <summary>What <paramref name="operation"/> returns, itself a return (an unbraced branch) or in what it holds.</summary>
    private static IEnumerable<IOperation> Returned(IOperation operation, ImmutableArray<INamedTypeSymbol> parent, bool grant) => operation switch
    {
        IReturnOperation { ReturnedValue: { } value } => [value],
        IConditionalOperation { Type: null or { SpecialType: SpecialType.System_Void } } branch
            when HeldToParent(branch.Condition, parent) || (!grant && ModuleGranted(branch.Condition)) =>
            branch.WhenFalse is { } otherwise ? Returned(otherwise, parent, grant) : [],
        IAnonymousFunctionOperation or ILocalFunctionOperation => [],
        _ => Returns(operation, parent, grant),
    };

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

    /// <summary>A condition true only where a module's grant granted: <c>request.ModuleGranted</c>, alone or and-ed with others.</summary>
    private static bool ModuleGranted(IOperation? condition) => condition switch
    {
        IPropertyReferenceOperation { Property: var property } => IsModuleGranted(property),
        IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalAnd } both => ModuleGranted(both.LeftOperand) || ModuleGranted(both.RightOperand),
        IBinaryOperation { OperatorKind: BinaryOperatorKind.Equals, RightOperand.ConstantValue: { HasValue: true, Value: true } } equals => ModuleGranted(equals.LeftOperand),
        IIsPatternOperation test => ModuleGranted(test.Pattern),
        IParenthesizedOperation inner => ModuleGranted(inner.Operand),
        _ => false,
    };

    /// <summary>A pattern that matches only where a module granted: <c>{ ModuleGranted: true }</c> on the request, alone or and-ed.</summary>
    private static bool ModuleGranted(IPatternOperation pattern) => pattern switch
    {
        IRecursivePatternOperation recursive => recursive.PropertySubpatterns.Any(p => p.Member is IPropertyReferenceOperation { Property: var property }
            && IsModuleGranted(property) && p.Pattern is IConstantPatternOperation { Value.ConstantValue: { HasValue: true, Value: true } }),
        IBinaryPatternOperation { OperatorKind: BinaryOperatorKind.And } both => ModuleGranted(both.LeftPattern) || ModuleGranted(both.RightPattern),
        _ => false,
    };

    private static bool IsModuleGranted(IPropertySymbol property) =>
        property is { Name: "ModuleGranted", ContainingType: { Name: "AccessRequest", ContainingNamespace: { Name: "Levee", ContainingNamespace.IsGlobalNamespace: true } } };

    /// <summary>
    /// A value that's never a grant: for a policy, one of Error's factories, a static readonly Error, a throw; for a module's
    /// grant, <c>false</c>, a throw, or a test true only for a caller held to a parent; or only those through a conditional, a switch or a completed task. What returns nothing
    /// else grants no scope, so it needn't read one. A grant in a branch that holds only for a caller held to a parent is
    /// credited: the database holds that caller's work to its parent; so is a policy's that holds only where a module granted.
    /// </summary>
    private static bool Refuses(IOperation value, ImmutableArray<INamedTypeSymbol> parent, bool grant)
    {
        while (value is IConversionOperation conversion)
        {
            value = conversion.Operand;
        }
        return value switch
        {
            IThrowOperation => true,
            _ when grant && value.ConstantValue is { HasValue: true, Value: false } => true,
            // A grant's answer that's true only for a caller held to a parent or a member.
            _ when grant && HeldToParent(value, parent) => true,
            // A refusal made once and returned every time: an Error held where nothing can swap it for null.
            IFieldReferenceOperation { Field: { IsStatic: true, IsReadOnly: true, NullableAnnotation: NullableAnnotation.NotAnnotated,
                Type: { Name: "Error", ContainingNamespace: { Name: "Levee", ContainingNamespace.IsGlobalNamespace: true } } } } => !grant,
            IInvocationOperation { TargetMethod: { IsStatic: true, ContainingType: { Name: "Error", ContainingNamespace: { Name: "Levee", ContainingNamespace.IsGlobalNamespace: true } } } } => !grant,
            IInvocationOperation { TargetMethod: { Name: "FromResult", ContainingType.Name: "ValueTask" or "Task" }, Arguments.Length: 1 } wrap => Refuses(wrap.Arguments[0].Value, parent, grant),
            IObjectCreationOperation { Type.Name: "ValueTask", Arguments.Length: 1 } wrap => Refuses(wrap.Arguments[0].Value, parent, grant),
            IConditionalOperation { WhenFalse: { } whenFalse } conditional =>
                (HeldToParent(conditional.Condition, parent) || (!grant && ModuleGranted(conditional.Condition)) || Refuses(conditional.WhenTrue, parent, grant))
                && Refuses(whenFalse, parent, grant),
            ISwitchExpressionOperation switched => switched.Arms.All(a =>
                (!parent.IsEmpty && Requires(a.Pattern, parent)) || (!grant && (ModuleGranted(a.Guard) || ModuleGranted(a.Pattern))) || Refuses(a.Value, parent, grant)),
            _ => false,
        };
    }
}
