using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE119: a product event is a type the app declares. <c>context.Track</c> takes only a <c>[ProductEvent]</c> record by its
/// static type, so what reaches the audit is what the catalog names; and a drain asks an event what it is by type, never by
/// comparing its name to one written by hand. Where it's declared, the generator holds the record itself.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ProductEventAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableHashSet<string> Names = ImmutableHashSet.Create("Operation", "Event");

    // A kind's text, compared by hand, where Levee has the enum.
    private static readonly ImmutableHashSet<string> Kinds = ImmutableHashSet.Create("SubjectKind");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Descriptors.EventImprovised, Descriptors.EventByName, Descriptors.EventKindByName);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var role = Roles.Of(start.Options);
            if (role == Role.None || start.Compilation.GetTypeByMetadataName("Levee.OperationContext") is not { } operationContext
                || start.Compilation.GetTypeByMetadataName("Levee.ProductEvent") is not { } productEvent)
            {
                return;
            }
            // A type's findings are reported as the type ends, in source order: its members' bodies are analyzed concurrently, and
            // reported as each finished, two in one type came out in either order from one build to the next.
            start.RegisterSymbolStartAction(type =>
            {
                var found = new System.Collections.Concurrent.ConcurrentQueue<Diagnostic>();
                type.RegisterOperationAction(c => Known.Unless(c, () => OnTrack(c, operationContext, found.Enqueue)), OperationKind.Invocation,
                    OperationKind.MethodReference);
                type.RegisterSymbolEndAction(end =>
                {
                    foreach (var diagnostic in found.OrderBy(d => d.Location.SourceTree?.FilePath, StringComparer.Ordinal).ThenBy(d => d.Location.SourceSpan.Start))
                    {
                        end.ReportDiagnostic(diagnostic);
                    }
                });
            }, SymbolKind.NamedType);
            // A test asserts the names an app's events go by: that's what it's for.
            if (!Roles.IsTest(role))
            {
                start.RegisterOperationAction(c => Known.Unless(c, () => OnComparison(c, productEvent)), OperationKind.Binary, OperationKind.Invocation,
                    OperationKind.ConstantPattern, OperationKind.CaseClause);
            }
        });
    }

    private static void OnTrack(OperationAnalysisContext context, INamedTypeSymbol operationContext, Action<Diagnostic> report)
    {
        var method = context.Operation switch
        {
            IInvocationOperation i => i.TargetMethod,
            IMethodReferenceOperation m => m.Method,
            _ => null,
        };
        if (method is not { Name: "Track", TypeArguments.Length: 1 } || !SymbolEqualityComparer.Default.Equals(method.ContainingType, operationContext))
        {
            return;
        }
        var tracked = method.TypeArguments[0];
        (string What, string Why)? improvised = tracked switch
        {
            { TypeKind: TypeKind.Error } => null,
            INamedTypeSymbol { IsAnonymousType: true } => ("an anonymous type", "which nothing declares"),
            ITypeParameterSymbol parameter => (parameter.Name, "a type parameter, which the build can't follow to what it is"),
            { SpecialType: SpecialType.System_Object } or { TypeKind: TypeKind.Dynamic } => (tracked.ToDisplayString(), "which says nothing of what it holds"),
            INamedTypeSymbol named when Known.IsOperation(named) => (named.ToDisplayString(), "an operation, whose own call is its event"),
            INamedTypeSymbol named when named.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == Known.ProductEventAttribute) => null,
            _ => (tracked.ToDisplayString(), "which isn't a [ProductEvent] record"),
        };
        if (improvised is { } found)
        {
            var (name, members, values) = Declaration(tracked, context.Operation);
            var receiver = (context.Operation as IInvocationOperation)?.Instance?.Syntax.ToString() ?? "context";
            report(Diagnostic.Create(Descriptors.EventImprovised, context.Operation.Syntax.GetLocation(), found.What, found.Why, name, members, receiver, values));
        }
    }

    /// <summary>
    /// The record the fix declares and what it's made of: an anonymous type's members and the values handed it, a record's
    /// own name and parameters; what the build can't read is a placeholder.
    /// </summary>
    private static (string Name, string Members, string Values) Declaration(ITypeSymbol tracked, IOperation track)
    {
        if (tracked is INamedTypeSymbol { IsAnonymousType: true } anonymous)
        {
            var properties = anonymous.GetMembers().OfType<IPropertySymbol>().ToList();
            var members = string.Join(", ", properties.Select(p => $"{p.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)} {p.Name}"));
            var handed = (track as IInvocationOperation)?.Arguments.Select(a => Unconverted(a.Value)).OfType<IAnonymousObjectCreationOperation>().FirstOrDefault();
            var values = handed is null
                ? "<YourValues>"
                : string.Join(", ", handed.Initializers.Select(i => i is ISimpleAssignmentOperation set ? set.Value.Syntax.ToString() : i.Syntax.ToString()));
            return ("<YourEvent>", members.Length == 0 ? "<YourMembers>" : members, values);
        }
        if (tracked is INamedTypeSymbol { IsRecord: true } record && !Known.IsOperation(record)
            && record.InstanceConstructors.Where(c => !(c.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(c.Parameters[0].Type, record))).OrderByDescending(c => c.Parameters.Length).FirstOrDefault() is { } primary)
        {
            var members = string.Join(", ", primary.Parameters.Select(p => $"{p.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)} {p.Name}"));
            return (record.Name, members.Length == 0 ? "<YourMembers>" : members, "<YourValues>");
        }
        return ("<YourEvent>", "<YourMembers>", "<YourValues>");
    }

    private static IOperation Unconverted(IOperation value) => value is IConversionOperation conversion ? Unconverted(conversion.Operand) : value;

    private static void OnComparison(OperationAnalysisContext context, INamedTypeSymbol productEvent)
    {
        var (named, name) = context.Operation switch
        {
            IBinaryOperation { OperatorKind: BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals } binary =>
                Compared([binary.LeftOperand, binary.RightOperand], productEvent),
            // string.Equals, a comparer's, an instance's own: whichever holds the name and the text.
            IInvocationOperation { TargetMethod.Name: "Equals" } call =>
                Compared([.. call.Arguments.Select(a => a.Value), .. call.Instance is null ? [] : new[] { Instance(call.Instance) }], productEvent),
            IConstantPatternOperation { Value.ConstantValue: { HasValue: true, Value: string text } } pattern =>
                (Matched(pattern, productEvent), text),
            ISingleValueCaseClauseOperation { Value.ConstantValue: { HasValue: true, Value: string text } } clause =>
                (clause.Parent is ISwitchCaseOperation { Parent: ISwitchOperation choice } ? Property(choice.Value, productEvent) : null, text),
            _ => (null, null),
        };
        if (named is not null && name is not null)
        {
            var receiver = Receiver(named, context.Operation);
            if (Kinds.Contains(named.Property.Name))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.EventKindByName, context.Operation.Syntax.GetLocation(), named.Property.Name, name, receiver));
                return;
            }
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.EventByName, context.Operation.Syntax.GetLocation(), named.Property.Name, name,
                receiver, Named(context.Compilation, name) ?? "<YourOperation>"));
        }
    }

    /// <summary>Which of ProductEvent's names one of the values is, and the text another is, when both are there.</summary>
    private static (IPropertyReferenceOperation? Named, string? Text) Compared(IReadOnlyList<IOperation> values, INamedTypeSymbol productEvent)
    {
        var named = values.Select(v => Property(v, productEvent)).FirstOrDefault(n => n is not null);
        var text = values.Select(v => Strip(v).ConstantValue).FirstOrDefault(c => c is { HasValue: true, Value: string }).Value as string;
        return (named, text);
    }

    /// <summary>A <c>?.Equals</c> is called on what its conditional access reads.</summary>
    private static IOperation Instance(IOperation instance)
    {
        if (instance is not IConditionalAccessInstanceOperation)
        {
            return instance;
        }
        for (var at = instance.Parent; at is not null; at = at.Parent)
        {
            if (at is IConditionalAccessOperation access)
            {
                return access.Operation;
            }
        }
        return instance;
    }

    /// <summary>What a constant pattern tests: a member a property pattern names, or the value an <c>is</c> or a switch reads, through <c>and</c>, <c>or</c> and <c>not</c>.</summary>
    private static IPropertyReferenceOperation? Matched(IPatternOperation pattern, INamedTypeSymbol productEvent)
    {
        IOperation at = pattern;
        while (at.Parent is IBinaryPatternOperation or INegatedPatternOperation)
        {
            at = at.Parent;
        }
        return at.Parent switch
        {
            IPropertySubpatternOperation sub => Property(sub.Member, productEvent),
            IIsPatternOperation test => Property(test.Value, productEvent),
            ISwitchExpressionArmOperation { Parent: ISwitchExpressionOperation choice } => Property(choice.Value, productEvent),
            IPatternCaseClauseOperation { Parent: ISwitchCaseOperation { Parent: ISwitchOperation choice } } => Property(choice.Value, productEvent),
            _ => null,
        };
    }

    /// <summary>
    /// What the event was read from, as the code names it: the instance of a member read, or the value a pattern tests (its
    /// own instance is the pattern's input, written nowhere).
    /// </summary>
    private static string Receiver(IPropertyReferenceOperation named, IOperation at)
    {
        if (named.Instance is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.PatternInput })
        {
            for (var parent = at; parent is not null; parent = parent.Parent)
            {
                var tested = parent switch
                {
                    IIsPatternOperation test => test.Value,
                    ISwitchExpressionOperation choice => choice.Value,
                    ISwitchOperation choice => choice.Value,
                    _ => null,
                };
                if (tested is { Syntax: { } value })
                {
                    return value.ToString();
                }
            }
            return "<yourEvent>";
        }
        return named.Instance is { Syntax: { } of } and not IConditionalAccessInstanceOperation ? of.ToString() : "<yourEvent>";
    }

    /// <summary>The read of Operation, Event or SubjectKind, when the value reads that property of a <see cref="Levee.ProductEvent"/>.</summary>
    private static IPropertyReferenceOperation? Property(IOperation value, INamedTypeSymbol productEvent) =>
        Strip(value) is IPropertyReferenceOperation { Property: { } property } read && (Names.Contains(property.Name) || Kinds.Contains(property.Name))
            && SymbolEqualityComparer.Default.Equals(property.ContainingType, productEvent)
            ? read
            : null;

    /// <summary>The operation or [ProductEvent] record an event's name is: by its catalog name, its event's name, or its type's.</summary>
    private static string? Named(Compilation compilation, string name)
    {
        var pending = new Stack<INamespaceSymbol>([compilation.GlobalNamespace]);
        while (pending.Count > 0)
        {
            var at = pending.Pop();
            foreach (var space in at.GetNamespaceMembers())
            {
                if (!(at.IsGlobalNamespace && space.Name is "System" or "Microsoft" or "Internal" or "Windows"))
                {
                    pending.Push(space);
                }
            }
            foreach (var type in at.GetTypeMembers())
            {
                foreach (var attribute in type.GetAttributes())
                {
                    var declared = attribute.ConstructorArguments.FirstOrDefault().Value as string;
                    var display = attribute.AttributeClass?.ToDisplayString();
                    if ((display == Known.OperationAttribute && declared == name)
                        || (display == Known.ProductEventAttribute && (declared == name || (declared is null && type.Name == name))))
                    {
                        return type.Name;
                    }
                }
            }
        }
        return null;
    }

    private static IOperation Strip(IOperation value)
    {
        while (value is IConversionOperation conversion)
        {
            value = conversion.Operand;
        }
        return value is IConditionalAccessOperation access ? Strip(access.WhenNotNull) : value;
    }
}
