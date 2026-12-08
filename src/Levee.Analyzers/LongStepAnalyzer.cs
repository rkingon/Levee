using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE142: a port marked to run long (<c>[Port(RunsLong = true)]</c>) is called only from a process's long step
/// (<c>ProcessContext.LongStepAsync</c>), which resolves its adapter for the step alone, and with the step's token. Its value
/// travels only as a parameter, by value: the step's lambda's, or a helper's it's handed to. Nothing holds it, or anything made
/// of it, or its adapter (a member, a local, a lambda's or local function's capture, what a method answers, a locator's resolution); its members are never made a
/// delegate, nor is its adapter made by hand; each takes a token, and is passed the one it was handed, as is a helper it's handed to. LEVEE143: a long step
/// calls such a port, one adapter of its own (no set, no repository, no singleton, nothing else served, nothing registered by
/// hand), directly, from a process no other project derives from, so the catalog finds it. LEVEE144: a long step's result declares no secret, sealed or not.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class LongStepAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Descriptors.LongPortHeld, Descriptors.LongPortCalled, Descriptors.LongPortConverted, Descriptors.LongPortUntimed,
            Descriptors.LongPortUncancelled, Descriptors.LongStepUnmarked, Descriptors.LongStepRepository, Descriptors.LongRepositoryMarked,
            Descriptors.LongPortMany, Descriptors.LongAdapterShared, Descriptors.LongAdapterSingleton, Descriptors.LongAdapterRegistered,
            Descriptors.LongStepConverted, Descriptors.LongStepOutsideProcess, Descriptors.LongStepSecret);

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
            start.RegisterOperationAction(c => Known.Unless(c, () => OnInvocation(c)), OperationKind.Invocation);
            start.RegisterOperationAction(c => Known.Unless(c, () => OnCreation(c)), OperationKind.ObjectCreation);
            start.RegisterOperationAction(c => Known.Unless(c, () => OnMethodReference(c)), OperationKind.MethodReference);
            start.RegisterOperationAction(c => Known.Unless(c, () => OnLocal(c)), OperationKind.VariableDeclarator);
            start.RegisterOperationAction(c => Known.Unless(c, () => OnLocalMethod(c)), OperationKind.AnonymousFunction, OperationKind.LocalFunction);
            start.RegisterOperationAction(c => Known.Unless(c, () => OnCapture(c)), OperationKind.ParameterReference);
        });
    }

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
            IArrayTypeSymbol array => LongPortIn(array.ElementType, depth + 1),
            INamedTypeSymbol named => named.TypeArguments.Select(a => LongPortIn(a, depth + 1)).FirstOrDefault(p => p is not null),
            _ => null,
        };
    }

    /// <summary>Whether <paramref name="parameter"/> may be handed the port: the port itself, by value, as a long step hands it.</summary>
    private static bool Handed(IParameterSymbol parameter) =>
        parameter.RefKind == RefKind.None && parameter.Type is INamedTypeSymbol { TypeKind: TypeKind.Interface } named && Served(named) is not null;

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
            // Its whole surface, what it inherits too: every member is called through it.
            foreach (var member in type.AllInterfaces.Prepend(type).SelectMany(i => i.GetMembers()).OfType<IMethodSymbol>()
                .Where(m => m.MethodKind == MethodKind.Ordinary && !m.IsStatic))
            {
                if (!member.Parameters.Any(p => p.Type.ToDisplayString() == "System.Threading.CancellationToken"))
                {
                    context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongPortUntimed, InSource(member, out var where) ? where : at, type.Name, member.Name));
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
        // Judged by what it's called through: a member a marked port inherits from an unmarked one is the port's all the same.
        string callee, shape;
        if (Through(invocation.Instance, method) is { } called)
        {
            if (!InLongStep(invocation) && !HandedIn(invocation.Instance, context.ContainingSymbol))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongPortCalled, invocation.Syntax.GetLocation(), caller, called.Name, method.Name));
                return;
            }
            (callee, shape) = ($"{called.Name}.{method.Name}", $"port.{method.Name}(<YourArguments>, ct)");
        }
        // A helper handed the port calls it with the token it's handed beside it: the step's token goes wherever the port goes.
        else if (invocation.Arguments.Any(a => a.Value.Type is { } handed && LongPortIn(handed) is not null))
        {
            (callee, shape) = (method.Name, $"{method.Name}(port, <YourArguments>, ct)");
        }
        else
        {
            return;
        }
        foreach (var argument in invocation.Arguments.Where(a => a.Parameter?.Type.ToDisplayString() == "System.Threading.CancellationToken"))
        {
            if (!AsHanded(argument, invocation))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongPortUncancelled, argument.Syntax.GetLocation(), caller,
                    argument.ArgumentKind == ArgumentKind.DefaultValue ? "nothing" : argument.Value.Syntax.ToString(), callee, shape));
            }
        }
    }

    /// <summary>The port marked to run long a member is called through (its receiver's type, or its declaring interface's), or null.</summary>
    private static INamedTypeSymbol? Through(IOperation? instance, IMethodSymbol method) =>
        (instance is not null && Unconverted(instance).Type is INamedTypeSymbol { TypeKind: TypeKind.Interface } receiver ? Served(receiver) : null)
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
    private static bool AsHanded(IArgumentOperation argument, IInvocationOperation invocation)
    {
        if (argument.ArgumentKind == ArgumentKind.DefaultValue || Unconverted(argument.Value) is not IParameterReferenceOperation { Parameter: var token })
        {
            return false;
        }
        var handed = Enclosing(invocation) is { } step
            ? SymbolEqualityComparer.Default.Equals(token.ContainingSymbol, step.Symbol)
            : SymbolEqualityComparer.Default.Equals(token.ContainingSymbol, invocation.SemanticModel?.GetEnclosingSymbol(invocation.Syntax.SpanStart));
        return handed && token.RefKind == RefKind.None && !Written(Root(invocation), token);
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

    private static IOperation Root(IOperation operation)
    {
        var at = operation;
        while (at.Parent is not null)
        {
            at = at.Parent;
        }
        return at;
    }

    /// <summary>Whether <paramref name="parameter"/> is assigned anywhere in <paramref name="body"/>, or passed by <c>ref</c> or <c>out</c>.</summary>
    private static bool Written(IOperation body, IParameterSymbol parameter) =>
        body.Descendants().Any(o => o switch
        {
            IAssignmentOperation { Target: IParameterReferenceOperation target } => SymbolEqualityComparer.Default.Equals(target.Parameter, parameter),
            IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out, Value: IParameterReferenceOperation passed } =>
                SymbolEqualityComparer.Default.Equals(passed.Parameter, parameter),
            _ => false,
        });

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
        var named = invocation.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0)?.Value;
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
        else if (!RunsLong(port) && port is not ITypeParameterSymbol)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.LongStepUnmarked, invocation.Syntax.GetLocation(), name, port.Name));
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
