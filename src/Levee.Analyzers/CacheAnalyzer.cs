using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE038: the core and its adapters cache through Levee's ICache, never a cache keyed by a string alone (HybridCache,
/// IDistributedCache, IMemoryCache), which holds no scope. LEVEE121: what a key caches holds no [Secret], and [Personal] data
/// only with an expiry of the key's own.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CacheAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Descriptors.CacheByHand, Descriptors.CachedSecret, Descriptors.CachedPersonal);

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
            start.RegisterSymbolAction(OnKey, SymbolKind.NamedType);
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

    private static void OnKey(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.Locations.FirstOrDefault() is not { IsInSource: true } location || Known.IsLeveeGenerated(location.SourceTree))
        {
            return;
        }
        foreach (var value in type.AllInterfaces.Where(i => i.OriginalDefinition.ToDisplayString() == "Levee.ICacheKey<TValue>").Select(i => i.TypeArguments[0]))
        {
            var shown = value.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            if (OperationGenerator.MarkedIn(value, "Levee.SecretAttribute") is { } secret)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.CachedSecret, location, type.Name, shown, secret));
            }
            else if (!Expires(type) && OperationGenerator.MarkedIn(value, "Levee.PersonalAttribute") is { } personal)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.CachedPersonal, location, type.Name, shown, personal));
            }
        }
    }

    private static bool Expires(INamedTypeSymbol key) =>
        key.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "Levee.CacheKeyAttribute")?
            .NamedArguments.FirstOrDefault(n => n.Key == "ExpirySeconds").Value.Value is int seconds && seconds > 0;
}
