using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE023: a vendor is called only through its typed provider client. In an Adapter or Infrastructure project nothing
/// holds or uses a type that sends HTTP, but a provider's registration setting its client's properties; a
/// <c>ProviderClient&lt;T&gt;</c> sends only from one of the declared actions of a <c>T</c> it names (a type parameter
/// names none), the compiler naming the action; no two actions share a method's or an action's name; a keyed action sends
/// a key, one it's handed rather than one it makes, and an action that repeats safely sends none; and a vendor's body is a
/// record class of the vendor's (<see cref="VendorBodies"/>).
/// </summary>
/// <remarks>
/// Held by the type, not by how a value of it was come by: whatever makes, hands over, keeps or calls a sender is the same
/// sender, so a way in nobody listed (a client the container hands back, an older client injected) is held all the same.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ProviderAnalyzer : DiagnosticAnalyzer
{
    private const string ProviderClient = "Levee.Http.ProviderClient`1";
    private const string ProviderRequest = "Levee.Http.ProviderRequest";
    private const string ProviderReply = "Levee.Http.ProviderReply";
    private const string Registration = "Levee.Http.LeveeProviderServiceCollectionExtensions";
    private const string ActionAttribute = "Levee.Http.ProviderActionAttribute";
    private const string WithKey = "WithIdempotencyKey";

    // Levee.Http.Repeats' values.
    private const int Safely = 0;
    private const int ByKey = 1;

    /// <summary>What makes a value afresh each run (a new Guid, a random number): a key made of one is a new act at the vendor every time.</summary>
    private static bool Fresh(IMethodSymbol method) => method.ContainingType.ToDisplayString() switch
    {
        "System.Guid" => method.Name is "NewGuid" or "CreateVersion7",
        "System.Random" or "System.Security.Cryptography.RandomNumberGenerator" => true,
        _ => false,
    };

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Descriptors.RawHttp, Descriptors.UndeclaredAction, Descriptors.ActionTwice, Descriptors.VendorBody, Descriptors.KeyMissing,
            Descriptors.KeyUnneeded, Descriptors.KeyFresh);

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
                var http = new Http(start.Compilation);
                start.RegisterOperationAction(c => Known.Unless(c, () => http.OnUsed(c, role)),
                    OperationKind.ObjectCreation, OperationKind.Invocation, OperationKind.MethodReference, OperationKind.PropertyReference,
                    OperationKind.FieldReference, OperationKind.EventReference);
                start.RegisterSymbolAction(c => http.OnHeld(c, role), SymbolKind.NamedType);
            }
            if (start.Compilation.GetTypeByMetadataName(ProviderClient) is { } client)
            {
                start.RegisterOperationAction(c => Known.Unless(c, () => OnSend(c, client)), OperationKind.Invocation, OperationKind.MethodReference);
                start.RegisterOperationAction(c => Known.Unless(c, () => OnBody(c, client)), OperationKind.Invocation);
                start.RegisterOperationAction(c => Known.Unless(c, () => OnKey(c)), OperationKind.Invocation);
                start.RegisterOperationBlockAction(OnKeyed);
                start.RegisterSymbolAction(OnActions, SymbolKind.NamedType);
            }
        });
    }

    /// <summary>
    /// The client a provider's registration configures, set (<c>http =&gt; http.BaseAddress = ...</c>): a property of the
    /// parameter of the lambda handed to <c>AddLeveeProvider</c>'s <c>configure</c>. Anything else done with it (a call) is a use.
    /// </summary>
    private static bool Configures(IPropertyReferenceOperation property)
    {
        if (Unwrapped(property.Instance) is not IParameterReferenceOperation { Parameter.ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.AnonymousFunction } lambda })
        {
            return false;
        }
        for (var at = property.Parent; at is not null; at = at.Parent)
        {
            if (at is IAnonymousFunctionOperation function && SymbolEqualityComparer.Default.Equals(function.Symbol, lambda))
            {
                return function.Parent is IDelegateCreationOperation { Parent: IArgumentOperation { Parameter.Name: "configure", Parent: IInvocationOperation registration } }
                    && registration.TargetMethod.Name == "AddLeveeProvider" && registration.TargetMethod.ContainingType.ToDisplayString() == Registration;
            }
        }
        return false;
    }

    private static IOperation? Unwrapped(IOperation? operation)
    {
        while (operation is IConversionOperation conversion)
        {
            operation = conversion.Operand;
        }
        return operation;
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
        var caller = Caller(context.ContainingSymbol);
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

    /// <summary>
    /// A vendor's body, sent (<c>ProviderRequest.Post</c>, <c>Put</c>, <c>Patch</c>) or read (<c>ProviderReply.Read</c>, or
    /// the 2xx's body <c>SendAsync&lt;T&gt;</c> reads): a record class of the vendor's, or <c>Unit</c> for nothing read, the
    /// rule the client holds again before a send.
    /// </summary>
    private static void OnBody(OperationAnalysisContext context, INamedTypeSymbol client)
    {
        var method = ((IInvocationOperation)context.Operation).TargetMethod;
        var owner = method.ContainingType.OriginalDefinition;
        var body = owner.ToDisplayString() switch
        {
            ProviderRequest when method.Name is "Post" or "Put" or "Patch" && method.TypeArguments.Length == 1 => method.TypeArguments[0],
            ProviderReply when method.Name == "Read" => method.TypeArguments[0],
            // The overload with a read of the action's own reads its bodies with Read: what it answers needn't be one.
            _ when SymbolEqualityComparer.Default.Equals(owner, client) && method.Name == "SendAsync" && method.Parameters.Length == 3 => method.TypeArguments[0],
            _ => null,
        };
        if (body is not null && body.ToDisplayString() != VendorBodies.Unit && body is not INamedTypeSymbol { IsRecord: true, TypeKind: TypeKind.Class })
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.VendorBody, context.Operation.Syntax.GetLocation(), $"{method.ContainingType.Name}.{method.Name}",
                body.ToDisplayString()));
        }
    }

    /// <summary>A key sent: only by a keyed action, and never one made where it's sent.</summary>
    private static void OnKey(OperationAnalysisContext context)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (!SendsKey(invocation))
        {
            return;
        }
        var caller = Caller(context.ContainingSymbol);
        var named = $"{caller?.ContainingType?.Name}.{caller?.Name}";
        if (Repeats(caller) == Safely)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.KeyUnneeded, invocation.Syntax.GetLocation(), named));
        }
        var made = invocation.Arguments.SelectMany(a => a.Value.DescendantsAndSelf()).OfType<IInvocationOperation>()
            .FirstOrDefault(i => Fresh(i.TargetMethod));
        if (made is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.KeyFresh, invocation.Syntax.GetLocation(), named,
                $"{made.TargetMethod.ContainingType.Name}.{made.TargetMethod.Name}"));
        }
    }

    /// <summary>A keyed action whose body, its lambdas and local functions included, sends no key.</summary>
    private static void OnKeyed(OperationBlockAnalysisContext context)
    {
        if (context.OwningSymbol is not IMethodSymbol action || Repeats(action) != ByKey
            || action.Locations.FirstOrDefault() is not { IsInSource: true } location || Known.IsLeveeGenerated(location.SourceTree))
        {
            return;
        }
        if (!context.OperationBlocks.SelectMany(b => b.DescendantsAndSelf()).OfType<IInvocationOperation>().Any(SendsKey))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.KeyMissing, location, $"{action.ContainingType?.Name}.{action.Name}"));
        }
    }

    private static bool SendsKey(IInvocationOperation invocation) =>
        invocation.TargetMethod.Name == WithKey && invocation.TargetMethod.ContainingType.ToDisplayString() == ProviderRequest;

    /// <summary>How <paramref name="method"/> is declared to repeat (a value of <c>Levee.Http.Repeats</c>), or null when it isn't an action.</summary>
    private static int? Repeats(ISymbol? method) =>
        method?.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == ActionAttribute) is { ConstructorArguments.Length: 2 } action
            && action.ConstructorArguments[1].Value is int repeats
            ? repeats
            : null;

    /// <summary>The member a caller's name is taken from: a lambda's or local function's is the member it's written in.</summary>
    private static ISymbol? Caller(ISymbol? symbol)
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

    /// <summary>What sends HTTP in a compilation, and what it's held to there.</summary>
    private sealed class Http(Compilation compilation)
    {
        /// <summary>What sends HTTP, and every type derived from it: a client or the invoker under it, and the BCL's older clients.</summary>
        private readonly ImmutableArray<INamedTypeSymbol> _senders = Resolve(compilation, "System.Net.Http.HttpMessageInvoker", "System.Net.WebClient", "System.Net.WebRequest");

        /// <summary>What hands out a sender, and every type that implements it.</summary>
        private readonly ImmutableArray<INamedTypeSymbol> _factories = Resolve(compilation,
            "System.Net.Http.IHttpClientFactory", "System.Net.Http.IHttpMessageHandlerFactory", "Microsoft.Extensions.Http.ITypedHttpClientFactory`1");

        private readonly System.Collections.Concurrent.ConcurrentDictionary<INamedTypeSymbol, bool> _sends = new(SymbolEqualityComparer.Default);

        private static ImmutableArray<INamedTypeSymbol> Resolve(Compilation compilation, params string[] names) =>
            [.. names.Select(compilation.GetTypeByMetadataName).OfType<INamedTypeSymbol>()];

        /// <summary>
        /// A sender used: made, called (its own members, an extension over one, a static member of one), or handed back by a call,
        /// a property or a field. Setting a property of the client a provider's registration configures is configuring it.
        /// </summary>
        public void OnUsed(OperationAnalysisContext context, Role role)
        {
            var used = context.Operation switch
            {
                IObjectCreationOperation { Type: INamedTypeSymbol type } when Sends(type) => $"new {type.Name}",
                IInvocationOperation i => Member(i.TargetMethod, i.TargetMethod.ReturnType),
                IMethodReferenceOperation m => Member(m.Method, m.Method.ReturnType),
                IPropertyReferenceOperation p when !Configures(p) => Member(p.Property, p.Property.Type),
                IFieldReferenceOperation f => Member(f.Field, f.Field.Type),
                IEventReferenceOperation e => Member(e.Event, e.Event.Type),
                _ => null,
            };
            if (used is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.RawHttp, context.Operation.Syntax.GetLocation(), used, role));
            }
        }

        /// <summary>A member of a sender's, an extension over one, or one that hands one back: named as its owner's.</summary>
        private string? Member(ISymbol member, ITypeSymbol result)
        {
            var declared = member is IMethodSymbol method ? method.ReducedFrom ?? method : member;
            var over = declared is IMethodSymbol { IsExtensionMethod: true, Parameters.Length: > 0 } extension ? extension.Parameters[0].Type : null;
            return Sends(declared.ContainingType) || (over is not null && Held(over) is not null) || Held(result) is not null
                ? $"{declared.ContainingType.Name}.{declared.Name}"
                : null;
        }

        /// <summary>
        /// A sender held: a field, a property, a method's or a constructor's parameter, or what a method hands back, of a
        /// sender's type or wrapping one. A lambda's parameter isn't held: what it's handed is used where it's used.
        /// </summary>
        public void OnHeld(SymbolAnalysisContext context, Role role)
        {
            var type = (INamedTypeSymbol)context.Symbol;
            var methods = type.GetMembers().OfType<IMethodSymbol>().Where(m => m.MethodKind is MethodKind.Ordinary or MethodKind.Constructor && !m.IsImplicitlyDeclared).ToList();
            var held = methods.SelectMany(m => m.Parameters).Select(p => ((ISymbol)p, p.Type))
                .Concat(methods.Where(m => m.MethodKind == MethodKind.Ordinary).Select(m => ((ISymbol)m, m.ReturnType)))
                .Concat(type.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsImplicitlyDeclared).Select(f => ((ISymbol)f, f.Type)))
                .Concat(type.GetMembers().OfType<IPropertySymbol>().Select(p => ((ISymbol)p, p.Type)));
            foreach (var (symbol, heldType) in held)
            {
                if (Held(heldType) is { } raw && symbol.Locations.FirstOrDefault() is { IsInSource: true } location && !Known.IsLeveeGenerated(location.SourceTree))
                {
                    context.ReportDiagnostic(Diagnostic.Create(Descriptors.RawHttp, location, $"{type.Name}.{symbol.Name}, a {raw.Name},", role));
                }
            }
        }

        /// <summary>
        /// A sender, or a type wrapping one (<c>Lazy&lt;T&gt;</c>, an array). A delegate holds only what it hands back: one that
        /// takes a client (a registration's <c>Action&lt;HttpClient&gt;</c>) is given one, and keeps none.
        /// </summary>
        private INamedTypeSymbol? Held(ITypeSymbol type) => type switch
        {
            INamedTypeSymbol named when Sends(named) => named,
            INamedTypeSymbol { TypeKind: TypeKind.Delegate, DelegateInvokeMethod: { } invoke } => invoke.Parameters
                .Where(p => p.RefKind is RefKind.Out or RefKind.Ref).Select(p => p.Type).Prepend(invoke.ReturnType)
                .Select(Held).FirstOrDefault(r => r is not null),
            INamedTypeSymbol { IsGenericType: true } generic => generic.TypeArguments.Select(Held).FirstOrDefault(r => r is not null),
            IArrayTypeSymbol array => Held(array.ElementType),
            _ => null,
        };

        /// <summary>A type that sends HTTP or hands out what does: derived from a sender, or implementing a factory of them.</summary>
        private bool Sends(INamedTypeSymbol? type) => type is not null && _sends.GetOrAdd(type, t =>
        {
            for (var at = t; at is not null; at = at.BaseType)
            {
                if (_senders.Contains(at.OriginalDefinition, SymbolEqualityComparer.Default))
                {
                    return true;
                }
            }
            return t.AllInterfaces.Prepend(t).Any(i => _factories.Contains(i.OriginalDefinition, SymbolEqualityComparer.Default));
        });
    }
}
