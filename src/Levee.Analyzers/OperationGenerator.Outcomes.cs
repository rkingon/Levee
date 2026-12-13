using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// What the catalog declares, a test asserts (LEVEE127, LEVEE128): each operation in reach sent through the dispatcher, each
/// code it declares asserted on its send's result, each status a vendor action reads its answer by answered on the vendor's
/// wire. Read from what the tests do, never from a label, and published on the test assembly for the catalog to union.
/// </summary>
public sealed partial class OperationGenerator
{
    private const string ProviderAttribute = "Levee.Http.ProviderAttribute";
    private const string ProviderActionAttribute = "Levee.Http.ProviderActionAttribute";
    private const string ProviderReplyType = "Levee.Http.ProviderReply";

    /// <summary>The project's <c>LeveeSecondaryTests</c>: a PipelineTest project beside the app's own, held to nothing but read for the catalog.</summary>
    private const string SecondaryTestsProperty = "build_property.LeveeSecondaryTests";

    /// <summary>Each status each of the assembly's vendor actions reads its answer by: (provider, action, status).</summary>
    private static List<(string Provider, string Action, int Status)> VendorMaps(Compilation compilation, List<INamedTypeSymbol> own)
    {
        var maps = new List<(string, string, int)>();
        foreach (var api in own)
        {
            if (api.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == ProviderAttribute) is not { } provider
                || provider.ConstructorArguments.FirstOrDefault().Value is not string name)
            {
                continue;
            }
            foreach (var method in api.GetMembers().OfType<IMethodSymbol>())
            {
                if (method.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == ProviderActionAttribute) is not { } action
                    || action.ConstructorArguments.FirstOrDefault().Value is not string actionName)
                {
                    continue;
                }
                var statuses = new SortedSet<int>();
                var readers = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default) { method };
                foreach (var body in Bodies(compilation, method))
                {
                    Statuses(body, statuses, compilation, readers);
                }
                maps.AddRange(statuses.Select(s => (name, actionName, s)));
            }
        }
        return maps;
    }

    /// <summary>
    /// The statuses <paramref name="body"/> compares a reply's <c>Status</c> with (a switch's arms, a pattern, <c>==</c>), its
    /// lambdas and local functions included, and those of each reader of the assembly's it hands the reply to.
    /// </summary>
    private static void Statuses(IOperation body, SortedSet<int> statuses, Compilation compilation, HashSet<IMethodSymbol> readers)
    {
        foreach (var operation in body.DescendantsAndSelf())
        {
            switch (operation)
            {
                case ISwitchExpressionOperation { Value: var value } switched when IsReplyStatus(value):
                    foreach (var arm in switched.Arms)
                    {
                        Compared(arm.Pattern, statuses);
                    }
                    break;
                case ISwitchOperation { Value: var value } switched when IsReplyStatus(value):
                    foreach (var clause in switched.Cases.SelectMany(c => c.Clauses))
                    {
                        if (clause is ISingleValueCaseClauseOperation { Value.ConstantValue: { HasValue: true, Value: int single } })
                        {
                            statuses.Add(single);
                        }
                        else if (clause is IPatternCaseClauseOperation patterned)
                        {
                            Compared(patterned.Pattern, statuses);
                        }
                    }
                    break;
                case IIsPatternOperation { Value: var value } matched when IsReplyStatus(value):
                    Compared(matched.Pattern, statuses);
                    break;
                case IBinaryOperation { OperatorKind: BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals } compared:
                    var constant = IsReplyStatus(compared.LeftOperand) ? compared.RightOperand : IsReplyStatus(compared.RightOperand) ? compared.LeftOperand : null;
                    if (constant?.ConstantValue is { HasValue: true, Value: int equal })
                    {
                        statuses.Add(equal);
                    }
                    break;
                case IPropertySubpatternOperation { Member: IPropertyReferenceOperation { Property: { Name: "Status", ContainingType: var replyType } }, Pattern: var subpattern }
                    when replyType.ToDisplayString() == ProviderReplyType:
                    Compared(subpattern, statuses);
                    break;
                case IInvocationOperation { TargetMethod: var target }:
                    Read(target, statuses, compilation, readers);
                    break;
                case IMethodReferenceOperation { Method: var target }:
                    Read(target, statuses, compilation, readers);
                    break;
            }
        }
    }

    /// <summary>A reader of the assembly's own the reply is handed to: one taking a <c>ProviderReply</c>.</summary>
    private static void Read(IMethodSymbol target, SortedSet<int> statuses, Compilation compilation, HashSet<IMethodSymbol> readers)
    {
        if (target.MethodKind != MethodKind.LocalFunction && SymbolEqualityComparer.Default.Equals(target.ContainingAssembly, compilation.Assembly)
            && target.Parameters.Any(p => p.Type.ToDisplayString() == ProviderReplyType) && readers.Add(target.OriginalDefinition))
        {
            foreach (var body in Bodies(compilation, target.OriginalDefinition))
            {
                Statuses(body, statuses, compilation, readers);
            }
        }
    }

    private static void Compared(IPatternOperation pattern, SortedSet<int> statuses)
    {
        switch (pattern)
        {
            case IConstantPatternOperation { Value.ConstantValue: { HasValue: true, Value: int status } }:
                statuses.Add(status);
                break;
            case IBinaryPatternOperation either:
                Compared(either.LeftPattern, statuses);
                Compared(either.RightPattern, statuses);
                break;
            case INegatedPatternOperation negated:
                Compared(negated.Pattern, statuses);
                break;
        }
    }

    private static bool IsReplyStatus(IOperation value) =>
        Unwrapped(value) is IPropertyReferenceOperation { Property: { Name: "Status", ContainingType: var type } } && type.ToDisplayString() == ProviderReplyType;

    /// <summary>The operation trees of <paramref name="method"/>'s bodies, where this compilation declares it.</summary>
    private static IEnumerable<IOperation> Bodies(Compilation compilation, IMethodSymbol method)
    {
        foreach (var reference in method.DeclaringSyntaxReferences)
        {
            var syntax = reference.GetSyntax();
            if (compilation.ContainsSyntaxTree(syntax.SyntaxTree) && compilation.GetSemanticModel(syntax.SyntaxTree).GetOperation(syntax) is { } body)
            {
                yield return body;
            }
        }
    }

    /// <summary>
    /// A test project's assertions, published for the catalog, whichever project it is; and, where it's <paramref name="held"/>
    /// (the app's PipelineTest project, not a secondary one), each outcome in reach no test asserts (LEVEE127): whether it
    /// references Levee.Testing or not, so leaving the package out isn't a way out of it. An <c>Outcomes.Failed</c> that
    /// counts for nothing is reported wherever it is (LEVEE128).
    /// </summary>
    private static void Outcomes(SourceProductionContext context, Compilation compilation, bool held, StringBuilder source)
    {
        var referenced = compilation.SourceModule.ReferencedAssemblySymbols.Where(a => Roles.Of(a) is var theirs && theirs != Role.None && !Roles.IsTest(theirs)).ToList();
        // Only what the project references as handled counts, by its symbol: a test's own operation, or another app's, of the
        // same name is none of this one's.
        var declared = referenced.SelectMany(a => a.GetAttributes())
            .Where(a => a.AttributeClass?.ToDisplayString() == Known.HandlesAttribute)
            .Select(a => a.ConstructorArguments.FirstOrDefault().Value as INamedTypeSymbol)
            .OfType<INamedTypeSymbol>()
            .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default)
            .Select(t => Operation(t, context: null, compilation: null))
            .OfType<OperationModel>()
            .OrderBy(o => o.Name, StringComparer.Ordinal)
            .ThenBy(o => o.Type.ToDisplayString(), StringComparer.Ordinal)
            .ToList();
        var asserted = Asserted(context, compilation, new HashSet<ITypeSymbol>(declared.Select(o => o.Type), SymbolEqualityComparer.Default));
        foreach (var op in declared.Where(o => asserted.Sent.Contains(o.Type)))
        {
            source.AppendLine($"[assembly: global::Levee.LeveeSent({Literal(op.Name)}, {Literal(op.Type.ToDisplayString())})]");
        }
        foreach (var op in declared)
        {
            foreach (var code in asserted.Codes.Where(c => SymbolEqualityComparer.Default.Equals(c.Operation, op.Type)).Select(c => c.Code).Distinct(StringComparer.Ordinal)
                .OrderBy(c => c, StringComparer.Ordinal))
            {
                source.AppendLine($"[assembly: global::Levee.LeveeAsserted({Literal(op.Name)}, {Literal(op.Type.ToDisplayString())}, {Literal(code)})]");
            }
        }
        foreach (var (provider, status) in asserted.Answered.OrderBy(a => a.Provider, StringComparer.Ordinal).ThenBy(a => a.Status))
        {
            source.AppendLine($"[assembly: global::Levee.LeveeAnswered({Literal(provider)}, {status})]");
        }
        if (!held)
        {
            return;
        }
        foreach (var op in declared)
        {
            if (!asserted.Sent.Contains(op.Type))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.OutcomeUnsent, Location.None, op.Name, op.Type.Name, op.Streams ? "SubscribeAsync" : "SendAsync"));
            }
            foreach (var code in op.Errors.Distinct(StringComparer.Ordinal).Where(c => !asserted.Codes.Contains((op.Type, c))))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.OutcomeUnasserted, Location.None, op.Name, code, op.Type.Name));
            }
        }
        // An adapter built before its generator published LeveeMaps says nothing of its statuses, which isn't none: held to none.
        var maps = referenced.Where(a => Published(a) >= MapsMetadata).SelectMany(a => a.GetAttributes())
            .Where(a => a.AttributeClass?.ToDisplayString() == "Levee.LeveeMapsAttribute" && a.ConstructorArguments.Length == 3)
            .Select(a => (Provider: a.ConstructorArguments[0].Value as string ?? "", Action: a.ConstructorArguments[1].Value as string ?? "",
                Status: a.ConstructorArguments[2].Value is int s ? s : 0));
        foreach (var status in maps.GroupBy(m => (m.Provider, m.Status)).OrderBy(g => g.Key.Provider, StringComparer.Ordinal).ThenBy(g => g.Key.Status))
        {
            if (!asserted.Answered.Contains(status.Key))
            {
                var actions = string.Join(" and ", status.Select(m => m.Action).Distinct(StringComparer.Ordinal).OrderBy(a => a, StringComparer.Ordinal));
                var named = Enum.IsDefined(typeof(System.Net.HttpStatusCode), status.Key.Status) ? ((System.Net.HttpStatusCode)status.Key.Status).ToString() : null;
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.OutcomeUnanswered, Location.None, status.Key.Provider, actions,
                    named is null ? $"{status.Key.Status}" : $"{named} ({status.Key.Status})", named is null ? $"(HttpStatusCode){status.Key.Status}" : $"HttpStatusCode.{named}"));
            }
        }
    }

    /// <summary>What the tests assert, each operation by its symbol.</summary>
    private sealed record Assertions(HashSet<ITypeSymbol> Sent, HashSet<(ITypeSymbol Operation, string Code)> Codes, HashSet<(string Provider, int Status)> Answered);

    /// <summary>
    /// What the project's tests send, assert and answer: only what a test method runs (its body, the project's own methods it
    /// calls at any depth, a local function it calls, a lambda it hands a call), so a helper or a delegate a deleted test left
    /// behind counts for nothing. Where a wire is kept is read from anywhere (a fixture keeps it), and an
    /// <c>Outcomes.Failed</c> that can't count is reported wherever it is.
    /// </summary>
    private static Assertions Asserted(SourceProductionContext context, Compilation compilation, HashSet<ITypeSymbol> held)
    {
        var result = new Assertions(new(SymbolEqualityComparer.Default), new(new OperationCodeComparer()), []);
        var wires = new Dictionary<ISymbol, HashSet<string>>(SymbolEqualityComparer.Default);
        void Keep(ISymbol symbol, string provider) => (wires.TryGetValue(symbol, out var providers) ? providers : wires[symbol] = new(StringComparer.Ordinal)).Add(provider);
        var tests = new List<IMethodSymbol>();
        foreach (var tree in compilation.SyntaxTrees.Where(t => !Known.IsLeveeGenerated(t)))
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var node in tree.GetRoot().DescendantNodes())
            {
                if (node is MethodDeclarationSyntax method && model.GetDeclaredSymbol(method) is IMethodSymbol declared && IsTest(declared))
                {
                    tests.Add(declared);
                    continue;
                }
                if (node is not (AssignmentExpressionSyntax or VariableDeclaratorSyntax or EqualsValueClauseSyntax or ArgumentSyntax or InvocationExpressionSyntax)
                    || model.GetOperation(node) is not { } operation)
                {
                    continue;
                }
                switch (operation)
                {
                    // Any write the build can't read as a wire's making leaves where it's kept unknown, so it credits nothing.
                    case IDeconstructionAssignmentOperation deconstructed:
                        foreach (var target in deconstructed.Target.DescendantsAndSelf().Select(Stored).OfType<ISymbol>())
                        {
                            Keep(target, "");
                        }
                        break;
                    case IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out, Value: var passed } when IsWire(passed.Type) && Stored(Unwrapped(passed)!) is { } target:
                        Keep(target, "");
                        break;
                    case IInvocationOperation invocation when invocation.TargetMethod is { Name: "Failed", ContainingType: var outcomes } && outcomes.ToDisplayString() == "Levee.Testing.Outcomes":
                        Failed(context, invocation, model);
                        break;
                    default:
                        // A field's null! before its setup assigns it is no other wire.
                        if (Kept(operation) is var (keeper, value) && IsWire(keeper.Type) && Unwrapped(value) is not ILiteralOperation and not IDefaultValueOperation)
                        {
                            Keep(keeper.Symbol, Unwrapped(value) is IInvocationOperation made && WireProvider(made) is { } named ? named : "");
                        }
                        break;
                }
            }
        }
        var reached = new HashSet<IMethodSymbol>(tests, SymbolEqualityComparer.Default);
        var pending = new Queue<IMethodSymbol>(tests);
        while (pending.Count > 0)
        {
            foreach (var body in Bodies(compilation, pending.Dequeue()))
            {
                foreach (var operation in Run(body))
                {
                    IMethodSymbol? called = operation switch
                    {
                        IInvocationOperation invocation => invocation.TargetMethod,
                        IMethodReferenceOperation reference => reference.Method,
                        IPropertyReferenceOperation { Property.GetMethod: { } getter } => getter,
                        _ => null,
                    };
                    if (called is not null && !called.DeclaringSyntaxReferences.IsEmpty && reached.Add(called.OriginalDefinition))
                    {
                        pending.Enqueue(called.OriginalDefinition);
                    }
                    if (operation is IInvocationOperation run)
                    {
                        Credit(run, body.SemanticModel!, wires, held, result);
                    }
                }
            }
        }
        return result;
    }

    /// <summary>
    /// What running <paramref name="body"/> runs: every operation in it but a local function's body (run when it's called,
    /// as a method is) and a lambda's that isn't handed straight to a call (kept in a variable, it may never run).
    /// </summary>
    private static IEnumerable<IOperation> Run(IOperation body)
    {
        var pending = new Stack<IOperation>([body]);
        while (pending.Count > 0)
        {
            var at = pending.Pop();
            yield return at;
            foreach (var child in at.ChildOperations)
            {
                if (child is ILocalFunctionOperation && child != body || child is IAnonymousFunctionOperation lambda && !Handed(lambda))
                {
                    continue;
                }
                pending.Push(child);
            }
        }
    }

    private static bool Handed(IAnonymousFunctionOperation lambda)
    {
        var at = lambda.Parent;
        while (at is IDelegateCreationOperation or IConversionOperation)
        {
            at = at.Parent;
        }
        return at is IArgumentOperation;
    }

    private static bool IsWire(ITypeSymbol? type) =>
        type is INamedTypeSymbol { Name: "VendorWire", ContainingNamespace: var wireNamespace } && wireNamespace.ToDisplayString() == "Levee.Testing";

    private sealed class OperationCodeComparer : IEqualityComparer<(ITypeSymbol Operation, string Code)>
    {
        public bool Equals((ITypeSymbol Operation, string Code) x, (ITypeSymbol Operation, string Code) y) =>
            SymbolEqualityComparer.Default.Equals(x.Operation, y.Operation) && string.Equals(x.Code, y.Code, StringComparison.Ordinal);

        public int GetHashCode((ITypeSymbol Operation, string Code) obj) => SymbolEqualityComparer.Default.GetHashCode(obj.Operation) ^ StringComparer.Ordinal.GetHashCode(obj.Code);
    }

    private static readonly HashSet<string> TestMarks =
    [
        "Xunit.FactAttribute", "Xunit.TheoryAttribute",
        "NUnit.Framework.TestAttribute", "NUnit.Framework.TestCaseAttribute", "NUnit.Framework.TestCaseSourceAttribute", "NUnit.Framework.TheoryAttribute",
        "Microsoft.VisualStudio.TestTools.UnitTesting.TestMethodAttribute", "Microsoft.VisualStudio.TestTools.UnitTesting.DataTestMethodAttribute",
        "TUnit.Core.TestAttribute",
    ];

    /// <summary>A test method its runner runs: marked by xUnit, NUnit, MSTest or TUnit (or a mark deriving from theirs), and not skipped where it's written.</summary>
    private static bool IsTest(IMethodSymbol method)
    {
        var attributes = method.GetAttributes();
        var marked = attributes.FirstOrDefault(a =>
        {
            for (var type = a.AttributeClass; type is not null; type = type.BaseType)
            {
                if (TestMarks.Contains(type.ToDisplayString()))
                {
                    return true;
                }
            }
            return false;
        });
        return marked is not null
            && !marked.NamedArguments.Any(n => n.Key == "Skip" && n.Value.Value is string)
            && !attributes.Any(a => a.AttributeClass?.ToDisplayString() is "NUnit.Framework.IgnoreAttribute" or "Microsoft.VisualStudio.TestTools.UnitTesting.IgnoreAttribute");
    }

    /// <summary>What one call a test runs counts for: a send, a code asserted on a send's result, a status answered on a wire.</summary>
    private static void Credit(IInvocationOperation invocation, SemanticModel model, Dictionary<ISymbol, HashSet<string>> wires, HashSet<ITypeSymbol> held,
        Assertions result)
    {
        var method = invocation.TargetMethod;
        var type = method.ContainingType?.ToDisplayString();
        if (type == "Levee.Dispatcher" && method.Name is "SendAsync" or "SubscribeAsync" && Sent(invocation) is { } sent && held.Contains(sent.Type))
        {
            result.Sent.Add(sent.Type);
        }
        else if (type == "Levee.Testing.Outcomes" && method.Name == "Failed"
            && invocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "code")?.Value.ConstantValue is { HasValue: true, Value: string code }
            && invocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "result")?.Value is { } value && Traced(value, model) is { } traced
            && held.Contains(traced.Type))
        {
            result.Codes.Add((traced.Type, code));
        }
        // An answer queued by its status, whatever the method's name: a wire's next way of answering is credited as it's added.
        else if (type == "Levee.Testing.VendorWire"
            && invocation.Arguments.FirstOrDefault(a => a.Parameter is { Name: "status", Type: var statusType } && statusType.ToDisplayString() == "System.Net.HttpStatusCode")?.Value
                .ConstantValue is { HasValue: true, Value: int status }
            && Wire(invocation.Instance, wires) is { } provider)
        {
            result.Answered.Add((provider, status));
        }
    }

    /// <summary>An <c>Outcomes.Failed</c> that can't count: its code not a constant, or its result no send's (LEVEE128).</summary>
    private static void Failed(SourceProductionContext context, IInvocationOperation invocation, SemanticModel model)
    {
        var code = invocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "code")?.Value.ConstantValue;
        var value = invocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "result")?.Value;
        if (code is not { HasValue: true, Value: string constant })
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.OutcomeCodeNotConstant, invocation.Syntax.GetLocation()));
        }
        else if (value is null || Traced(value, model) is null)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.OutcomeUntraced, invocation.Syntax.GetLocation(), constant,
                Unwrapped(value)?.Syntax.ToString() ?? "its result", Answering(Unwrapped(value)?.Type)));
        }
    }

    /// <summary>
    /// The call whose result is asserted, as its type says: a subscription's opening (<c>Result</c> of a stream), a send's
    /// (any other), or, where its type is still a parameter, each with when it applies.
    /// </summary>
    private static string Answering(ITypeSymbol? result)
    {
        const string Send = "SendAsync(new <YourOperation>(<YourArguments>), <YourPrincipal>, <yourCancellationToken>)";
        const string Subscribe = "SubscribeAsync(new <YourSubscription>(<YourArguments>), <YourPrincipal>, <yourCancellationToken>)";
        return result is INamedTypeSymbol { Name: "Result", TypeArguments.Length: 1 } named ? named.TypeArguments[0] switch
        {
            INamedTypeSymbol { Name: "IAsyncEnumerable", Arity: 1 } => Subscribe,
            ITypeParameterSymbol => $"{Send} for an operation, or <yourDispatcher>.{Subscribe} for a subscription",
            _ => Send,
        } : Send;
    }

    /// <summary>The provider <c>AddLeveeVendorWire("name")</c> fakes, when that's what <paramref name="invocation"/> is.</summary>
    private static string? WireProvider(IInvocationOperation invocation) =>
        invocation.TargetMethod is { Name: "AddLeveeVendorWire", ContainingType: var type } && type.ToDisplayString() == "Levee.Testing.VendorWireServiceCollectionExtensions"
            && invocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "provider")?.Value.ConstantValue is { HasValue: true, Value: string provider }
            ? provider
            : null;

    /// <summary>A write: where it keeps a value (a field, property or local, and its type), and the value; null for anything else.</summary>
    private static ((ISymbol Symbol, ITypeSymbol? Type) Keeper, IOperation Value)? Kept(IOperation? write) => write switch
    {
        ISimpleAssignmentOperation assignment when Stored(assignment.Target) is { } target => ((target, assignment.Target.Type), assignment.Value),
        IVariableDeclaratorOperation { Initializer.Value: { } value } declarator => ((declarator.Symbol, declarator.Symbol.Type), value),
        IPropertyInitializerOperation { InitializedProperties.Length: 1 } property => ((property.InitializedProperties[0].OriginalDefinition, property.InitializedProperties[0].Type), property.Value),
        IFieldInitializerOperation { InitializedFields.Length: 1 } field => ((field.InitializedFields[0].OriginalDefinition, field.InitializedFields[0].Type), field.Value),
        _ => null,
    };

    private static ISymbol? Stored(IOperation target) => target switch
    {
        ILocalReferenceOperation local => local.Local,
        IFieldReferenceOperation field => field.Field.OriginalDefinition,
        IPropertyReferenceOperation property => property.Property.OriginalDefinition,
        _ => null,
    };

    /// <summary>
    /// The provider whose wire <paramref name="receiver"/> is, through each answer chained on it to where it's kept or made;
    /// null when that's nowhere the build sees, or somewhere more than one provider's wire is kept.
    /// </summary>
    private static string? Wire(IOperation? receiver, Dictionary<ISymbol, HashSet<string>> wires)
    {
        var at = Unwrapped(receiver);
        while (at is IInvocationOperation chained && chained.TargetMethod.ContainingType?.ToDisplayString() == "Levee.Testing.VendorWire")
        {
            at = Unwrapped(chained.Instance);
        }
        if (at is IInvocationOperation made && WireProvider(made) is { } provider)
        {
            return provider;
        }
        return at is not null && Stored(at) is { } held && wires.TryGetValue(held, out var providers) && providers.Count == 1 && providers.First() is { Length: > 0 } only ? only : null;
    }

    private static IOperation? Unwrapped(IOperation? value)
    {
        while (value is IConversionOperation or IParenthesizedOperation or IAwaitOperation)
        {
            value = value switch
            {
                IConversionOperation c => c.Operand,
                IParenthesizedOperation p => p.Operand,
                IAwaitOperation a => a.Operation,
                _ => value,
            };
        }
        return value;
    }

    /// <summary>The operation a dispatcher's send sends, by the type it's written as.</summary>
    private static OperationModel? Sent(IInvocationOperation send) =>
        send.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0)?.Value is { } argument
            && Unwrapped(argument)?.Type is INamedTypeSymbol type && Known.IsOperation(type)
            ? Operation(type, context: null, compilation: null)
            : null;

    /// <summary>
    /// The operation whose send or subscription answered <paramref name="value"/>: the call itself, awaited, or the local its declaration
    /// initialized with one and nothing assigns again. Anything else (a parameter, a field, a helper's return) is no send the build can see.
    /// </summary>
    private static OperationModel? Traced(IOperation value, SemanticModel model)
    {
        var at = Unwrapped(value);
        if (at is ILocalReferenceOperation local)
        {
            var declarator = local.Local.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).OfType<VariableDeclaratorSyntax>().FirstOrDefault();
            if (declarator?.Initializer?.Value is not { } initializer || declarator.SyntaxTree != model.SyntaxTree || Reassigned(local.Local, declarator, model))
            {
                return null;
            }
            at = Unwrapped(model.GetOperation(initializer));
        }
        return at is IInvocationOperation send && send.TargetMethod.ContainingType?.ToDisplayString() == "Levee.Dispatcher" && send.TargetMethod.Name is "SendAsync" or "SubscribeAsync"
            ? Sent(send)
            : null;
    }

    /// <summary>
    /// Whether anything in the local's method writes it after its declaration: an assignment (parenthesized or not), a
    /// deconstruction, an increment, or a ref or out argument. A method the build can't read is taken as writing it.
    /// </summary>
    private static bool Reassigned(ILocalSymbol local, VariableDeclaratorSyntax declarator, SemanticModel model)
    {
        var scope = declarator.Ancestors().FirstOrDefault(a => a is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax
            or AccessorDeclarationSyntax);
        if (scope is null || model.GetOperation(scope) is not { } body)
        {
            return true;
        }
        bool Is(IOperation? target) => Unwrapped(target) is ILocalReferenceOperation reference && SymbolEqualityComparer.Default.Equals(reference.Local, local);
        return body.DescendantsAndSelf().Any(o => o switch
        {
            IDeconstructionAssignmentOperation deconstruction => deconstruction.Target.DescendantsAndSelf().Any(Is),
            IAssignmentOperation assignment => Is(assignment.Target),
            IIncrementOrDecrementOperation step => Is(step.Target),
            IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out } argument => Is(argument.Value),
            _ => false,
        });
    }
}
