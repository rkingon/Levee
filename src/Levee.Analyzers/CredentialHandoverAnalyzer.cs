using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE152: <c>ICredentialHandover</c> is taken only in the constructor of an adapter marked <c>[Adapter(TakesCredentials = true)]</c>,
/// in an Adapter project, serving a port; it hands a credential to that adapter alone (<c>this</c>), into a lambda written in the
/// call or a method of its own, never as a delegate. LEVEE153: a <c>HandedCredential&lt;T&gt;</c> is only ever a parameter, and
/// nothing read from one (directly, through a local it was put in, or inside a local object or collection it was written into)
/// is returned, kept beyond the body's own locals, handed to a delegate the body didn't make, or put in an error or an exception.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CredentialHandoverAnalyzer : DiagnosticAnalyzer
{
    private const string Handover = "Levee.ICredentialHandover";
    private const string Handed = "Levee.HandedCredential`1";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Descriptors.HandoverHeld, Descriptors.HandoverNotItself, Descriptors.HandoverConverted, Descriptors.HandoverUsedElsewhere,
            Descriptors.HandedKept, Descriptors.HandedEscapes);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var role = Roles.Of(start.Options);
            if (role == Role.None || Roles.IsTest(role) || start.Compilation.GetTypeByMetadataName(Handover) is not { } handover
                || start.Compilation.GetTypeByMetadataName(Handed) is not { } handed)
            {
                return;
            }
            var types = new Types(handover, handed, role);
            start.RegisterSymbolAction(c => OnSymbol(c, types), SymbolKind.Field, SymbolKind.Property, SymbolKind.Method);
            start.RegisterOperationAction(c => Known.Unless(c, () => OnLocal(c, types)), OperationKind.VariableDeclarator);
            start.RegisterOperationAction(c => Known.Unless(c, () => OnInvocation(c, types)), OperationKind.Invocation);
            start.RegisterOperationAction(c => Known.Unless(c, () => OnMethodReference(c, types)), OperationKind.MethodReference);
            start.RegisterOperationBlockAction(c => OnBody(c, types));
        });
    }

    private sealed class Types(INamedTypeSymbol handover, INamedTypeSymbol handed, Role role)
    {
        public INamedTypeSymbol Handover { get; } = handover;

        public INamedTypeSymbol Handed { get; } = handed;

        public Role Role { get; } = role;

        public bool IsHandover(ITypeSymbol? type) => SymbolEqualityComparer.Default.Equals(type, Handover);

        public bool IsHanded(ITypeSymbol? type) => type is INamedTypeSymbol named && SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, Handed);

        /// <summary>Whether <paramref name="type"/> is, or is made of, a handed credential (a list of them, a task of one).</summary>
        public bool Holds(ITypeSymbol? type, int depth = 0) =>
            depth < 8 && type switch
            {
                _ when IsHanded(type) => true,
                IArrayTypeSymbol array => Holds(array.ElementType, depth + 1),
                INamedTypeSymbol named => named.TypeArguments.Any(a => Holds(a, depth + 1)),
                _ => false,
            };
    }

    private static bool InSource(ISymbol symbol, out Location location)
    {
        location = symbol.Locations.FirstOrDefault() ?? Location.None;
        return location.IsInSource && !Known.IsLeveeGenerated(location.SourceTree);
    }

    private static string NameOf(ISymbol containing) => containing.ContainingType?.Name ?? containing.Name;

    /// <summary>Why <paramref name="type"/> may not hold the handover, or null for an adapter marked for it, in an Adapter project, serving a port.</summary>
    private static string? Unfit(INamedTypeSymbol? type, Role role)
    {
        if (type is null || role != Role.Adapter)
        {
            return "isn't in an Adapter project";
        }
        var marked = type.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == Known.AdapterAttribute)?
            .NamedArguments.FirstOrDefault(a => a.Key == "TakesCredentials").Value.Value is true;
        return !marked ? "isn't marked [Adapter(TakesCredentials = true)]"
            : !type.AllInterfaces.Any(Known.IsPort) ? "serves no port"
            : null;
    }

    private static void OnSymbol(SymbolAnalysisContext context, Types types)
    {
        if (!InSource(context.Symbol, out var at))
        {
            return;
        }
        switch (context.Symbol)
        {
            case IFieldSymbol { IsImplicitlyDeclared: false } field:
                Held(field.Type, field.ContainingType, $"a field, {field.Name}");
                Kept(field.Type, $"a field, {field.Name}");
                break;
            case IPropertySymbol property:
                Held(property.Type, property.ContainingType, $"a property, {property.Name}");
                Kept(property.Type, $"a property, {property.Name}");
                break;
            case IMethodSymbol method:
                if (method.MethodKind is MethodKind.PropertyGet or MethodKind.PropertySet)
                {
                    return;
                }
                Held(method.ReturnType, method.ContainingType, $"what {method.Name} answers");
                Kept(method.ReturnType, $"what {method.Name} answers");
                foreach (var parameter in method.Parameters)
                {
                    var where = InSource(parameter, out var spot) ? spot : at;
                    if (types.IsHandover(parameter.Type)
                        && (method.MethodKind == MethodKind.Constructor ? Unfit(method.ContainingType, types.Role) : "only an adapter's constructor takes it") is { } why)
                    {
                        var how = method.MethodKind == MethodKind.Constructor ? "a constructor's" : "a method's";
                        context.ReportDiagnostic(Diagnostic.Create(Descriptors.HandoverHeld, where, NameOf(method), $"{how} parameter, {parameter.Name}", why));
                    }
                    if (types.Holds(parameter.Type) && !types.IsHanded(parameter.Type))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(Descriptors.HandedKept, where, NameOf(method), $"a parameter of {parameter.Type.Name}, {parameter.Name}"));
                    }
                }
                break;
        }

        void Held(ITypeSymbol type, INamedTypeSymbol? owner, string how)
        {
            // An adapter marked for it keeps what its constructor took: a field it's held in is its own.
            if (types.IsHandover(type) && Unfit(owner, types.Role) is { } why)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.HandoverHeld, at, owner?.Name ?? context.Symbol.Name, how, why));
            }
        }

        void Kept(ITypeSymbol type, string how)
        {
            if (types.Holds(type))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.HandedKept, at, NameOf(context.Symbol), how));
            }
        }
    }

    private static void OnLocal(OperationAnalysisContext context, Types types)
    {
        var local = ((IVariableDeclaratorOperation)context.Operation).Symbol;
        if (types.IsHandover(local.Type))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.HandoverHeld, context.Operation.Syntax.GetLocation(), NameOf(context.ContainingSymbol),
                $"a local, {local.Name}", "is a local, which only a resolution from the container fills"));
        }
        if (types.Holds(local.Type))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.HandedKept, context.Operation.Syntax.GetLocation(), NameOf(context.ContainingSymbol), $"a local, {local.Name}"));
        }
    }

    private static void OnInvocation(OperationAnalysisContext context, Types types)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var caller = NameOf(context.ContainingSymbol);
        // A resolution from the container, by its type or a generic's argument.
        if (CodeRules.LocatorMembers.Contains(invocation.TargetMethod.Name)
            && (invocation.TargetMethod.TypeArguments.Any(types.IsHandover)
                || invocation.Arguments.Any(a => a.Value is ITypeOfOperation { TypeOperand: var asked } && types.IsHandover(asked))))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.HandoverHeld, invocation.Syntax.GetLocation(), caller, "a resolution from the container",
                "is resolved by hand"));
            return;
        }
        if (invocation.TargetMethod.Name != "OpenAsync" || !types.IsHandover(invocation.TargetMethod.ContainingType))
        {
            return;
        }
        var adapter = invocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "adapter")?.Value;
        if (Unconverted(adapter) is not IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance })
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.HandoverNotItself, (adapter ?? invocation).Syntax.GetLocation(), caller,
                adapter?.Syntax.ToString() ?? "nothing"));
        }
        var use = invocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "use")?.Value;
        if (Unconverted(use) is IDelegateCreationOperation { Target: var target } && Own(target, context.ContainingSymbol.ContainingType))
        {
            return;
        }
        if (use is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.HandoverUsedElsewhere, use.Syntax.GetLocation(), caller, use.Syntax.ToString()));
        }
    }

    /// <summary>Whether the delegate's target is the adapter's own code: a lambda written here, or its own method, on itself or static.</summary>
    private static bool Own(IOperation target, INamedTypeSymbol? adapter) => target switch
    {
        IAnonymousFunctionOperation => true,
        IMethodReferenceOperation reference => SymbolEqualityComparer.Default.Equals(reference.Method.ContainingType, adapter)
            && (reference.Method.IsStatic || Unconverted(reference.Instance) is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance }),
        _ => false,
    };

    private static IOperation? Unconverted(IOperation? operation)
    {
        while (operation is IConversionOperation conversion)
        {
            operation = conversion.Operand;
        }
        return operation;
    }

    private static void OnMethodReference(OperationAnalysisContext context, Types types)
    {
        var reference = (IMethodReferenceOperation)context.Operation;
        if (reference.Method.Name == "OpenAsync" && types.IsHandover(reference.Method.ContainingType))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.HandoverConverted, reference.Syntax.GetLocation(), NameOf(context.ContainingSymbol)));
        }
    }

    /// <summary>Each body (a method, a local function, a lambda) handed a credential as its parameter: what's read from it stays there.</summary>
    private static void OnBody(OperationBlockAnalysisContext context, Types types)
    {
        foreach (var block in context.OperationBlocks)
        {
            if (Known.IsLeveeGenerated(block.Syntax.SyntaxTree))
            {
                continue;
            }
            if (context.OwningSymbol is IMethodSymbol method && method.Parameters.Any(p => types.IsHanded(p.Type)))
            {
                Judge(context, types, block, [.. method.Parameters.Where(p => types.IsHanded(p.Type))]);
            }
            foreach (var inner in block.Descendants())
            {
                var symbol = inner switch
                {
                    IAnonymousFunctionOperation lambda => lambda.Symbol,
                    ILocalFunctionOperation local => local.Symbol,
                    _ => null,
                };
                if (symbol is not null && symbol.Parameters.Any(p => types.IsHanded(p.Type)))
                {
                    Judge(context, types, inner, [.. symbol.Parameters.Where(p => types.IsHanded(p.Type))]);
                }
            }
        }
    }

    private static void Judge(OperationBlockAnalysisContext context, Types types, IOperation body, IReadOnlyList<IParameterSymbol> handed)
    {
        var caller = NameOf(context.OwningSymbol);
        var span = body.Syntax.Span;
        // Locals that hold what's handed, to a fixpoint: one assigned from one that does holds it too. And locals it was written
        // into: by the member it was written under (cli.StartInfo.Environment[...] = key fills cli's StartInfo, never its
        // ExitCode), or whole, through a collection's own method or indexer (parts.Add(key)).
        var tainted = new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default);
        var filled = new Dictionary<ILocalSymbol, HashSet<string>>(SymbolEqualityComparer.Default);
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var operation in body.Descendants())
            {
                switch (operation)
                {
                    case IVariableDeclaratorOperation { Initializer.Value: var initial } declarator:
                        changed |= Assigned(declarator.Symbol, initial);
                        break;
                    case IAssignmentOperation { Target: ILocalReferenceOperation target } assignment:
                        changed |= Assigned(target.Local, assignment.Value);
                        break;
                    case IAssignmentOperation assignment when Escapes(assignment.Value) && Path(assignment.Target) is (ILocalReferenceOperation root, var member):
                        changed |= Fill(root.Local, member);
                        break;
                    case IInvocationOperation { TargetMethod.IsStatic: false, Instance: { } receiver } invocation
                        when invocation.Arguments.Any(a => Escapes(a.Value)) && Path(receiver) is (ILocalReferenceOperation root, var member)
                            && (member != "*" || Accumulates(root.Local.Type)):
                        changed |= Fill(root.Local, member);
                        break;
                }
            }
        }
        // Delegates the body made itself: a local only ever given a lambda written here, or a method of the adapter's own.
        var made = new HashSet<ILocalSymbol>(body.Descendants().OfType<IVariableDeclaratorOperation>().Select(d => d.Symbol)
            .Where(l => l.Type.TypeKind == TypeKind.Delegate), SymbolEqualityComparer.Default);
        foreach (var operation in body.Descendants())
        {
            var (local, value) = operation switch
            {
                IVariableDeclaratorOperation declarator => (declarator.Symbol, declarator.Initializer?.Value),
                IAssignmentOperation { Target: ILocalReferenceOperation target } assignment => (target.Local, assignment.Value),
                _ => (null, null),
            };
            if (local is not null && !(Unconverted(value) is IDelegateCreationOperation { Target: var lambda } && Own(lambda, context.OwningSymbol.ContainingType)))
            {
                made.Remove(local);
            }
        }
        foreach (var operation in body.Descendants())
        {
            switch (operation)
            {
                case IReturnOperation { ReturnedValue: { } returned } when Escapes(returned):
                    Report(returned, "returns");
                    break;
                case IAssignmentOperation assignment when Escapes(assignment.Value) && !Local(assignment.Target):
                    Report(assignment, $"keeps in {assignment.Target.Syntax}");
                    break;
                case IInvocationOperation { TargetMethod.MethodKind: MethodKind.DelegateInvoke } invoked
                    when !(Unconverted(invoked.Instance) is ILocalReferenceOperation own && made.Contains(own.Local)) && invoked.Arguments.Any(a => Escapes(a.Value)):
                    Report(invoked, $"hands to a delegate it didn't make, {invoked.Instance?.Syntax}, ");
                    break;
                case IInvocationOperation { TargetMethod.ContainingType: { Name: "Error", ContainingNamespace.Name: "Levee" } } error
                    when error.Arguments.Any(a => Escapes(a.Value)):
                    Report(error, "puts in an Error");
                    break;
                case IObjectCreationOperation creation when IsException(creation.Type) && creation.Arguments.Any(a => Escapes(a.Value)):
                    Report(creation, $"puts in an exception, {creation.Type!.Name}, ");
                    break;
            }
        }

        bool Assigned(ILocalSymbol local, IOperation value)
        {
            var changed = !tainted.Contains(local) && Carries(value) && tainted.Add(local);
            // A local given a container something was written into holds what it holds.
            if (Unconverted(value) is ILocalReferenceOperation from && filled.TryGetValue(from.Local, out var members))
            {
                foreach (var member in members)
                {
                    changed |= Fill(local, member);
                }
            }
            return changed;
        }

        bool Fill(ILocalSymbol local, string member)
        {
            if (!local.Locations.Any(l => span.Contains(l.SourceSpan)))
            {
                return false;
            }
            if (!filled.TryGetValue(local, out var members))
            {
                filled[local] = members = new HashSet<string>(StringComparer.Ordinal);
            }
            return members.Add(member);
        }

        // Whether the value, at a place it would leave the body, holds what's handed: it carries it, or it's a container it was
        // written into, whole.
        bool Escapes(IOperation? value) =>
            Carries(value) || (value is not null && Unconverted(value) is var at && at is not null
                && at.DescendantsAndSelf().OfType<ILocalReferenceOperation>().Any(l => filled.ContainsKey(l.Local) && Whole(l)));

        // Referenced as itself, not through a member it holds (cli.ExitCode reads cli's ExitCode, not cli).
        static bool Whole(IOperation reference)
        {
            var parent = reference.Parent;
            while (parent is IConversionOperation)
            {
                reference = parent;
                parent = parent.Parent;
            }
            return parent switch
            {
                IMemberReferenceOperation member => member.Instance != reference,
                IInvocationOperation invocation => invocation.Instance != reference,
                _ => true,
            };
        }

        void Report(IOperation at, string how) =>
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.HandedEscapes, at.Syntax.GetLocation(), caller, how.TrimEnd(',', ' ')));

        // A local declared in this body; anything else (a field, a property, this, a parameter, a captured local) is kept beyond it.
        bool Local(IOperation? target)
        {
            for (var at = Unconverted(target); at is not null;)
            {
                switch (at)
                {
                    case ILocalReferenceOperation local:
                        return local.Local.Locations.Any(l => span.Contains(l.SourceSpan));
                    case IPropertyReferenceOperation { Instance: { } instance, Property.IsIndexer: true }:
                        at = Unconverted(instance);
                        continue;
                    case IPropertyReferenceOperation { Instance: { } instance }:
                        at = Unconverted(instance);
                        continue;
                    case IFieldReferenceOperation { Instance: { } instance, Field.IsStatic: false } when instance is not IInstanceReferenceOperation:
                        at = Unconverted(instance);
                        continue;
                    case IArrayElementReferenceOperation element:
                        at = Unconverted(element.ArrayReference);
                        continue;
                    // A member of what an initializer makes: kept where what it makes is, which is judged as a value.
                    case IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ImplicitReceiver }:
                    case IDiscardOperation:
                        return true;
                    default:
                        return false;
                }
            }
            return false;
        }

        // Whether the value is, or is made of, what's handed. A call into the app's own code answers what it did with it (a helper
        // handed the key), but a call on a value that is (key.Trim(), credential.Of(...)), or into a library with one
        // (Result<T>.Success(key), Task.FromResult(key)), answers it on.
        bool Carries(IOperation? value)
        {
            switch (Unconverted(value))
            {
                case null:
                    return false;
                case IParameterReferenceOperation parameter:
                    return handed.Contains(parameter.Parameter, SymbolEqualityComparer.Default);
                case ILocalReferenceOperation local:
                    return tainted.Contains(local.Local) || (filled.TryGetValue(local.Local, out var whole) && whole.Contains("*"));
                case IMemberReferenceOperation or IArrayElementReferenceOperation when Path(value!) is (ILocalReferenceOperation root, var member)
                    && filled.TryGetValue(root.Local, out var members) && (members.Contains(member) || members.Contains("*")):
                    return true;
                case IPropertyReferenceOperation { Property.Name: "Connection" } property when types.IsHanded(property.Property.ContainingType):
                    return false;
                case IInvocationOperation { TargetMethod.Name: "ToString" } printed when types.IsHanded(printed.Instance?.Type):
                    return false;
                case IInvocationOperation invocation:
                    return (!invocation.TargetMethod.IsStatic && Carries(invocation.Instance))
                        || (!SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingAssembly, context.Compilation.Assembly)
                            && invocation.Arguments.Any(a => Carries(a.Value)));
                case IAnonymousFunctionOperation lambda:
                    return lambda.Body.Descendants().Any(d => d is IParameterReferenceOperation or ILocalReferenceOperation && Carries(d));
                case var other:
                    return other.ChildOperations.Any(Carries);
            }
        }
    }

    /// <summary>
    /// What a member chain is rooted in, and the member of it nearest that root (<c>cli.StartInfo.Environment["K"]</c> is cli's
    /// StartInfo); <c>*</c> for an indexer or element of the root itself.
    /// </summary>
    private static (IOperation? Root, string Member) Path(IOperation operation)
    {
        var member = "*";
        for (var at = Unconverted(operation); ;)
        {
            switch (at)
            {
                case IPropertyReferenceOperation { Instance: { } instance } property:
                    member = property.Property.IsIndexer ? "*" : property.Property.Name;
                    at = Unconverted(instance);
                    continue;
                case IFieldReferenceOperation { Instance: { } instance } field:
                    member = field.Field.Name;
                    at = Unconverted(instance);
                    continue;
                case IArrayElementReferenceOperation element:
                    member = "*";
                    at = Unconverted(element.ArrayReference);
                    continue;
                default:
                    return (at, member);
            }
        }
    }

    /// <summary>A collection or a builder, whose own methods keep what they're handed: a list, a dictionary, a StringBuilder.</summary>
    private static bool Accumulates(ITypeSymbol type) =>
        type.ToDisplayString() == "System.Text.StringBuilder" || type is IArrayTypeSymbol
        || type.AllInterfaces.Any(i => i.ToDisplayString() == "System.Collections.IEnumerable") && type.SpecialType != SpecialType.System_String;

    private static bool IsException(ITypeSymbol? type)
    {
        for (var at = type; at is not null; at = at.BaseType)
        {
            if (at.ToDisplayString() == "System.Exception")
            {
                return true;
            }
        }
        return false;
    }
}
