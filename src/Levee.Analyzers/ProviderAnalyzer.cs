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
/// a request that carries its key, one it's handed rather than one it makes, and no other action sends one; and a vendor's
/// body is a record class of the vendor's written as an object (<see cref="VendorBodies"/>).
/// </summary>
/// <remarks>
/// Held by the type, not by how a value of it was come by: whatever makes, hands over, keeps or calls a sender is the same
/// sender, so a way in nobody listed (a client the container hands back, an older client injected) is held all the same.
/// A key and a request are followed through the method that sends them, through its locals and the request's own
/// <c>With...</c> calls; one handed in (a parameter, a field, what another method returns) isn't seen past where it came in,
/// and the client holds the rest before a send.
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

    // Levee.Http.Acts' ByKey.
    private const int ByKey = 2;

    /// <summary>What makes a value afresh each run (a new Guid, a random number): a key made of one is a new act at the vendor every time.</summary>
    private static bool Fresh(IMethodSymbol method) => method.ContainingType.ToDisplayString() switch
    {
        "System.Guid" => method.Name is "NewGuid" or "CreateVersion7",
        "System.Random" or "System.Security.Cryptography.RandomNumberGenerator" => true,
        _ => false,
    };

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Descriptors.RawHttp, Descriptors.UndeclaredAction, Descriptors.ActionTwice, Descriptors.VendorBody, Descriptors.KeyMissing,
            Descriptors.KeyDiscarded, Descriptors.KeyUnneeded, Descriptors.KeyFresh);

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
                start.RegisterOperationAction(c => Known.Unless(c, () => OnKeyedSend(c, client)), OperationKind.Invocation);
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
        if (body is not null && !VendorBodies.Admits(body.ToDisplayString(), body is INamedTypeSymbol { IsRecord: true, TypeKind: TypeKind.Class },
            VendorBodies.Root(body.GetAttributes().Any(a => Derives(a.AttributeClass, "System.Text.Json.Serialization.JsonConverterAttribute")),
                body.SpecialType == SpecialType.System_Collections_IEnumerable || body.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable))))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.VendorBody, context.Operation.Syntax.GetLocation(), $"{method.ContainingType.Name}.{method.Name}",
                body.ToDisplayString()));
        }
    }

    private static bool Derives(INamedTypeSymbol? type, string name)
    {
        for (var at = type; at is not null; at = at.BaseType)
        {
            if (at.ToDisplayString() == name)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// A key put on a request: kept (a <c>ProviderRequest</c> is never changed in place, so a dropped one sends nothing), put
    /// only by a keyed action, and never one made where it's sent, followed through the method's locals to where it came from.
    /// </summary>
    private static void OnKey(OperationAnalysisContext context)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (!PutsKey(invocation))
        {
            return;
        }
        var caller = Caller(context.ContainingSymbol);
        var named = $"{caller?.ContainingType?.Name}.{caller?.Name}";
        if (invocation.Parent is IExpressionStatementOperation or ISimpleAssignmentOperation { Target: IDiscardOperation })
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.KeyDiscarded, invocation.Syntax.GetLocation(), named));
        }
        if (Acts(caller) is { } acts && acts != ByKey)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.KeyUnneeded, invocation.Syntax.GetLocation(), named));
        }
        var root = Root(invocation);
        if (invocation.Arguments.Select(a => Made(a.Value, root, [])).FirstOrDefault(m => m is not null) is { } made)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.KeyFresh, invocation.Syntax.GetLocation(), named,
                $"{made.TargetMethod.ContainingType.Name}.{made.TargetMethod.Name}"));
        }
    }

    /// <summary>A keyed action's send, of a request that, followed back through the method, never had its key put on it.</summary>
    private static void OnKeyedSend(OperationAnalysisContext context, INamedTypeSymbol client)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (invocation.TargetMethod is not { Name: "SendAsync" } send || !SymbolEqualityComparer.Default.Equals(send.ContainingType.OriginalDefinition, client)
            || Caller(context.ContainingSymbol) is not IMethodSymbol action || Acts(action) != ByKey
            || invocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "request")?.Value is not { } request)
        {
            return;
        }
        if (Keyed(request, Root(invocation), []) == Followed.Never)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.KeyMissing, invocation.Syntax.GetLocation(), $"{action.ContainingType?.Name}.{action.Name}"));
        }
    }

    private static bool PutsKey(IInvocationOperation invocation) =>
        invocation.TargetMethod.Name == WithKey && invocation.TargetMethod.ContainingType.ToDisplayString() == ProviderRequest;

    /// <summary>What a value was followed back to: a key on it, never one, or somewhere this method doesn't show.</summary>
    private enum Followed
    {
        Keyed,
        Never,
        Unseen,
    }

    /// <summary>
    /// Whether <paramref name="request"/> carries a key, followed back through its <c>With...</c> calls, the locals it was kept
    /// in and either arm of a condition; a request made here (<c>ProviderRequest.Post</c>) and never keyed is
    /// <see cref="Followed.Never"/>, and one handed in is <see cref="Followed.Unseen"/>.
    /// </summary>
    private static Followed Keyed(IOperation request, IOperation root, HashSet<ILocalSymbol> seen) => Unwrapped(request) switch
    {
        IInvocationOperation i when i.TargetMethod.ContainingType.ToDisplayString() == ProviderRequest => i.TargetMethod switch
        {
            { Name: WithKey } => Followed.Keyed,
            { IsStatic: true } => Followed.Never,
            _ when i.Instance is not null => Keyed(i.Instance, root, seen),
            _ => Followed.Unseen,
        },
        // A local met again (request = request.WithHeader(...)) is the values it's already being followed through: no way of its own.
        ILocalReferenceOperation local => seen.Add(local.Local) ? Either([.. Assigned(local.Local, root).Select(v => Keyed(v, root, seen))]) : Followed.Never,
        IConditionalOperation { WhenFalse: { } otherwise } condition => Either([Keyed(condition.WhenTrue, root, seen), Keyed(otherwise, root, seen)]),
        _ => Followed.Unseen,
    };

    /// <summary>Keyed if any way here is, never only if every way is never: a key is refused only where it's surely missing.</summary>
    private static Followed Either(IReadOnlyList<Followed> ways) =>
        ways.Contains(Followed.Keyed) ? Followed.Keyed : ways.Count > 0 && ways.All(w => w == Followed.Never) ? Followed.Never : Followed.Unseen;

    /// <summary>A call that makes a value afresh each run, in <paramref name="value"/> or in what a local it reads was set to.</summary>
    private static IInvocationOperation? Made(IOperation value, IOperation root, HashSet<ILocalSymbol> seen)
    {
        foreach (var part in value.DescendantsAndSelf())
        {
            var made = part switch
            {
                IInvocationOperation i when Fresh(i.TargetMethod) => i,
                ILocalReferenceOperation local when seen.Add(local.Local) => Assigned(local.Local, root).Select(v => Made(v, root, seen)).FirstOrDefault(m => m is not null),
                _ => null,
            };
            if (made is not null)
            {
                return made;
            }
        }
        return null;
    }

    /// <summary>Every value <paramref name="local"/> is set to in the method: its initializer, and each assignment to it.</summary>
    private static IEnumerable<IOperation> Assigned(ILocalSymbol local, IOperation root) => root.DescendantsAndSelf().Select(o => o switch
    {
        IVariableDeclaratorOperation { Initializer.Value: { } value } declarator when SymbolEqualityComparer.Default.Equals(declarator.Symbol, local) => value,
        ISimpleAssignmentOperation { Target: ILocalReferenceOperation target, Value: var value } when SymbolEqualityComparer.Default.Equals(target.Local, local) => value,
        _ => null,
    }).OfType<IOperation>();

    /// <summary>The method's whole body an operation is in, its lambdas and local functions with it.</summary>
    private static IOperation Root(IOperation operation)
    {
        while (operation.Parent is { } parent)
        {
            operation = parent;
        }
        return operation;
    }

    /// <summary>What <paramref name="method"/> does at the vendor (a value of <c>Levee.Http.Acts</c>), or null when it isn't an action.</summary>
    private static int? Acts(ISymbol? method) =>
        method?.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == ActionAttribute) is { ConstructorArguments.Length: 2 } action
            && action.ConstructorArguments[1].Value is int acts
            ? acts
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
