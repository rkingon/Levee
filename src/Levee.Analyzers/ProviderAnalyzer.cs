using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE023: a vendor is called only through its typed provider client. An Adapter or Infrastructure project makes, asks the
/// factory for, is handed or uses no HttpClient of its own; a <c>ProviderClient&lt;T&gt;</c> sends only from one of the
/// declared actions of a <c>T</c> it names (a type parameter names none), the compiler naming the action; and no two actions
/// share a method's or an action's name.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ProviderAnalyzer : DiagnosticAnalyzer
{
    private const string ProviderClient = "Levee.Http.ProviderClient`1";
    private const string ActionAttribute = "Levee.Http.ProviderActionAttribute";

    /// <summary>What hands out a client of its own: the factory's ways in, and the BCL's older clients.</summary>
    private static readonly ImmutableDictionary<string, ImmutableHashSet<string>> ClientMakers = new Dictionary<string, ImmutableHashSet<string>>
    {
        ["System.Net.Http.IHttpClientFactory"] = ImmutableHashSet.Create("CreateClient"),
        ["System.Net.Http.HttpClientFactoryExtensions"] = ImmutableHashSet.Create("CreateClient"),
        ["Microsoft.Extensions.Http.ITypedHttpClientFactory<TClient>"] = ImmutableHashSet.Create("CreateClient"),
        ["System.Net.Http.IHttpMessageHandlerFactory"] = ImmutableHashSet.Create("CreateHandler"),
        ["System.Net.Http.HttpMessageHandlerFactoryExtensions"] = ImmutableHashSet.Create("CreateHandler"),
        ["System.Net.WebRequest"] = ImmutableHashSet.Create("Create", "CreateHttp", "CreateDefault"),
    }.ToImmutableDictionary();

    /// <summary>What a type of an adapter's may not hold: a client, or the factories that hand one out.</summary>
    private static readonly ImmutableHashSet<string> Factories = ImmutableHashSet.Create(
        "System.Net.Http.IHttpClientFactory", "System.Net.Http.IHttpMessageHandlerFactory", "Microsoft.Extensions.Http.ITypedHttpClientFactory<TClient>");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Descriptors.RawHttp, Descriptors.UndeclaredAction, Descriptors.ActionTwice);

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
            if (role is Role.Adapter or Role.Infrastructure)
            {
                start.RegisterOperationAction(c => Known.Unless(c, () => OnCreation(c, role)), OperationKind.ObjectCreation);
                start.RegisterOperationAction(c => Known.Unless(c, () => OnMaker(c, role)), OperationKind.Invocation, OperationKind.MethodReference);
                start.RegisterSymbolAction(c => OnHeld(c, role), SymbolKind.NamedType);
            }
            if (start.Compilation.GetTypeByMetadataName(ProviderClient) is { } client)
            {
                start.RegisterOperationAction(c => Known.Unless(c, () => OnSend(c, client)), OperationKind.Invocation, OperationKind.MethodReference);
                start.RegisterSymbolAction(OnActions, SymbolKind.NamedType);
            }
        });
    }

    private static void OnCreation(OperationAnalysisContext context, Role role)
    {
        if (context.Operation.Type is INamedTypeSymbol type && (Invoker(type) || Derives(type, "System.Net.WebClient")))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.RawHttp, context.Operation.Syntax.GetLocation(), $"new {type.Name}", role));
        }
    }

    private static void OnMaker(OperationAnalysisContext context, Role role)
    {
        var method = context.Operation switch
        {
            IInvocationOperation i => i.TargetMethod,
            IMethodReferenceOperation m => m.Method,
            _ => null,
        };
        if (method is null)
        {
            return;
        }
        var owner = method.ContainingType;
        // A factory of the app's own is the factory all the same, called as itself or through the interface.
        var makes = new[] { owner }.Concat(owner.AllInterfaces)
            .Any(t => ClientMakers.TryGetValue(t.OriginalDefinition.ToDisplayString(), out var members) && members.Contains(method.Name));
        // A client used, however it was come by: its own methods, and the extensions that send through one (GetFromJsonAsync).
        var sends = (!method.IsStatic && Invoker(owner))
            || ((method.ReducedFrom ?? method) is { IsExtensionMethod: true } extension && extension.Parameters.Length > 0
                && extension.Parameters[0].Type is INamedTypeSymbol receiver && Invoker(receiver));
        if (makes || sends)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.RawHttp, context.Operation.Syntax.GetLocation(), $"{owner.Name}.{method.Name}", role));
        }
    }

    /// <summary>
    /// A client, or a factory of them, handed over by the container or kept, or handed to a method: a typed client of
    /// <c>AddHttpClient&lt;T&gt;</c>'s is one. A lambda's parameter isn't held: the one a provider's registration configures is
    /// handed only to set its address.
    /// </summary>
    private static void OnHeld(SymbolAnalysisContext context, Role role)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        var held = type.InstanceConstructors.Where(c => !c.IsImplicitlyDeclared).SelectMany(c => c.Parameters).Select(p => ((ISymbol)p, p.Type))
            .Concat(type.GetMembers().OfType<IMethodSymbol>().Where(m => m.MethodKind == MethodKind.Ordinary && !m.IsImplicitlyDeclared)
                .SelectMany(m => m.Parameters).Select(p => ((ISymbol)p, p.Type)))
            .Concat(type.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsImplicitlyDeclared).Select(f => ((ISymbol)f, f.Type)))
            .Concat(type.GetMembers().OfType<IPropertySymbol>().Select(p => ((ISymbol)p, p.Type)));
        foreach (var (symbol, heldType) in held)
        {
            if (Raw(heldType) is { } raw && symbol.Locations.FirstOrDefault() is { IsInSource: true } location && !Known.IsLeveeGenerated(location.SourceTree))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.RawHttp, location, $"{type.Name}.{symbol.Name}, a {raw.Name},", role));
            }
        }
    }

    /// <summary>
    /// A send, made where the compiler names its action: called directly (a method group can't be named) from a method of the
    /// client's own <c>T</c> marked as one of its actions, its action never passed by hand.
    /// </summary>
    private static void OnSend(OperationAnalysisContext context, INamedTypeSymbol client)
    {
        var (method, explicitAction) = context.Operation switch
        {
            IInvocationOperation i => (i.TargetMethod, i.Arguments.Any(a => a.Parameter?.Name == "action" && a.ArgumentKind == ArgumentKind.Explicit)),
            IMethodReferenceOperation m => (m.Method, true),
            _ => (null, false),
        };
        if (method is not { Name: "SendAsync" } || !SymbolEqualityComparer.Default.Equals(method.ContainingType.OriginalDefinition, client)
            || method.ContainingType.TypeArguments.FirstOrDefault() is not { } typed)
        {
            return;
        }
        var caller = Member(context.ContainingSymbol);
        // A client of a type parameter is any typed client's: a helper over it sends as an action whose declaration it isn't.
        var declared = typed is INamedTypeSymbol named && caller is IMethodSymbol action
            && SymbolEqualityComparer.Default.Equals(action.ContainingType?.OriginalDefinition, named.OriginalDefinition)
            && action.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == ActionAttribute);
        if (explicitAction || !declared)
        {
            var where = $"{caller?.ContainingType?.Name}.{caller?.Name}{(explicitAction ? ", naming its action by hand," : "")}";
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.UndeclaredAction, context.Operation.Syntax.GetLocation(), where, typed.Name));
        }
    }

    /// <summary>The member a caller's name is taken from: a lambda's or local function's is the member it's written in.</summary>
    private static ISymbol? Member(ISymbol? symbol)
    {
        while (symbol is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction or MethodKind.LocalFunction })
        {
            symbol = symbol.ContainingSymbol;
        }
        return symbol;
    }

    private static void OnActions(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        var actions = type.GetMembers().OfType<IMethodSymbol>()
            .Select(m => (Method: m, Action: m.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == ActionAttribute)))
            .Where(a => a.Action is not null)
            .ToList();
        var methods = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (method, action) in actions)
        {
            var name = action!.ConstructorArguments.FirstOrDefault().Value as string;
            var twice = !methods.Add(method.Name) ? $"in methods named {method.Name}" : name is not null && !names.Add(name) ? $"named '{name}'" : null;
            if (twice is not null && method.Locations.FirstOrDefault() is { IsInSource: true } location)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.ActionTwice, location, type.Name, twice));
            }
        }
    }

    /// <summary>
    /// A client or a factory of them, or one wrapped (Lazy&lt;T&gt;, an array). A delegate holds only what it hands back: one that
    /// takes a client (a registration's <c>Action&lt;HttpClient&gt;</c>, which sets its address) is given one, and keeps none.
    /// </summary>
    private static INamedTypeSymbol? Raw(ITypeSymbol type) => type switch
    {
        INamedTypeSymbol named when Invoker(named) || Factories.Contains(named.OriginalDefinition.ToDisplayString()) => named,
        INamedTypeSymbol { TypeKind: TypeKind.Delegate, DelegateInvokeMethod: { } invoke } => invoke.Parameters
            .Where(p => p.RefKind is RefKind.Out or RefKind.Ref).Select(p => p.Type).Prepend(invoke.ReturnType)
            .Select(Raw).FirstOrDefault(r => r is not null),
        INamedTypeSymbol { IsGenericType: true } generic => generic.TypeArguments.Select(Raw).FirstOrDefault(r => r is not null),
        IArrayTypeSymbol array => Raw(array.ElementType),
        _ => null,
    };

    /// <summary>What sends a request: <c>HttpClient</c>, or the invoker under it.</summary>
    private static bool Invoker(INamedTypeSymbol type) => Derives(type, "System.Net.Http.HttpMessageInvoker");

    private static bool Derives(INamedTypeSymbol? type, string name)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            if (t.ToDisplayString() == name)
            {
                return true;
            }
        }
        return false;
    }
}
