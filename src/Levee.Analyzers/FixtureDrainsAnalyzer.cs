using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE211: a pipeline test's database that installs the app's modules, where a module a drain reads is referenced
/// (Levee.Events), says which drains it grants. It grants only what it's told, as the Tool grants only the drains the app
/// declares: a fixture told neither would leave a Host that composes a drain without its role, refused as it starts.
/// Before 0.18 the fixture made a <c>drain</c> role from the modules alone; the build names the setting that replaces it.
/// Judged where the options are made whole: an initializer, or a <c>with</c> on options the build sees made, a <c>new</c>
/// or a field or property of the project's own initialized with one. Options made from options it can't see are the
/// start's to refuse; a list of no modules installs none.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class FixtureDrainsAnalyzer : DiagnosticAnalyzer
{
    private const string Options = "Levee.Testing.LeveePostgresOptions";
    private const string DrainsRead = "Levee.Events";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.FixtureDrainsUnsaid);

    /// <summary>What options say of the three settings: <see cref="Modules"/> installing some, and whether each drain's setting is said; null where unseen.</summary>
    private readonly record struct Said(bool? Modules, bool? Plan, bool? DrainRole)
    {
        public static Said Nothing => new(false, false, false);

        public Said Over(Said basis) => new(Modules ?? basis.Modules, Plan ?? basis.Plan, DrainRole ?? basis.DrainRole);

        public bool Unsaid => Modules == true && Plan == false && DrainRole == false;
    }

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (start.Compilation.GetTypeByMetadataName(Options) is not { } options
                || !start.Compilation.ReferencedAssemblyNames.Any(a => a.Name == DrainsRead))
            {
                return;
            }
            // Options a member of the project's own is initialized with, by the member; each made, with where; each member a with reads.
            var initialized = new ConcurrentDictionary<ISymbol, IOperation>(SymbolEqualityComparer.Default);
            var made = new ConcurrentBag<IOperation>();
            var bases = new ConcurrentDictionary<ISymbol, bool>(SymbolEqualityComparer.Default);
            var used = new ConcurrentDictionary<ISymbol, bool>(SymbolEqualityComparer.Default);
            start.RegisterOperationAction(c => Known.Unless(c, () =>
            {
                if (!SymbolEqualityComparer.Default.Equals(c.Operation.Type, options))
                {
                    return;
                }
                made.Add(c.Operation);
                if (Member(c.Operation) is { } member)
                {
                    initialized[member] = c.Operation;
                }
                if (c.Operation is IWithOperation { Operand: var operand } && Referenced(operand) is { } basis)
                {
                    bases[basis] = true;
                }
            }), OperationKind.ObjectCreation, OperationKind.With);
            start.RegisterOperationAction(c => Known.Unless(c, () =>
            {
                if (Referenced(c.Operation) is { } member && SymbolEqualityComparer.Default.Equals(TypeOf(member), options)
                    && c.Operation.Parent is not IWithOperation)
                {
                    used[member] = true;
                }
            }), OperationKind.FieldReference, OperationKind.PropertyReference);
            start.RegisterCompilationEndAction(end =>
            {
                foreach (var operation in made)
                {
                    // Options made only to be made into others by a with are judged as that is.
                    if (Unwrapped(operation).Parent is var parent && (parent is IWithOperation { Operand: var operand } && Unwrapped(operand) == operation
                        || parent is IConversionOperation { Parent: IWithOperation } or IParenthesizedOperation { Parent: IWithOperation }))
                    {
                        continue;
                    }
                    // Options a member holds only to be made into others by with are judged as each of those is.
                    if (Member(operation) is { } member && bases.ContainsKey(member) && !used.ContainsKey(member))
                    {
                        continue;
                    }
                    if (Of(operation, initialized, 0).Unsaid)
                    {
                        end.ReportDiagnostic(Diagnostic.Create(Descriptors.FixtureDrainsUnsaid, operation.Syntax.GetLocation()));
                    }
                }
            });
        });
    }

    /// <summary>What <paramref name="operation"/>'s options say, its basis's beneath a with's; unseen where its basis isn't made where the build sees it.</summary>
    private static Said Of(IOperation operation, ConcurrentDictionary<ISymbol, IOperation> initialized, int depth) => operation switch
    {
        IObjectCreationOperation creation => Set(creation.Initializer).Over(Said.Nothing),
        IWithOperation with => Set(with.Initializer).Over(depth < 8 && Basis(with.Operand, initialized) is { } basis ? Of(basis, initialized, depth + 1) : new Said(null, null, null)),
        _ => new Said(null, null, null),
    };

    private static IOperation? Basis(IOperation operand, ConcurrentDictionary<ISymbol, IOperation> initialized) =>
        Unwrapped(operand) switch
        {
            IObjectCreationOperation or IWithOperation => Unwrapped(operand),
            var reference when Referenced(reference) is { } member && initialized.TryGetValue(member, out var made) => made,
            _ => null,
        };

    /// <summary>What an initializer sets: each setting assigned said, <c>Modules</c> installing some unless its list is provably empty.</summary>
    private static Said Set(IObjectOrCollectionInitializerOperation? initializer)
    {
        bool? modules = null, plan = null, drainRole = null;
        foreach (var assignment in initializer?.Initializers.OfType<ISimpleAssignmentOperation>() ?? [])
        {
            switch ((assignment.Target as IPropertyReferenceOperation)?.Property.Name)
            {
                case "Modules":
                    modules = !Empty(assignment.Value);
                    break;
                case "Plan":
                    plan = true;
                    break;
                case "DrainRole":
                    drainRole = true;
                    break;
            }
        }
        return new(modules, plan, drainRole);
    }

    /// <summary>A list of no modules, as written: <c>[]</c>, <c>new T[0]</c>, <c>new T[] { }</c> or <c>Array.Empty&lt;T&gt;()</c>.</summary>
    private static bool Empty(IOperation value) => Unwrapped(value) switch
    {
        ICollectionExpressionOperation collection => collection.Elements.Length == 0,
        IArrayCreationOperation array => array.Initializer is { ElementValues.Length: 0 }
            || array.Initializer is null && array.DimensionSizes.Length == 1 && array.DimensionSizes[0].ConstantValue is { HasValue: true, Value: 0 },
        IInvocationOperation { TargetMethod: { Name: "Empty", ContainingType: { Name: "Array", ContainingNamespace.Name: "System" } } } => true,
        _ => false,
    };

    private static IOperation Unwrapped(IOperation operation)
    {
        while (true)
        {
            switch (operation)
            {
                case IConversionOperation conversion:
                    operation = conversion.Operand;
                    break;
                case IParenthesizedOperation parenthesized:
                    operation = parenthesized.Operand;
                    break;
                default:
                    return operation;
            }
        }
    }

    /// <summary>The project's own static field or property <paramref name="operation"/> reads.</summary>
    private static ISymbol? Referenced(IOperation operation) => Unwrapped(operation) switch
    {
        IFieldReferenceOperation { Field: { IsStatic: true } field } when field.Locations.Any(l => l.IsInSource) => field,
        IPropertyReferenceOperation { Property: { IsStatic: true } property } when property.Locations.Any(l => l.IsInSource) => property,
        _ => null,
    };

    private static ITypeSymbol? TypeOf(ISymbol member) => member switch
    {
        IFieldSymbol field => field.Type,
        IPropertySymbol property => property.Type,
        _ => null,
    };

    /// <summary>The field or property <paramref name="operation"/> initializes, where it's the whole of its initializer.</summary>
    private static ISymbol? Member(IOperation operation) =>
        (operation.Parent is IConversionOperation conversion ? conversion.Parent : operation.Parent) switch
        {
            IFieldInitializerOperation { InitializedFields.Length: 1 } field => field.InitializedFields[0],
            IPropertyInitializerOperation { InitializedProperties.Length: 1 } property => property.InitializedProperties[0],
            _ => null,
        };
}
