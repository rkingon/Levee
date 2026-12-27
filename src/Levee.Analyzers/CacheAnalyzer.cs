using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE038: the core and its adapters keep no cache keyed by a string alone (HybridCache, IDistributedCache, IMemoryCache),
/// which holds no scope and no write drops: a read is cached by the dispatcher, [Cached]. LEVEE041: the handler of a read
/// cached for every caller in its scope reads nothing of who's asking. LEVEE162: the handler of a cached read reads no verified
/// address, which commits in no partition a kept answer is dropped by.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CacheAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Descriptors.CacheByHand, Descriptors.SharedReadsCaller, Descriptors.CachedReadsAddresses);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var role = Roles.Of(start.Options);
            if (role == Role.None || Roles.IsTest(role) || !Roles.UsesLevee(start.Compilation))
            {
                return;
            }
            if (role == Role.Application)
            {
                start.RegisterOperationAction(c => Known.Unless(c, () => OnCaller(c)), OperationKind.PropertyReference, OperationKind.Invocation,
                    OperationKind.MethodReference);
                start.RegisterOperationAction(c => Known.Unless(c, () => OnAddresses(c)), OperationKind.Invocation, OperationKind.MethodReference);
            }
            // What runs as an operation's handler or under it: Infrastructure sees nothing of the application's, and what
            // composes registers the cache rather than reading it.
            if (Roles.IsInner(role) || role == Role.Adapter)
            {
                start.RegisterSymbolAction(OnHeld, SymbolKind.Method, SymbolKind.Property, SymbolKind.Field);
                start.RegisterOperationAction(c => Known.Unless(c, () => OnHeldLocally(c)), OperationKind.VariableDeclarator, OperationKind.AnonymousFunction,
                    OperationKind.LocalFunction, OperationKind.ObjectCreation);
                start.RegisterOperationAction(c => Known.Unless(c, () => OnUsed(c)), OperationKind.Invocation, OperationKind.PropertyReference,
                    OperationKind.MethodReference);
            }
        });
    }

    private static void OnHeld(SymbolAnalysisContext context)
    {
        var symbol = context.Symbol;
        // An accessor's type is its property's, reported there.
        if (symbol.IsImplicitlyDeclared || symbol is IMethodSymbol { AssociatedSymbol: not null } || symbol.ContainingType is not { } owner
            || symbol.Locations.FirstOrDefault() is not { IsInSource: true } location || Known.IsLeveeGenerated(location.SourceTree))
        {
            return;
        }
        var types = symbol switch
        {
            IMethodSymbol m => m.Parameters.Select(p => p.Type).Append(m.ReturnType),
            IPropertySymbol p => [p.Type],
            IFieldSymbol f => [f.Type],
            _ => [],
        };
        if (types.Select(ByString).FirstOrDefault(t => t is not null) is { } cache)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.CacheByHand, location, $"{owner.Name}.{symbol.Name}", cache.Name));
        }
    }

    private static void OnHeldLocally(OperationAnalysisContext context)
    {
        var (name, types) = context.Operation switch
        {
            IVariableDeclaratorOperation local => (local.Symbol.Name, new[] { local.Symbol.Type }),
            IAnonymousFunctionOperation lambda => ("a lambda", lambda.Symbol.Parameters.Select(p => p.Type).Append(lambda.Symbol.ReturnType).ToArray()),
            ILocalFunctionOperation function => (function.Symbol.Name, function.Symbol.Parameters.Select(p => p.Type).Append(function.Symbol.ReturnType).ToArray()),
            IObjectCreationOperation made => ($"new {made.Type?.Name}", new[] { made.Type! }),
            _ => ("", []),
        };
        if (context.ContainingSymbol.ContainingType is { } owner && types.Select(ByString).FirstOrDefault(t => t is not null) is { } cache)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.CacheByHand, context.Operation.Syntax.GetLocation(), $"{owner.Name}: {name}", cache.Name));
        }
    }

    /// <summary>
    /// A cache reached through what something else holds (<c>other.Cache.Set(...)</c>), which no declaration here shows. One held
    /// here (a parameter, a local, a member of this type) is reported where it's declared.
    /// </summary>
    private static void OnUsed(OperationAnalysisContext context)
    {
        var receiver = context.Operation switch
        {
            IInvocationOperation { Instance: { } instance } => instance,
            IInvocationOperation { TargetMethod.IsExtensionMethod: true, Arguments.Length: > 0 } extension => extension.Arguments[0].Value,
            IPropertyReferenceOperation { Instance: { } instance } => instance,
            IMethodReferenceOperation { Instance: { } instance } => instance,
            _ => null,
        };
        var held = receiver;
        while (held is IConversionOperation conversion)
        {
            held = conversion.Operand;
        }
        var heldHere = held switch
        {
            ILocalReferenceOperation or IParameterReferenceOperation or IInstanceReferenceOperation => true,
            IMemberReferenceOperation member => SymbolEqualityComparer.Default.Equals(member.Member.ContainingType, context.ContainingSymbol.ContainingType),
            _ => false,
        };
        if (!heldHere && ByString(receiver?.Type) is { } cache && context.ContainingSymbol.ContainingType is { } owner)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.CacheByHand, context.Operation.Syntax.GetLocation(), $"{owner.Name}: {receiver!.Syntax}", cache.Name));
        }
    }

    private static bool KeyedByString(INamedTypeSymbol type) =>
        (type.ContainingNamespace?.ToDisplayString(), type.Name) is ("Microsoft.Extensions.Caching.Hybrid", "HybridCache")
            or ("Microsoft.Extensions.Caching.Distributed", "IDistributedCache") or ("Microsoft.Extensions.Caching.Memory", "IMemoryCache")
            or ("System.Runtime.Caching", "ObjectCache");

    /// <summary>A cache keyed by a string, by what it is, implements or derives from, or one wrapped (Lazy&lt;T&gt;, Func&lt;T&gt;).</summary>
    private static INamedTypeSymbol? ByString(ITypeSymbol? type) => type switch
    {
        INamedTypeSymbol named when KeyedByString(named) || named.AllInterfaces.Any(KeyedByString) || Bases(named).Any(KeyedByString) => named,
        INamedTypeSymbol { IsGenericType: true } generic => generic.TypeArguments.Select(ByString).FirstOrDefault(c => c is not null),
        IArrayTypeSymbol array => ByString(array.ElementType),
        _ => null,
    };

    private static IEnumerable<INamedTypeSymbol> Bases(INamedTypeSymbol type)
    {
        for (var t = type.BaseType; t is not null; t = t.BaseType)
        {
            yield return t;
        }
    }

    /// <summary>
    /// The caller read (<c>context.Principal</c>, <c>context.Roles</c>, <c>context.Access</c>, <c>context.PrincipalAs&lt;T&gt;()</c>) in the handler of a read
    /// [Cached(Shared = true)]: in the method that handles it, its lambdas and local functions included, or in a helper of a
    /// class that handles no other operation. A class handling a per-caller read beside it may read the caller there. What
    /// it hands the context to is out of sight, and the rule's page says so.
    /// </summary>
    private static void OnCaller(OperationAnalysisContext context)
    {
        var member = context.Operation switch
        {
            IPropertyReferenceOperation { Property: { Name: "Principal" or "Roles" or "Access" } property } => property,
            IInvocationOperation { TargetMethod: { Name: "PrincipalAs" } invoked } => invoked,
            IMethodReferenceOperation { Method: { Name: "PrincipalAs" } referenced } => (ISymbol)referenced,
            _ => null,
        };
        if (member?.ContainingType?.ToDisplayString() != "Levee.OperationContext")
        {
            return;
        }
        if (Answered(context, shared: true) is var (handler, operation))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.SharedReadsCaller, context.Operation.Syntax.GetLocation(), handler.Name, operation.Name,
                context.Operation.Syntax.ToString()));
        }
    }

    /// <summary>
    /// A verified address read (<c>ICallerAddresses.MineAsync</c>, <c>IAddressHolders.HolderAsync</c>) in the handler of a
    /// [Cached] read, found as <see cref="OnCaller"/> finds it. What the handler hands it to, or sends, is held as it runs.
    /// </summary>
    private static void OnAddresses(OperationAnalysisContext context)
    {
        var method = context.Operation switch
        {
            IInvocationOperation invocation => invocation.TargetMethod,
            IMethodReferenceOperation reference => reference.Method,
            _ => null,
        };
        if ((method?.ContainingType?.ToDisplayString(), method?.Name) is not (("Levee.ICallerAddresses", "MineAsync") or ("Levee.IAddressHolders", "HolderAsync")))
        {
            return;
        }
        if (Answered(context, shared: false) is var (handler, operation))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.CachedReadsAddresses, context.Operation.Syntax.GetLocation(), handler.Name, operation.Name,
                $"{method!.ContainingType.Name}.{method.Name}"));
        }
    }

    /// <summary>
    /// The handler the operation is in and the cached read it answers (only a shared one where <paramref name="shared"/>): read in
    /// the method that handles it, its lambdas and local functions included, or in a helper of a class that handles no other
    /// operation. A class handling an uncached read beside it may read there.
    /// </summary>
    private static (INamedTypeSymbol Handler, ITypeSymbol Operation)? Answered(OperationAnalysisContext context, bool shared)
    {
        if (context.ContainingSymbol.ContainingType is not { } handler)
        {
            return null;
        }
        var handled = handler.AllInterfaces.Where(i => i is { Name: "IOperationHandler", TypeArguments.Length: 2 } && i.ContainingNamespace?.ToDisplayString() == "Levee")
            .Select(i => i.TypeArguments[0]).ToList();
        var enclosing = context.ContainingSymbol;
        while (enclosing is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction or MethodKind.LocalFunction } && enclosing.ContainingSymbol is { } outer)
        {
            enclosing = outer;
        }
        var takes = (enclosing as IMethodSymbol)?.Parameters.Select(p => p.Type).Where(t => handled.Contains(t, SymbolEqualityComparer.Default)).ToList() ?? [];
        foreach (var operation in takes.Count > 0 ? takes : handled)
        {
            if (operation.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "Levee.CachedAttribute") is { } cached
                && (!shared || cached.NamedArguments.Any(a => a.Key == "Shared" && a.Value.Value is true))
                && (takes.Count > 0 || handled.Count == 1))
            {
                return (handler, operation);
            }
        }
        return null;
    }
}
