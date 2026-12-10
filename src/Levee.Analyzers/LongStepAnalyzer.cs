using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE142: a port marked to run long (<c>[Port(RunsLong = true)]</c>) is called only from a process's long step
/// (<c>ProcessContext.LongStepAsync</c>), which resolves its adapter for the step alone, and with the step's token. Its value
/// travels only as a parameter, by value, as itself: the step's lambda's, or a helper's it's handed to, never as an interface it
/// extends, <c>object</c> or a type parameter. Nothing holds it, or anything made of it, or its adapter (a member, a local, a
/// pattern's local, a lambda's or local function's capture, what a method answers, a locator's resolution); its members are never
/// made a delegate, nor is its adapter made by hand; its instance members are only methods and indexers, each takes a token, and is
/// passed the one it was handed, as is a helper it's handed to, and each method answers a task; its task is awaited where it's
/// called or returned as a function's own completion, and a helper it's handed to is neither async void nor an iterator. LEVEE143: a long step calls such a port, named, one adapter of its own (no set, no
/// repository, no singleton, nothing else served, nothing registered by hand), directly, from a process no other project
/// derives from, so the catalog finds it. LEVEE144: a long step's result declares no secret, sealed or not.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class LongStepAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Descriptors.LongPortHeld, Descriptors.LongPortCalled, Descriptors.LongPortConverted, Descriptors.LongPortUntimed,
            Descriptors.LongPortUncancelled, Descriptors.LongStepUnmarked, Descriptors.LongStepRepository, Descriptors.LongRepositoryMarked,
            Descriptors.LongPortMany, Descriptors.LongAdapterShared, Descriptors.LongAdapterSingleton, Descriptors.LongAdapterRegistered,
            Descriptors.LongStepConverted, Descriptors.LongStepOutsideProcess, Descriptors.LongStepSecret, Descriptors.LongPortWidened,
            Descriptors.LongPortUnawaited, Descriptors.LongPortUnwaitable, Descriptors.LongStepOpen, Descriptors.LongPortIndexerUntimed,
            Descriptors.LongPortNotMethod, Descriptors.LongPortNotTask);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var role = Roles.Of(start.Options);
            if (role == Role.None || Roles.IsTest(role) || !Roles.UsesLevee(start.Compilation)
                || start.Compilation.GetTypeByMetadataName(Known.PortAttribute)?.GetMembers("RunsLong").IsEmpty != false)
            {
                return;
            }
            start.RegisterSymbolAction(OnType, SymbolKind.NamedType);
            start.RegisterSymbolAction(OnMethod, SymbolKind.Method);
            start.RegisterOperationAction(c => Evaluated(c, OnInvocation), OperationKind.Invocation);
            start.RegisterOperationAction(c => Evaluated(c, OnPropertyReference), OperationKind.PropertyReference);
            start.RegisterOperationAction(c => Evaluated(c, OnCreation), OperationKind.ObjectCreation);
            start.RegisterOperationAction(c => Evaluated(c, OnMethodReference), OperationKind.MethodReference);
            start.RegisterOperationAction(c => Evaluated(c, OnLocal), OperationKind.VariableDeclarator);
            start.RegisterOperationAction(c => Evaluated(c, OnLocalMethod), OperationKind.AnonymousFunction, OperationKind.LocalFunction);
            start.RegisterOperationAction(c => Evaluated(c, OnCapture), OperationKind.ParameterReference);
            start.RegisterOperationAction(c => Evaluated(c, OnConversion), OperationKind.Conversion);
            start.RegisterOperationAction(c => Evaluated(c, OnArgument), OperationKind.Argument);
            start.RegisterOperationAction(c => Evaluated(c, OnPattern), OperationKind.DeclarationPattern, OperationKind.RecursivePattern);
        });
    }

    /// <summary>An operation's check, unless it's generated or in a <c>nameof</c>, which runs nothing it names.</summary>
    private static void Evaluated(OperationAnalysisContext context, Action<OperationAnalysisContext> check) =>
        Known.Unless(context, () =>
        {
            for (var at = context.Operation.Parent; at is not null; at = at.Parent)
            {
                if (at is INameOfOperation)
                {
                    return;
                }
            }
            check(context);
        });

    /// <summary>A port marked to run long.</summary>
    internal static bool RunsLong(ITypeSymbol? type) =>
        type is INamedTypeSymbol { TypeKind: TypeKind.Interface } named
        && named.OriginalDefinition.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == Known.PortAttribute)?
            .NamedArguments.FirstOrDefault(a => a.Key == "RunsLong").Value.Value is true;

    /// <summary>
    /// Held and called as a marked port is: one marked, or a held socket's base (<c>IInboundSocket</c>), whose app port is marked,
    /// so the base reaches nothing the port itself can't. Never a long step's target, which is the marked port.
    /// </summary>
    private static bool HeldLong(ITypeSymbol? type) =>
        RunsLong(type) || type is INamedTypeSymbol { TypeKind: TypeKind.Interface, Name: "IInboundSocket", ContainingNamespace: { Name: "Levee", ContainingNamespace.IsGlobalNamespace: true } };

    /// <summary>The port marked to run long an interface is, or extends, whose members are its members; null for any other.</summary>
    private static INamedTypeSymbol? Served(INamedTypeSymbol type) =>
        HeldLong(type) ? type : type.AllInterfaces.FirstOrDefault(RunsLong) ?? type.AllInterfaces.FirstOrDefault(HeldLong);

    /// <summary>The port marked to run long that <paramref name="type"/> is, implements, or is made of (a list, a factory, a set's adapters), or null.</summary>
    private static INamedTypeSymbol? LongPortIn(ITypeSymbol type, int depth = 0)
    {
        if (depth > 8)
        {
            return null;
        }
        if (HeldLong(type))
        {
            return (INamedTypeSymbol)type;
        }
        if ((type.AllInterfaces.FirstOrDefault(RunsLong) ?? type.AllInterfaces.FirstOrDefault(HeldLong)) is { } implemented)
        {
            return implemented;
        }
        return type switch
        {
            // A type parameter is whatever its constraints let it be.
            ITypeParameterSymbol parameter => parameter.ConstraintTypes.Select(c => LongPortIn(c, depth + 1)).FirstOrDefault(p => p is not null),
            IArrayTypeSymbol array => LongPortIn(array.ElementType, depth + 1),
            INamedTypeSymbol named => named.TypeArguments.Select(a => LongPortIn(a, depth + 1)).FirstOrDefault(p => p is not null),
            _ => null,
        };
    }

    /// <summary>Whether <paramref name="parameter"/> may be handed the port: the port itself, by value, as a long step hands it.</summary>
    private static bool Handed(IParameterSymbol parameter) =>
        parameter.RefKind == RefKind.None && parameter.Type is INamedTypeSymbol { TypeKind: TypeKind.Interface } named && Served(named) is not null;

    /// <summary><c>Task</c>, <c>Task&lt;T&gt;</c>, <c>ValueTask</c> or <c>ValueTask&lt;T&gt;</c>.</summary>
    private static bool IsTask(ITypeSymbol type) =>
        type is INamedTypeSymbol { Name: "Task" or "ValueTask", Arity: <= 1, ContainingNamespace: { Name: "Tasks", ContainingNamespace: { Name: "Threading", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } } };

    private static bool Timed(ImmutableArray<IParameterSymbol> parameters) =>
        parameters.Any(p => p.Type.ToDisplayString() == "System.Threading.CancellationToken");

    private static bool InSource(ISymbol symbol, out Location location)
    {
        location = symbol.Locations.FirstOrDefault() ?? Location.None;
        return location.IsInSource && !Known.IsLeveeGenerated(location.SourceTree);
    }

    private static string NameOf(ISymbol containing) => containing.ContainingType?.Name ?? containing.Name;

    private static void OnType(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (!InSource(type, out var at))
        {
            return;
        }
        if (RunsLong(type))
        {
            if (Known.IsMany(type))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongPortMany, at, type.Name));
            }
            if (type.AllInterfaces.Any(i => Known.Is(i, "IRepository", 1)))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongRepositoryMarked, at, type.Name));
            }
            // Its whole surface, what it inherits too, is called through it, so it's only what can take the step's token: methods
            // and indexers. A property's or an event's accessors can't, and run the adapter all the same.
            foreach (var member in type.AllInterfaces.Prepend(type).SelectMany(i => i.GetMembers()).Where(m => !m.IsStatic))
            {
                var where = InSource(member, out var declared) ? declared : at;
                var diagnostic = member switch
                {
                    IEventSymbol => Diagnostic.Create(Descriptors.LongPortNotMethod, where, type.Name, member.Name, "an event"),
                    IPropertySymbol { IsIndexer: false } => Diagnostic.Create(Descriptors.LongPortNotMethod, where, type.Name, member.Name, "a property"),
                    IPropertySymbol indexer when !Timed(indexer.Parameters) => Diagnostic.Create(Descriptors.LongPortIndexerUntimed, where, type.Name),
                    IMethodSymbol { MethodKind: MethodKind.Ordinary } method when !Timed(method.Parameters) => Diagnostic.Create(Descriptors.LongPortUntimed, where, type.Name, member.Name),
                    _ => null,
                };
                if (diagnostic is not null)
                {
                    context.ReportDiagnostic(diagnostic);
                }
                // A method answering what isn't a task has an implementation the step can't wait for: async void, or work it starts and leaves.
                if (member is IMethodSymbol { MethodKind: MethodKind.Ordinary } answering && !IsTask(answering.ReturnType))
                {
                    context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongPortNotTask, where, type.Name, member.Name,
                        answering.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
                }
            }
        }
        // The port it serves is the most derived it implements; any other way in, a second long port's included, is another port.
        if (type.TypeKind is TypeKind.Class or TypeKind.Struct
            && type.AllInterfaces.Where(i => Served(i) is not null).FirstOrDefault(i => !type.AllInterfaces.Any(o => !SymbolEqualityComparer.Default.Equals(o, i) && o.AllInterfaces.Contains(i, SymbolEqualityComparer.Default))) is { } served)
        {
            if (type.AllInterfaces.FirstOrDefault(i => !SymbolEqualityComparer.Default.Equals(i, served) && !served.AllInterfaces.Contains(i, SymbolEqualityComparer.Default)
                && (Known.IsPort(i) || i.AllInterfaces.Any(Known.IsPort))) is { } other)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongAdapterShared, at, type.Name, served.Name, other.Name));
            }
            if (Known.AdapterLifetime(type) == 1)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongAdapterSingleton, at, type.Name, served.Name));
            }
        }
        var held = type.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsImplicitlyDeclared).Select(f => ((ISymbol)f, f.Type, "a field"))
            .Concat(type.GetMembers().OfType<IPropertySymbol>().Select(p => ((ISymbol)p, p.Type, "a property")))
            .Concat(type.GetMembers().OfType<IEventSymbol>().Select(e => ((ISymbol)e, e.Type, "an event")));
        foreach (var (symbol, heldType, how) in held)
        {
            if (LongPortIn(heldType) is { } port && InSource(symbol, out var location))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongPortHeld, location, type.Name, port.Name, $"{how}, {symbol.Name}"));
                return;
            }
        }
    }

    /// <summary>What a method takes and answers: a constructor takes none of it; any other method takes the port itself, by value.</summary>
    private static void OnMethod(SymbolAnalysisContext context)
    {
        var method = (IMethodSymbol)context.Symbol;
        if (method.IsImplicitlyDeclared || method.ContainingType is not { } owner || !InSource(method, out var at)
            || method.MethodKind is MethodKind.PropertyGet or MethodKind.PropertySet or MethodKind.EventAdd or MethodKind.EventRemove
            || (owner.TypeKind == TypeKind.Interface && Served(owner) is not null))
        {
            return;
        }
        Judge(context.ReportDiagnostic, method, owner.Name, at);
    }

    private static void OnLocalMethod(OperationAnalysisContext context)
    {
        var method = context.Operation switch
        {
            IAnonymousFunctionOperation lambda => lambda.Symbol,
            ILocalFunctionOperation local => local.Symbol,
            _ => null,
        };
        // The long step's own lambda is handed the port; any other is judged as a method is.
        if (method is null || (context.Operation is IAnonymousFunctionOperation && LongStepLambda(context.Operation)))
        {
            return;
        }
        Judge(context.ReportDiagnostic, method, NameOf(context.ContainingSymbol), context.Operation.Syntax.GetLocation());
    }

    private static void Judge(Action<Diagnostic> report, IMethodSymbol method, string owner, Location at)
    {
        // The step waits for what its helper answers: an async void helper answers nothing, an iterator runs only as it's enumerated.
        var unwaitable = method switch
        {
            { IsAsync: true, ReturnsVoid: true } => "is async void",
            { IsIterator: true } => "is an iterator, run only as it's enumerated",
            _ => null,
        };
        if (unwaitable is not null && method.MethodKind is MethodKind.Ordinary or MethodKind.LocalFunction
            && method.Parameters.Select(p => LongPortIn(p.Type)).FirstOrDefault(p => p is not null) is { } waitedFor)
        {
            report(Diagnostic.Create(Descriptors.LongPortUnwaitable, at, method.Name, waitedFor.Name, unwaitable));
            return;
        }
        if (!method.ReturnsVoid && LongPortIn(method.ReturnType) is { } answered)
        {
            report(Diagnostic.Create(Descriptors.LongPortHeld, at, owner, answered.Name, $"what {method.Name} answers"));
            return;
        }
        foreach (var parameter in method.Parameters)
        {
            if (LongPortIn(parameter.Type) is { } port && (method.MethodKind is MethodKind.Constructor or MethodKind.StaticConstructor || !Handed(parameter)))
            {
                report(Diagnostic.Create(Descriptors.LongPortHeld, parameter.Locations.FirstOrDefault() is { IsInSource: true } location ? location : at, owner, port.Name,
                    method.MethodKind == MethodKind.Constructor ? $"a constructor's parameter, {parameter.Name}" : $"{method.Name}'s parameter {parameter.Name}"));
                return;
            }
        }
    }

    private static void OnLocal(OperationAnalysisContext context)
    {
        var declarator = (IVariableDeclaratorOperation)context.Operation;
        if (LongPortIn(declarator.Symbol.Type) is { } port)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongPortHeld, declarator.Syntax.GetLocation(), NameOf(context.ContainingSymbol), port.Name,
                $"a local, {declarator.Symbol.Name}"));
        }
    }

    /// <summary>
    /// The port captured by a lambda or a local function, which may run after the step that handed it the port has ended and
    /// its adapter gone: only the function whose parameter it is uses it.
    /// </summary>
    private static void OnCapture(OperationAnalysisContext context)
    {
        var reference = (IParameterReferenceOperation)context.Operation;
        if (LongPortIn(reference.Parameter.Type) is not { } port || Capturer(reference) is not { } capturer
            || SymbolEqualityComparer.Default.Equals(capturer, reference.Parameter.ContainingSymbol))
        {
            return;
        }
        context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongPortHeld, reference.Syntax.GetLocation(), NameOf(context.ContainingSymbol), port.Name,
            capturer.MethodKind == MethodKind.LocalFunction ? $"{capturer.Name}'s capture, {reference.Parameter.Name}" : $"a lambda's capture, {reference.Parameter.Name}"));
    }

    /// <summary>The lambda or local function <paramref name="operation"/> is directly in, or null in a method's own body.</summary>
    private static IMethodSymbol? Capturer(IOperation operation)
    {
        for (var at = operation.Parent; at is not null; at = at.Parent)
        {
            switch (at)
            {
                case IAnonymousFunctionOperation lambda:
                    return lambda.Symbol;
                case ILocalFunctionOperation local:
                    return local.Symbol;
            }
        }
        return null;
    }

    private static bool IsLongStep(IMethodSymbol method) =>
        method is { Name: "LongStepAsync" } && method.ContainingType?.ToDisplayString() == "Levee.ProcessContext";

    private static void OnInvocation(OperationAnalysisContext context)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var method = invocation.TargetMethod;
        var caller = NameOf(context.ContainingSymbol);
        if (IsLongStep(method) && method.TypeArguments.Length == 2)
        {
            OnLongStep(context, invocation, caller);
            return;
        }
        var di = method.ContainingType?.ContainingNamespace?.ToDisplayString() is "Microsoft.Extensions.DependencyInjection" or "Microsoft.Extensions.DependencyInjection.Extensions";
        var typed = method.TypeArguments.Concat(invocation.Arguments.Select(a => (a.Value as ITypeOfOperation)?.TypeOperand).OfType<ITypeSymbol>());
        // Any registration (Add, TryAdd, Replace, a descriptor's factory): only the generated composition registers its adapter.
        if (di && !CodeRules.LocatorMembers.Contains(method.Name) && typed.FirstOrDefault(t => LongPortIn(t) is not null) is { } registered)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongAdapterRegistered, invocation.Syntax.GetLocation(), caller, registered.Name, LongPortIn(registered)!.Name));
            return;
        }
        // Resolving it is holding it, wherever the app composes too.
        if (CodeRules.LocatorMembers.Contains(method.Name) && (di || method.ContainingType?.ToDisplayString() is "System.IServiceProvider" or "System.Activator")
            && typed.Select(t => LongPortIn(t)).FirstOrDefault(p => p is not null) is { } resolved)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongPortHeld, invocation.Syntax.GetLocation(), caller, resolved.Name, $"what {method.Name} resolves"));
            return;
        }
        OnCall(context, invocation, invocation.Instance, method, method.Name, $"port.{method.Name}(<YourArguments>, ct)", invocation.Arguments, method.ReturnType);
    }

    /// <summary>A property or an indexer, read or written: its accessor is called, as a method is.</summary>
    private static void OnPropertyReference(OperationAnalysisContext context)
    {
        var reference = (IPropertyReferenceOperation)context.Operation;
        var property = reference.Property;
        var written = reference.Parent is IAssignmentOperation assignment && assignment.Target == reference;
        if ((written ? property.SetMethod : property.GetMethod) is not { } accessor)
        {
            return;
        }
        var (name, onPort) = property.IsIndexer ? ("this[]", "port[<YourArguments>, ct]") : (property.Name, $"port.{property.Name}");
        OnCall(context, reference, reference.Instance, accessor, name, onPort, reference.Arguments, written ? null : property.Type);
    }

    /// <summary>
    /// A member called, <paramref name="onPort"/> as it's called on the port: judged by what it's called through, a member a
    /// marked port inherits from an unmarked one the port's all the same. <paramref name="answered"/> is what the call gives back.
    /// </summary>
    private static void OnCall(OperationAnalysisContext context, IOperation call, IOperation? instance, IMethodSymbol method, string name, string onPort,
        ImmutableArray<IArgumentOperation> arguments, ITypeSymbol? answered)
    {
        var caller = NameOf(context.ContainingSymbol);
        string callee, shape;
        if (Through(instance, method) is { } called)
        {
            if (!InLongStep(call) && !HandedIn(instance, context.ContainingSymbol))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongPortCalled, call.Syntax.GetLocation(), caller, called.Name, name));
                return;
            }
            (callee, shape) = ($"{called.Name}.{name}", onPort);
        }
        // A helper handed the port calls it with the token it's handed beside it: the step's token goes wherever the port goes.
        else if (arguments.Any(a => a.Value.Type is { } handed && LongPortIn(handed) is not null))
        {
            (callee, shape) = (name, $"{name}(port, <YourArguments>, ct)");
        }
        else
        {
            return;
        }
        foreach (var argument in arguments.Where(a => a.Parameter?.Type.ToDisplayString() == "System.Threading.CancellationToken"))
        {
            if (!AsHanded(argument, call))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongPortUncancelled, argument.Syntax.GetLocation(), caller,
                    argument.ArgumentKind == ArgumentKind.DefaultValue ? "nothing" : argument.Value.Syntax.ToString(), callee, shape));
            }
        }
        if (answered is not null && Awaitable(answered, call) && !Awaited(call))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongPortUnawaited, call.Syntax.GetLocation(), caller, callee, shape));
        }
    }

    /// <summary>
    /// Whether a call's task is the step's to wait for: awaited where it's called, or what a function that isn't async returns,
    /// which is that function's own completion. Anything else (a local, a discard, <c>Task.WhenAll</c>, a task returned as
    /// another's result) can outlive the step: whatever runs between it and its await may end the step first.
    /// </summary>
    private static bool Awaited(IOperation invocation)
    {
        var at = invocation;
        while (true)
        {
            switch (at.Parent)
            {
                case IConversionOperation { Conversion: { IsUserDefined: false } conversion, Type: { } type } converted
                    when (conversion.IsIdentity || conversion is { IsImplicit: true, IsReference: true }) && Awaitable(type, invocation):
                    at = converted;
                    continue;
                // Its argument a constant: nothing evaluated between the call and its await can throw.
                case IInvocationOperation { TargetMethod: { Name: "ConfigureAwait", ContainingType: { } task } } configured
                    when configured.Instance == at && task.ContainingNamespace?.ToDisplayString() == "System.Threading.Tasks"
                        && configured.Arguments.All(a => a.Value.ConstantValue.HasValue):
                    at = configured;
                    continue;
                case IAwaitOperation:
                    return true;
                // Returned, it's the completion of a function that isn't async, unless cleanup runs, and may throw, before it's handed back.
                case IReturnOperation { Kind: OperationKind.Return } returned
                    when invocation.SemanticModel?.GetEnclosingSymbol(at.Syntax.SpanStart) is IMethodSymbol { IsAsync: false } && !Cleaned(returned):
                    return true;
                default:
                    return false;
            }
        }
    }

    /// <summary>
    /// Whether leaving its own function from <paramref name="returned"/> runs cleanup first: a <c>finally</c> (from its <c>try</c>
    /// or a <c>catch</c>), a <c>using</c>'s disposal, a <c>using</c> declaration's earlier in a block it leaves, or a <c>foreach</c>'s
    /// of its enumerator.
    /// </summary>
    private static bool Cleaned(IOperation returned)
    {
        for (var at = returned; at.Parent is { } parent && parent is not (IAnonymousFunctionOperation or ILocalFunctionOperation); at = parent)
        {
            var cleaned = parent switch
            {
                ITryOperation { Finally: not null } guarded => guarded.Body == at || guarded.Catches.Contains(at),
                IUsingOperation disposing => disposing.Body == at,
                IBlockOperation block => block.Operations.TakeWhile(o => o != at).Any(o => o is IUsingDeclarationOperation),
                IForEachLoopOperation loop => loop.Body == at && DisposesEnumerator(loop),
                _ => false,
            };
            if (cleaned)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Whether a <c>foreach</c> disposes its enumerator in a <c>finally</c>: one that has a <c>Dispose</c>, or may, unless C# walks
    /// the collection by index instead (an array, a string, a span, an inline array), with no enumerator at all.
    /// </summary>
    private static bool DisposesEnumerator(IForEachLoopOperation loop)
    {
        if (loop.SemanticModel is not { } model || loop.Syntax is not CommonForEachStatementSyntax syntax || model.GetForEachStatementInfo(syntax).DisposeMethod is null)
        {
            return false;
        }
        // The collection as written: the loop's own conversion (an array's to IEnumerable) is no cast of the app's.
        var walked = (loop.Collection is IConversionOperation { IsImplicit: true } converted ? converted.Operand : loop.Collection).Type;
        return walked switch
        {
            IArrayTypeSymbol => false,
            { SpecialType: SpecialType.System_String } => false,
            INamedTypeSymbol { Name: "Span" or "ReadOnlySpan", Arity: 1, ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } => false,
            { } type when type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.InlineArrayAttribute") => false,
            _ => true,
        };
    }

    /// <summary>Whether C# can await a <paramref name="type"/> where <paramref name="at"/> is: a <c>GetAwaiter()</c> it reaches, its own or an extension, that answers an awaiter.</summary>
    private static bool Awaitable(ITypeSymbol type, IOperation at) =>
        type.SpecialType != SpecialType.System_Void && at.SemanticModel is { } model
        && model.LookupSymbols(at.Syntax.SpanStart, type, "GetAwaiter", includeReducedExtensionMethods: true).OfType<IMethodSymbol>()
            .Any(m => m is { IsStatic: false, Parameters.IsEmpty: true } && IsAwaiter(m.ReturnType));

    /// <summary>An awaiter as C# reads one: <c>INotifyCompletion</c>, and a public <c>IsCompleted</c> and <c>GetResult()</c>, its own or inherited.</summary>
    private static bool IsAwaiter(ITypeSymbol awaiter)
    {
        IEnumerable<ISymbol> Public(string name)
        {
            for (var type = awaiter; type is not null; type = type.BaseType)
            {
                foreach (var member in type.GetMembers(name).Where(m => m is { IsStatic: false, DeclaredAccessibility: Accessibility.Public }))
                {
                    yield return member;
                }
            }
        }
        return awaiter.AllInterfaces.Any(i => i.ToDisplayString() == "System.Runtime.CompilerServices.INotifyCompletion")
            && Public("IsCompleted").OfType<IPropertySymbol>().Any(p => p.Type.SpecialType == SpecialType.System_Boolean)
            && Public("GetResult").OfType<IMethodSymbol>().Any(m => m.Parameters.IsEmpty);
    }

    /// <summary>
    /// The port converted to what isn't it (a base interface, <c>object</c>): nothing follows it there. Called on at once through an
    /// interface it extends, what's called is followed; compared, it's handed to nothing; an argument is judged by its parameter;
    /// an adapter's own <c>this</c> is no port a step handed (it names itself to Levee, as a handover does).
    /// </summary>
    private static void OnConversion(OperationAnalysisContext context)
    {
        var conversion = (IConversionOperation)context.Operation;
        if (conversion.Conversion.IsIdentity || conversion.Operand is IInstanceReferenceOperation || conversion.Operand.Type is not { } from || LongPortIn(from) is not { } port
            || conversion.Type is not { } to || LongPortIn(to) is not null || conversion.Parent is IArgumentOperation
            || conversion.Parent is IBinaryOperation { OperatorKind: BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals })
        {
            return;
        }
        var receiver = conversion.Parent switch
        {
            IInvocationOperation called => called.Instance,
            IMemberReferenceOperation member => member.Instance,
            _ => null,
        };
        if (receiver == conversion && from.AllInterfaces.Contains(to, SymbolEqualityComparer.Default))
        {
            return;
        }
        context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongPortWidened, conversion.Syntax.GetLocation(), NameOf(context.ContainingSymbol), port.Name,
            to.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
    }

    /// <summary>The port handed to a parameter that isn't it: what the callee declares is all it's followed as. An adapter's own <c>this</c> is no step's port.</summary>
    private static void OnArgument(OperationAnalysisContext context)
    {
        var argument = (IArgumentOperation)context.Operation;
        if (argument.Parameter is not { } parameter || Unconverted(argument.Value) is not { Type: { } handed } value
            || value is IDelegateCreationOperation or IAnonymousFunctionOperation or IInstanceReferenceOperation || LongPortIn(handed) is not { } port
            || LongPortIn(parameter.OriginalDefinition.Type) is not null)
        {
            return;
        }
        context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongPortWidened, argument.Syntax.GetLocation(), NameOf(context.ContainingSymbol), port.Name,
            parameter.OriginalDefinition.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
    }

    /// <summary>A pattern that names the port (<c>port is { } alias</c>) keeps it in a local, as a declaration does.</summary>
    private static void OnPattern(OperationAnalysisContext context)
    {
        var pattern = (IPatternOperation)context.Operation;
        var declared = pattern switch
        {
            IDeclarationPatternOperation declaration => declaration.DeclaredSymbol,
            IRecursivePatternOperation recursive => recursive.DeclaredSymbol,
            _ => null,
        };
        if (declared is ILocalSymbol local && (LongPortIn(local.Type) ?? LongPortIn(pattern.InputType)) is { } port)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongPortHeld, pattern.Syntax.GetLocation(), NameOf(context.ContainingSymbol), port.Name,
                $"a local, {local.Name}"));
        }
    }

    /// <summary>
    /// The port marked to run long a member is called through (its receiver's type, or its declaring interface's), or null. A
    /// static member runs no adapter, so it's no port's.
    /// </summary>
    private static INamedTypeSymbol? Through(IOperation? instance, IMethodSymbol method) =>
        method.IsStatic ? null
        : (instance is not null && Unconverted(instance).Type is INamedTypeSymbol { TypeKind: TypeKind.Interface } receiver ? Served(receiver) : null)
            ?? (method.ContainingType is { TypeKind: TypeKind.Interface } owner ? Served(owner) : null);

    private static IOperation Unconverted(IOperation value)
    {
        while (value is IConversionOperation conversion)
        {
            value = conversion.Operand;
        }
        return value;
    }

    /// <summary>
    /// A token passed on as it was handed: the long step's lambda's own token parameter, or the helper's it's called in, never
    /// written there. One made in place (<c>CancellationToken.None</c>, a source of its own), captured from outside the step,
    /// or rewritten may never fire when the run is cancelled.
    /// </summary>
    private static bool AsHanded(IArgumentOperation argument, IOperation invocation)
    {
        if (argument.ArgumentKind == ArgumentKind.DefaultValue || Unconverted(argument.Value) is not IParameterReferenceOperation { Parameter: var token })
        {
            return false;
        }
        var handed = Enclosing(invocation) is { } step
            ? SymbolEqualityComparer.Default.Equals(token.ContainingSymbol, step.Symbol)
            : SymbolEqualityComparer.Default.Equals(token.ContainingSymbol, invocation.SemanticModel?.GetEnclosingSymbol(invocation.Syntax.SpanStart));
        return handed && token.RefKind == RefKind.None && !Written(token, invocation.SemanticModel);
    }

    /// <summary>The long step's lambda <paramref name="operation"/> is in, or null.</summary>
    private static IAnonymousFunctionOperation? Enclosing(IOperation operation)
    {
        for (var at = operation.Parent; at is not null; at = at.Parent)
        {
            if (at is IAnonymousFunctionOperation lambda && LongStepLambda(lambda))
            {
                return lambda;
            }
        }
        return null;
    }

    /// <summary>
    /// Whether <paramref name="parameter"/> is written in the function that declares it, as C#'s own data flow reads a write (an
    /// assignment, a deconstruction, <c>ref</c> or <c>out</c>, a <c>ref</c> taken to it), in a lambda or local function within
    /// too. A function whose body can't be read is taken to write it.
    /// </summary>
    private static bool Written(IParameterSymbol parameter, SemanticModel? model)
    {
        var body = parameter.ContainingSymbol.DeclaringSyntaxReferences.Select(r => r.GetSyntax() switch
        {
            AnonymousFunctionExpressionSyntax lambda => lambda.Body,
            BaseMethodDeclarationSyntax method => (SyntaxNode?)method.Body ?? method.ExpressionBody?.Expression,
            LocalFunctionStatementSyntax local => (SyntaxNode?)local.Body ?? local.ExpressionBody?.Expression,
            AccessorDeclarationSyntax accessor => (SyntaxNode?)accessor.Body ?? accessor.ExpressionBody?.Expression,
            IndexerDeclarationSyntax indexer => indexer.ExpressionBody?.Expression,
            _ => null,
        }).FirstOrDefault(b => b is not null);
        if (body is null || model is null || model.SyntaxTree != body.SyntaxTree)
        {
            return true;
        }
        var flow = body is StatementSyntax statement ? model.AnalyzeDataFlow(statement) : model.AnalyzeDataFlow((ExpressionSyntax)body);
        return flow is not { Succeeded: true } || flow.WrittenInside.Contains(parameter, SymbolEqualityComparer.Default);
    }

    private static void OnCreation(OperationAnalysisContext context)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        var caller = NameOf(context.ContainingSymbol);
        if (creation.Type is INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct } made && made.AllInterfaces.FirstOrDefault(RunsLong) is { } port)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongPortHeld, creation.Syntax.GetLocation(), caller, port.Name, $"a {made.Name} it makes"));
        }
        else if (creation.Type?.ToDisplayString() == "Microsoft.Extensions.DependencyInjection.ServiceDescriptor"
            && creation.Arguments.Select(a => (a.Value as ITypeOfOperation)?.TypeOperand).OfType<ITypeSymbol>().FirstOrDefault(t => LongPortIn(t) is not null) is { } registered)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongAdapterRegistered, creation.Syntax.GetLocation(), caller, registered.Name, LongPortIn(registered)!.Name));
        }
    }

    private static void OnLongStep(OperationAnalysisContext context, IInvocationOperation invocation, string caller)
    {
        var method = invocation.TargetMethod;
        var named = invocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "name")?.Value;
        var name = named?.ConstantValue is { HasValue: true, Value: string constant } ? constant : named?.Syntax.ToString() ?? "";
        var port = method.TypeArguments[0];
        // The generator finds a process's steps in its own lineage's source: a type no process is, or one another project's may
        // derive from, runs steps it can't see.
        var owner = context.ContainingSymbol.ContainingType;
        var unseen = owner is null || !owner.AllInterfaces.Any(i => Known.Is(i, "IProcess", 1)) ? "isn't a process"
            : !owner.IsSealed && owner.DeclaredAccessibility == Accessibility.Public ? "is a public process another project may derive from"
            : null;
        if (unseen is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongStepOutsideProcess, invocation.Syntax.GetLocation(), caller, name, unseen));
        }
        if (port is INamedTypeSymbol repository && (Known.Is(repository, "IRepository", 1) || repository.AllInterfaces.Any(i => Known.Is(i, "IRepository", 1))))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongStepRepository, invocation.Syntax.GetLocation(), name, port.Name));
        }
        else if (port is ITypeParameterSymbol)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongStepOpen, invocation.Syntax.GetLocation(), name, port.Name));
        }
        else if (!RunsLong(port))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongStepUnmarked, invocation.Syntax.GetLocation(), name, port.Name));
        }
        // What receives the port: a lambda's parameter is the port as the step names it; a method's or another delegate's, as it declares it.
        var receives = invocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "run")?.Value is not { } run ? null : Unconverted(run) switch
        {
            IDelegateCreationOperation { Target: IAnonymousFunctionOperation } => null,
            IDelegateCreationOperation { Target: IMethodReferenceOperation reference } => reference.Method.OriginalDefinition.Parameters.FirstOrDefault()?.Type,
            { Type: INamedTypeSymbol { DelegateInvokeMethod: { } invoke } } => invoke.Parameters.FirstOrDefault()?.Type,
            _ => null,
        };
        if (receives is not null && LongPortIn(receives) is null && port is not ITypeParameterSymbol)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongPortWidened, invocation.Syntax.GetLocation(), caller, port.Name,
                receives.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
        }
        var result = method.TypeArguments[1];
        if (result is not ITypeParameterSymbol
            && OperationGenerator.SecretIn(result, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default), result.Name) is { } secret)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongStepSecret, invocation.Syntax.GetLocation(), name, result.Name, secret));
        }
    }

    private static void OnMethodReference(OperationAnalysisContext context)
    {
        var reference = (IMethodReferenceOperation)context.Operation;
        var caller = NameOf(context.ContainingSymbol);
        if (IsLongStep(reference.Method))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongStepConverted, reference.Syntax.GetLocation(), caller));
        }
        else if (Through(reference.Instance, reference.Method) is { } port)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongPortConverted, reference.Syntax.GetLocation(), caller, port.Name, reference.Method.Name));
        }
    }

    /// <summary>Whether <paramref name="lambda"/> is the one a long step is handed.</summary>
    private static bool LongStepLambda(IOperation lambda) =>
        lambda.Parent is IDelegateCreationOperation { Parent: IArgumentOperation { Parent: IInvocationOperation step } } && IsLongStep(step.TargetMethod);

    /// <summary>Whether <paramref name="operation"/> is inside a long step's lambda, at any depth of lambdas and local functions within it.</summary>
    private static bool InLongStep(IOperation operation)
    {
        for (var at = operation.Parent; at is not null; at = at.Parent)
        {
            if (at is IAnonymousFunctionOperation && LongStepLambda(at))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Whether the port is one the method calling it was handed as its own parameter (a helper the step's lambda hands it to):
    /// nothing may hold one, so a parameter's came from a long step.
    /// </summary>
    private static bool HandedIn(IOperation? instance, ISymbol caller)
    {
        for (var at = instance; at is not null;)
        {
            switch (at)
            {
                case IConversionOperation conversion:
                    at = conversion.Operand;
                    continue;
                case IParameterReferenceOperation parameter:
                    return SymbolEqualityComparer.Default.Equals(parameter.Parameter.ContainingSymbol, caller);
                default:
                    return false;
            }
        }
        return false;
    }
}
