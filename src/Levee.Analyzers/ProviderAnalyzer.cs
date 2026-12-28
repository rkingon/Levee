using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE023: a vendor is called only through its typed provider client. In an Adapter or Infrastructure project nothing
/// holds or uses a type that sends HTTP, but a provider's registration setting its client's properties (in a Web, LEVEE012:
/// nothing does, but the LeveeClient's registration setting its client's); a
/// <c>ProviderClient&lt;T&gt;</c> sends only from one of the declared actions of a <c>T</c> it names (a type parameter
/// names none), the compiler naming the action; no two actions share a method's or an action's name; a keyed action (or one
/// done once, sent with its read of whether it landed) sends a request that carries its key, written in the send and made of
/// what it was handed, a send id among it, and no other action sends one; an action declared to read makes no DELETE; and a vendor's
/// body is a record class of the vendor's written as an object (<see cref="VendorBodies"/>).
/// </summary>
/// <remarks>
/// Held by the type, not by how a value of it was come by: whatever makes, hands over, keeps or calls a sender is the same
/// sender, so a way in nobody listed (a client the container hands back, an older client injected) is held all the same.
/// A keyed request and its key are held by how they're written, not followed: the request built in the send, its key made
/// of the action's parameters, taken by value and never written in the action, so each is what it was handed. What a caller
/// passes the send id is held where it's passed (<see cref="SendIdAnalyzer"/>).
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ProviderAnalyzer : DiagnosticAnalyzer
{
    private const string ProviderClient = "Levee.Http.ProviderClient`1";
    private const string ProviderRequest = "Levee.Http.ProviderRequest";
    private const string ProviderPart = "Levee.Http.ProviderPart";
    private const string ProviderReply = "Levee.Http.ProviderReply";
    private const string ProviderEvent = "Levee.Http.ProviderEvent";
    private const string Registration = "Levee.Http.LeveeProviderServiceCollectionExtensions";
    private const string ActionAttribute = "Levee.Http.ProviderActionAttribute";
    private const string WithKey = "WithIdempotencyKey";

    // Levee.Http.Acts' values; ByKey and Once are the two held to a key.
    private const int Reads = 0;
    private const int ByKey = 2;
    private const int Once = 3;

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Descriptors.RawHttp, Descriptors.WebIo, Descriptors.UndeclaredAction, Descriptors.ActionTwice, Descriptors.VendorBody, Descriptors.VendorForm,
            Descriptors.VendorReadTransient, Descriptors.VendorEventTransient, Descriptors.KeyMissing, Descriptors.OnceUnprobed,
            Descriptors.KeyDiscarded, Descriptors.KeyUnneeded, Descriptors.KeyPlacedTwice, Descriptors.KeyFresh, Descriptors.KeyRewritten, Descriptors.KeyShared, Descriptors.KeyCulture,
            Descriptors.KeyUnmarked, Descriptors.DeleteReads, Descriptors.TransportKept, Descriptors.SdkKeyMissing, Descriptors.SdkOnce, Descriptors.SdkReadTransient,
            Descriptors.RefreshByHand, Descriptors.CodeByHand);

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
            if (role is Role.Adapter or Role.Infrastructure or Role.Web)
            {
                var http = new Http(start.Compilation);
                start.RegisterOperationAction(c => Known.Unless(c, () => http.OnUsed(c, role)),
                    OperationKind.ObjectCreation, OperationKind.Invocation, OperationKind.MethodReference, OperationKind.PropertyReference,
                    OperationKind.FieldReference, OperationKind.EventReference);
                start.RegisterSymbolAction(c => http.OnHeld(c, role), SymbolKind.NamedType);
                start.RegisterOperationAction(c => Known.Unless(c, () => http.OnInitialized(c, role)), OperationKind.FieldInitializer, OperationKind.PropertyInitializer);
                start.RegisterOperationAction(c => Known.Unless(c, () => http.OnReturned(c)), OperationKind.Return);
            }
            if (start.Compilation.GetTypeByMetadataName(ProviderClient) is { } client)
            {
                start.RegisterOperationAction(c => Known.Unless(c, () => OnSend(c, client)), OperationKind.Invocation, OperationKind.MethodReference);
                start.RegisterOperationAction(c => Known.Unless(c, () => OnBody(c, client)), OperationKind.Invocation);
                var sdkCalls = new SdkCalls();
                start.RegisterOperationAction(c => Known.Unless(c, () => OnReadTransient(c, client, sdkCalls)), OperationKind.Invocation);
                start.RegisterOperationAction(c => Known.Unless(c, () => sdkCalls.OnSend(c, client)), OperationKind.Invocation);
                start.RegisterCompilationEndAction(sdkCalls.Report);
                start.RegisterOperationAction(c => Known.Unless(c, () => OnKey(c, client)), OperationKind.Invocation);
                start.RegisterOperationAction(c => Known.Unless(c, () => OnKeyedSend(c, client)), OperationKind.Invocation);
                start.RegisterOperationAction(c => Known.Unless(c, () => OnDelete(c)), OperationKind.Invocation);
                start.RegisterSymbolAction(OnActions, SymbolKind.NamedType);
            }
        });
    }

    /// <summary>
    /// The client a provider's registration configures, set (<c>http =&gt; http.BaseAddress = ...</c>): a property of the
    /// parameter of the lambda handed to <c>AddLeveeProvider</c>'s <c>configure</c>. Anything else done with it (a call) is a use.
    /// </summary>
    private static bool Configures(IPropertyReferenceOperation property, Role role)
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
                    && (registration.TargetMethod.Name, registration.TargetMethod.ContainingType.ToDisplayString()) == (role == Role.Web
                        ? ("AddLeveeClient", "Levee.Client.LeveeClientServiceCollectionExtensions")
                        : ("AddLeveeProvider", Registration));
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
        if (method is null || !IsSend(method, client) || method.ContainingType.TypeArguments.FirstOrDefault() is not { } typed)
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
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.UndeclaredAction, context.Operation.Syntax.GetLocation(), where, typed.Name, method.Name));
        }
    }

    /// <summary>
    /// A vendor's body, sent (<c>ProviderRequest.Post</c>, <c>Put</c>, <c>Patch</c>, <c>Delete</c>, <c>PostForm</c>, a
    /// multipart's <c>ProviderPart.Json</c>) or read
    /// (<c>ProviderReply.Read</c>, or the 2xx's body <c>SendAsync&lt;T&gt;</c> reads): a record class of the vendor's, or
    /// <c>Unit</c> for nothing read, and a form's every member one value; the rules the client holds again before a send.
    /// </summary>
    private static void OnBody(OperationAnalysisContext context, INamedTypeSymbol client)
    {
        var method = ((IInvocationOperation)context.Operation).TargetMethod;
        var owner = method.ContainingType.OriginalDefinition;
        var body = owner.ToDisplayString() switch
        {
            ProviderRequest when method.Name is "Post" or "Put" or "Patch" or "Delete" or "PostForm" && method.TypeArguments.Length == 1 => method.TypeArguments[0],
            ProviderReply when method.Name == "Read" => method.TypeArguments[0],
            ProviderPart when method.Name == "Json" => method.TypeArguments[0],
            ProviderEvent when method.Name == "Read" => method.TypeArguments[0],
            // Each event read as the record it names; the overload with a read of its own maps them to what it answers.
            ProviderReply when method.Name == "Events" && method.Parameters.Length == 0 => method.TypeArguments[0],
            // The overloads with a read of the action's own read their bodies with Read: what they answer needn't be one.
            _ when IsSend(method, client) && (ReadsRecord(method) || StreamsRecord(method)) => method.TypeArguments[0],
            _ => null,
        };
        if (body is not null && !VendorBodies.Admits(body.ToDisplayString(), body is INamedTypeSymbol { IsRecord: true, TypeKind: TypeKind.Class },
            VendorBodies.Root(body.GetAttributes().Any(a => Derives(a.AttributeClass, "System.Text.Json.Serialization.JsonConverterAttribute")),
                body.SpecialType == SpecialType.System_Collections_IEnumerable || body.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable))))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.VendorBody, context.Operation.Syntax.GetLocation(), $"{method.ContainingType.Name}.{method.Name}",
                body.ToDisplayString()));
        }
        else if (method.Name == "PostForm" && body is INamedTypeSymbol form && NotForm(form) is { } member)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.VendorForm, context.Operation.Syntax.GetLocation(), form.Name, member.Name,
                (member is IPropertySymbol property ? property.Type : ((IFieldSymbol)member).Type).ToDisplayString()));
        }
        else if (method.Name == "PostForm" && owner.ToDisplayString() == ProviderRequest && GrantType((IInvocationOperation)context.Operation) is { } grant)
        {
            var sender = Caller(context.ContainingSymbol);
            context.ReportDiagnostic(Diagnostic.Create(grant == "refresh_token" ? Descriptors.RefreshByHand : Descriptors.CodeByHand,
                context.Operation.Syntax.GetLocation(), $"{sender?.ContainingType?.Name}.{sender?.Name}"));
        }
    }

    /// <summary>
    /// The grant a form made in the send names, where it's one Levee makes: its <c>grant_type</c> member (by the wire's name,
    /// its own <c>[JsonPropertyName]</c> or the member's name in any case) given the constant <c>refresh_token</c> or
    /// <c>authorization_code</c>, as an argument of its constructor or in its initializer.
    /// </summary>
    private static string? GrantType(IInvocationOperation postForm)
    {
        if (Unwrapped(postForm.Arguments.FirstOrDefault(a => a.Parameter?.Name == "form")?.Value) is not IObjectCreationOperation made)
        {
            return null;
        }
        var values = made.Arguments.Where(a => a.Parameter is not null).Select(a => (Name: a.Parameter!.Name, Member: Positional(made, a.Parameter!), a.Value))
            .Concat(made.Initializer?.Initializers.OfType<ISimpleAssignmentOperation>()
                .Select(i => (Name: (i.Target as IMemberReferenceOperation)?.Member.Name ?? "", Member: (i.Target as IMemberReferenceOperation)?.Member, i.Value))
                ?? []);
        foreach (var (name, member, value) in values)
        {
            var wire = member?.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonPropertyNameAttribute")
                ?.ConstructorArguments.FirstOrDefault().Value as string;
            var named = wire ?? name.Replace("_", "");
            if ((wire == "grant_type" || (wire is null && string.Equals(named, "granttype", StringComparison.OrdinalIgnoreCase)))
                && value.ConstantValue is { HasValue: true, Value: "refresh_token" or "authorization_code" } constant)
            {
                return (string)constant.Value!;
            }
        }
        return null;

        // A positional record's parameter is its property's: the property carries any [JsonPropertyName] the wire reads.
        static ISymbol? Positional(IObjectCreationOperation made, IParameterSymbol parameter) =>
            made.Type?.GetMembers(parameter.Name).OfType<IPropertySymbol>().FirstOrDefault() is { } property
                && property.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonPropertyNameAttribute")
                ? property
                : parameter;
    }

    /// <summary>
    /// <c>Error.Unavailable(code, message)</c>, or <c>Error.Of(ErrorKind.Unavailable, ...)</c>, made in a read: whatever takes a
    /// <c>ProviderReply</c> (the lambda an action hands <c>SendAsync</c>, one kept in a local, a method or local function
    /// handed as a method group, a helper it calls with the reply). Levee answers what's transient before the read runs, so
    /// what it's handed is the vendor's answer, the same next time. A wait the vendor names (the overload with one) is held.
    /// An event's read (whatever takes a <c>ProviderEvent</c>) is held the same: a vendor breaking its stream off says so with
    /// <c>BrokeOff</c>, Levee's own code, which no operation declares.
    /// </summary>
    private static void OnReadTransient(OperationAnalysisContext context, INamedTypeSymbol client, SdkCalls sdkCalls)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var method = invocation.TargetMethod;
        if (method.ContainingType.ToDisplayString() != "Levee.Error"
            || !(method.Name == "Unavailable" && method.Parameters.Length == 2
                || method.Name == "Of" && Unwrapped(invocation.Arguments.FirstOrDefault()?.Value) is IFieldReferenceOperation
                    { Field: { Name: "Unavailable", ContainingType: var kind } } && kind.ToDisplayString() == "Levee.ErrorKind"))
        {
            return;
        }
        // The innermost read it's in says which: an event's read inside a reply's is the event's.
        string? read = null;
        var sdk = false;
        ISymbol? within = null;
        for (var at = invocation.Parent; at is not null && read is null && !sdk; at = at.Parent)
        {
            (read, sdk, within) = at switch
            {
                IAnonymousFunctionOperation lambda => (ReadOf(lambda.Symbol), SdkCall(lambda, client), within ?? lambda.Symbol),
                ILocalFunctionOperation local => (ReadOf(local.Symbol), false, within ?? local.Symbol),
                _ => ((string?)null, false, within),
            };
        }
        read ??= context.ContainingSymbol is IMethodSymbol containing ? ReadOf(containing) : null;
        var action = Caller(context.ContainingSymbol);
        var named = $"{action?.ContainingType?.Name}.{action?.Name}";
        if (read is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(read == ProviderEvent ? Descriptors.VendorEventTransient : Descriptors.VendorReadTransient,
                invocation.Syntax.GetLocation(), named));
        }
        else if (sdk)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.SdkReadTransient, invocation.Syntax.GetLocation(), named));
        }
        else
        {
            // A method or local function an SDK send may be handed as its call, which only the whole compilation can tell.
            sdkCalls.Unavailable(within ?? context.ContainingSymbol, invocation.Syntax.GetLocation(), named);
        }
    }

    /// <summary>Whether a lambda is an SDK send's call, written where it's handed to the send.</summary>
    private static bool SdkCall(IAnonymousFunctionOperation lambda, INamedTypeSymbol client) =>
        lambda.Parent is IDelegateCreationOperation { Parent: IArgumentOperation { Parameter.Name: "call", Parent: IInvocationOperation send } } && IsSend(send, client);

    /// <summary>
    /// The methods and local functions handed to an SDK send as its call (a method group), and each <c>Error.Unavailable</c>
    /// without a wait made in one: judged once the compilation is whole, since either may be seen first.
    /// </summary>
    private sealed class SdkCalls
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<ISymbol, byte> _handed = new(SymbolEqualityComparer.Default);
        private readonly System.Collections.Concurrent.ConcurrentQueue<(ISymbol Within, Location At, string Named)> _unavailable = new();

        public void Unavailable(ISymbol? within, Location at, string named)
        {
            if (within is not null)
            {
                _unavailable.Enqueue((within, at, named));
            }
        }

        public void OnSend(OperationAnalysisContext context, INamedTypeSymbol client)
        {
            var send = (IInvocationOperation)context.Operation;
            if (IsSend(send, client) && send.Arguments.FirstOrDefault(a => a.Parameter?.Name == "call")?.Value is IDelegateCreationOperation { Target: IMethodReferenceOperation handed })
            {
                _handed.TryAdd(handed.Method.OriginalDefinition, 0);
            }
        }

        public void Report(CompilationAnalysisContext context)
        {
            foreach (var (within, at, named) in _unavailable)
            {
                if (_handed.ContainsKey(within.OriginalDefinition))
                {
                    context.ReportDiagnostic(Diagnostic.Create(Descriptors.SdkReadTransient, at, named));
                }
            }
        }
    }

    private static string? ReadOf(IMethodSymbol method) =>
        method.Parameters.Select(p => p.Type.ToDisplayString()).FirstOrDefault(t => t is ProviderReply or ProviderEvent);

    /// <summary>
    /// The first member the wire writes of <paramref name="form"/> that a form can't hold as one value
    /// (<see cref="VendorBodies.FormValue"/>), or null. The wire writes a public property with a public getter, and any
    /// property or field marked <c>[JsonInclude]</c>, unless <c>[JsonIgnore]</c> says always (one ignored only when null or
    /// default is written otherwise); a base type's private members are its own.
    /// </summary>
    private static ISymbol? NotForm(INamedTypeSymbol form)
    {
        for (var at = form; at is not null; at = at.BaseType)
        {
            foreach (var member in at.GetMembers())
            {
                var (type, written) = member switch
                {
                    IPropertySymbol { IsStatic: false, IsIndexer: false } p => (p.Type, p.DeclaredAccessibility == Accessibility.Public
                        && p.GetMethod is { DeclaredAccessibility: Accessibility.Public } || Marked(p, "System.Text.Json.Serialization.JsonIncludeAttribute")),
                    IFieldSymbol { IsStatic: false, IsImplicitlyDeclared: false } f => (f.Type, Marked(f, "System.Text.Json.Serialization.JsonIncludeAttribute")),
                    _ => (null, false),
                };
                if (type is null || !written || IgnoredAlways(member) || (!SymbolEqualityComparer.Default.Equals(at, form) && member.DeclaredAccessibility == Accessibility.Private))
                {
                    continue;
                }
                var value = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : type;
                var converted = member.GetAttributes().Concat(value.GetAttributes()).Any(a => Derives(a.AttributeClass, "System.Text.Json.Serialization.JsonConverterAttribute"));
                var name = value.ContainingNamespace is { IsGlobalNamespace: false } ns ? $"{ns.ToDisplayString()}.{value.MetadataName}" : value.MetadataName;
                if (!VendorBodies.FormValue(name, value.TypeKind == TypeKind.Enum, converted))
                {
                    return member;
                }
            }
        }
        return null;
    }

    private static bool Marked(ISymbol member, string attribute) => member.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == attribute);

    /// <summary><c>[JsonIgnore]</c> as written: always, unless its <c>Condition</c> names another (<c>JsonIgnoreCondition.Always</c> is 1).</summary>
    private static bool IgnoredAlways(ISymbol member) =>
        member.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonIgnoreAttribute") is { } ignore
        && (ignore.NamedArguments.FirstOrDefault(n => n.Key == "Condition").Value.Value is not int condition || condition == 1);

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
    /// A key put on a request: only by a keyed action, only on the request it sends, written in the send, in the key
    /// language (<see cref="Refused"/>), and reading a parameter marked <c>[SendId]</c>. Each is held by what the code is where it's written, not by where
    /// a value came from, so there's no way round it the rule doesn't see.
    /// </summary>
    private static void OnKey(OperationAnalysisContext context, INamedTypeSymbol client)
    {
        var invocation = (IInvocationOperation)context.Operation;
        // An SDK's call is keyed by the key its send is handed, which the SDK is handed too.
        var sdk = IsSend(invocation, client) && invocation.TargetMethod.Parameters.Any(p => p.Name == "call");
        if (!sdk && !PutsKey(invocation))
        {
            return;
        }
        var keyed = sdk ? invocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "key")?.Value : invocation.Arguments.FirstOrDefault()?.Value;
        if (sdk && keyed is null)
        {
            return;
        }
        var caller = Caller(context.ContainingSymbol);
        var named = $"{caller?.ContainingType?.Name}.{caller?.Name}";
        var unneeded = Acts(caller) is { } acts && acts is not (ByKey or Once);
        if (unneeded)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.KeyUnneeded, invocation.Syntax.GetLocation(), named, ActionName(caller)));
        }
        // A call the compiler couldn't bind (a type argument it can't infer) is its error alone: what it sends isn't known.
        else if (!sdk && Sent(invocation, client) is null && Into(invocation) is not IInvalidOperation)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.KeyDiscarded, invocation.Syntax.GetLocation(), named, "<yourClient>",
                invocation.Arguments.FirstOrDefault()?.Value.Syntax.ToString() ?? "<yourSendId>"));
        }
        if (keyed is not { } key)
        {
            return;
        }
        var read = key.DescendantsAndSelf().OfType<IParameterReferenceOperation>()
            .Where(p => SymbolEqualityComparer.Default.Equals(p.Parameter.ContainingSymbol, caller))
            .GroupBy(p => p.Parameter, SymbolEqualityComparer.Default).Select(g => g.First()).ToList();
        if (Refused(key, caller) is var (part, why))
        {
            var (owner, member) = part switch
            {
                IPropertyReferenceOperation { Property: { ContainingType.TypeKind: not TypeKind.Interface } property } => (property.ContainingType.Name, property.Name),
                IFieldReferenceOperation { Field: { ContainingType.TypeKind: not TypeKind.Interface } field } => (field.ContainingType.Name, field.Name),
                _ => ("<YourRequest>", "<YourKey>"),
            };
            context.ReportDiagnostic(Diagnostic.Create(why, part.Syntax.GetLocation(), named, part.Syntax.ToString(), owner, member));
        }
        // Held by the mark, which crosses compilations: the port's caller can't be seen from here, only told what it carries.
        else if (!unneeded && !read.Any(p => SendIdAnalyzer.Holds(p.Parameter)))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.KeyUnmarked, key.Syntax.GetLocation(), named, key.Syntax.ToString(),
                read.Select(p => $"[SendId] {p.Parameter.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)} {p.Parameter.Name}").FirstOrDefault()
                    ?? "[SendId] string <yourSendId>"));
        }
        var body = Body(invocation);
        foreach (var parameter in read)
        {
            var how = parameter.Parameter.RefKind != RefKind.None ? $"takes by {parameter.Parameter.RefKind.ToString().ToLowerInvariant()}"
                : Writes(body, parameter.Parameter, caller) ? "writes" : null;
            if (how is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.KeyRewritten, parameter.Syntax.GetLocation(), named, parameter.Parameter.Name, how));
            }
        }
    }

    /// <summary>The whole body a key is written in: its member's, lambdas and local functions in it included.</summary>
    internal static IOperation Body(IOperation operation)
    {
        while (operation.Parent is { } parent)
        {
            operation = parent;
        }
        return operation;
    }

    /// <summary>
    /// Whether <paramref name="body"/> writes <paramref name="parameter"/> or a member of it anywhere, as written: an
    /// assignment of any kind, <c>++</c> or <c>--</c>, a deconstruction, an argument passed by <c>ref</c> or <c>out</c>, or a
    /// <c>ref</c> taken to it (a ref local, a ref return), through which anything could. Where in the body doesn't matter:
    /// a key made of a parameter is the value it was handed only if nothing in the action can change it.
    /// </summary>
    internal static bool Writes(IOperation body, IParameterSymbol parameter, ISymbol? member)
    {
        foreach (var operation in body.DescendantsAndSelf())
        {
            var written = operation switch
            {
                ISimpleAssignmentOperation assignment => Of(assignment.Target, parameter) || (assignment.IsRef && Of(assignment.Value, parameter)),
                ICompoundAssignmentOperation compound => Of(compound.Target, parameter),
                ICoalesceAssignmentOperation coalesce => Of(coalesce.Target, parameter),
                IIncrementOrDecrementOperation step => Of(step.Target, parameter),
                IDeconstructionAssignmentOperation deconstruction => Targets(deconstruction.Target).Any(t => Of(t, parameter)),
                IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out } argument => Of(argument.Value, parameter),
                IVariableDeclaratorOperation { Symbol.RefKind: not RefKind.None, Initializer.Value: { } value } => Of(value, parameter),
                IReturnOperation { ReturnedValue: { } value } returned => ReturnsByRef(returned, member) && Of(value, parameter),
                _ => false,
            };
            if (written)
            {
                return true;
            }
        }
        return false;
    }

    private static IEnumerable<IOperation> Targets(IOperation target) => target switch
    {
        ITupleOperation tuple => tuple.Elements.SelectMany(Targets),
        IDeclarationExpressionOperation declaration => Targets(declaration.Expression),
        _ => [target],
    };

    /// <summary>Whether <paramref name="target"/> is <paramref name="parameter"/> or a member or element of it.</summary>
    private static bool Of(IOperation target, IParameterSymbol parameter) => target switch
    {
        IParameterReferenceOperation reference => SymbolEqualityComparer.Default.Equals(reference.Parameter, parameter),
        IConversionOperation conversion => Of(conversion.Operand, parameter),
        IMemberReferenceOperation { Instance: { } instance } => Of(instance, parameter),
        IArrayElementReferenceOperation element => Of(element.ArrayReference, parameter),
        _ => false,
    };

    /// <summary>Whether a return hands back a ref: its lambda's, its local function's, or else its member's.</summary>
    private static bool ReturnsByRef(IReturnOperation returned, ISymbol? member)
    {
        for (var at = returned.Parent; at is not null; at = at.Parent)
        {
            switch (at)
            {
                case IAnonymousFunctionOperation lambda:
                    return lambda.Symbol.RefKind != RefKind.None;
                case ILocalFunctionOperation local:
                    return local.Symbol.RefKind != RefKind.None;
            }
        }
        return member is IMethodSymbol { RefKind: not RefKind.None };
    }

    /// <summary>
    /// A keyed action's send of a request not written in it with its key: one kept, handed in or made elsewhere could be any. An
    /// action done once is keyed too, and sent with the read that says whether an earlier send landed.
    /// </summary>
    private static void OnKeyedSend(OperationAnalysisContext context, INamedTypeSymbol client)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (!IsSend(invocation, client) || Caller(context.ContainingSymbol) is not IMethodSymbol action || Acts(action) is not ((ByKey or Once) and var acts))
        {
            return;
        }
        var named = $"{action.ContainingType?.Name}.{action.Name}";
        var sender = invocation.Instance?.Syntax.ToString() ?? "<yourClient>";
        if (invocation.TargetMethod.Parameters.Any(p => p.Name == "call"))
        {
            if (acts == Once)
            {
                if (invocation.TargetMethod.Parameters.Any(p => p.Name == "landed"))
                {
                    return;
                }
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.SdkOnce, invocation.Syntax.GetLocation(), named, sender, ActionName(action)));
            }
            else if (!invocation.TargetMethod.Parameters.Any(p => p.Name == "key"))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.SdkKeyMissing, invocation.Syntax.GetLocation(), named, sender, ActionName(action)));
            }
            return;
        }
        if (invocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "request")?.Value is not { } request)
        {
            return;
        }
        if (!Carries(request))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.KeyMissing, invocation.Syntax.GetLocation(), named, sender, ActionName(action)));
        }
        if (acts == Once && !invocation.TargetMethod.Parameters.Any(p => p.Name == "landed"))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.OnceUnprobed, invocation.Syntax.GetLocation(), named, sender));
        }
    }

    /// <summary>A DELETE made in an action declared to change nothing: held where the request is made, so one kept in a local first is held too.</summary>
    private static void OnDelete(OperationAnalysisContext context)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (invocation.TargetMethod is { Name: "Delete", IsStatic: true } made && made.ContainingType.ToDisplayString() == ProviderRequest
            && Caller(context.ContainingSymbol) is { } action && Acts(action) == Reads)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.DeleteReads, invocation.Syntax.GetLocation(),
                $"{action.ContainingType?.Name}.{action.Name}", ActionName(action)));
        }
    }

    private static bool PutsKey(IInvocationOperation invocation) =>
        invocation.TargetMethod.Name == WithKey && invocation.TargetMethod.ContainingType.ToDisplayString() == ProviderRequest;

    private static bool IsSend(IInvocationOperation invocation, INamedTypeSymbol client) => IsSend(invocation.TargetMethod, client);

    /// <summary>
    /// A send that reads a 2xx's body as one of the vendor's records: it answers <c>Task&lt;Result&lt;T&gt;&gt;</c> of its own
    /// type argument, with no read of the action's own. A send of another shape (one whose answer is streamed) answers no record.
    /// </summary>
    private static bool ReadsRecord(IMethodSymbol method) =>
        method.TypeArguments.Length == 1 && !method.Parameters.Any(p => p.Name is "read" or "call")
        && method.ReturnType is INamedTypeSymbol { Name: "Task", TypeArguments.Length: 1 } task
        && task.TypeArguments[0] is INamedTypeSymbol { Name: "Result", TypeArguments.Length: 1 } result
        && SymbolEqualityComparer.Default.Equals(result.TypeArguments[0], method.TypeArguments[0]);

    /// <summary>
    /// A send whose 2xx is read as events, each one of the vendor's records: it answers <c>Task&lt;Result&lt;ProviderStream&lt;T&gt;&gt;&gt;</c>
    /// of its own type argument, with no read of the action's own.
    /// </summary>
    private static bool StreamsRecord(IMethodSymbol method) =>
        method.TypeArguments.Length == 1 && !method.Parameters.Any(p => p.Name == "read")
        && method.ReturnType is INamedTypeSymbol { Name: "Task", TypeArguments.Length: 1 } task
        && task.TypeArguments[0] is INamedTypeSymbol { Name: "Result", TypeArguments.Length: 1 } result
        && result.TypeArguments[0] is INamedTypeSymbol { TypeArguments.Length: 1 } stream
        && stream.OriginalDefinition.ToDisplayString() == "Levee.Http.ProviderStream<TEvent>"
        && SymbolEqualityComparer.Default.Equals(stream.TypeArguments[0], method.TypeArguments[0]);

    /// <summary>
    /// A send of the typed client's: a method of <c>ProviderClient&lt;T&gt;</c> whose action the compiler names (its
    /// <c>action</c> is <c>[CallerMemberName]</c>), by that and not by its name, so a send of another shape is held the same.
    /// </summary>
    private static bool IsSend(IMethodSymbol method, INamedTypeSymbol client) =>
        SymbolEqualityComparer.Default.Equals(method.ContainingType?.OriginalDefinition, client)
        && method.Parameters.Any(p => p.Name == "action"
            && p.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.CallerMemberNameAttribute"));

    /// <summary>Whether a request, as written, carries a key: a chain of <c>ProviderRequest</c>'s own calls with <c>WithIdempotencyKey</c> in it.</summary>
    private static bool Carries(IOperation request) => Unwrapped(request) switch
    {
        IInvocationOperation i when i.TargetMethod.ContainingType.ToDisplayString() == ProviderRequest =>
            i.TargetMethod.Name == WithKey || (i.Instance is { } instance && Carries(instance)),
        _ => false,
    };

    /// <summary>The send a keyed request goes straight into, through the rest of its own <c>With...</c> chain; null when it goes anywhere else.</summary>
    private static IInvocationOperation? Sent(IOperation request, INamedTypeSymbol client) =>
        Into(request) is IArgumentOperation { Parameter.Name: "request", Parent: IInvocationOperation send } && IsSend(send, client) ? send : null;

    /// <summary>What a request goes into past the rest of its own <c>With...</c> chain.</summary>
    private static IOperation? Into(IOperation request)
    {
        for (var at = request; at.Parent is { } parent; at = parent)
        {
            switch (parent)
            {
                case IConversionOperation:
                    continue;
                case IInvocationOperation chained when ReferenceEquals(chained.Instance, at) && chained.TargetMethod.ContainingType.ToDisplayString() == ProviderRequest:
                    continue;
                default:
                    return parent;
            }
        }
        return null;
    }

    /// <summary>
    /// The key language, every node of it judged by this one walk, so no shape nests a part the rule doesn't see. A key is a
    /// tree: its interior nodes are <c>+</c> on text and interpolation, each hole a key itself (aligned by a constant, never
    /// formatted); its leaves are constants and stored values of the action's own parameters. Each leaf is text the culture
    /// can't change (<see cref="Invariant"/>), since a key formatted one way on one worker and another on the next is a new
    /// act at the vendor. Null when the whole key is in the language; otherwise its first part that isn't, and why.
    /// </summary>
    private static (IOperation Part, DiagnosticDescriptor Why)? Refused(IOperation node, ISymbol? action) => node switch
    {
        IConversionOperation { OperatorMethod: null } conversion => Refused(conversion.Operand, action),
        IInterpolatedStringOperation text => text.Parts.Select(part => Part(part, action)).FirstOrDefault(refused => refused is not null),
        IBinaryOperation { OperatorKind: BinaryOperatorKind.Add, Type.SpecialType: SpecialType.System_String } joined =>
            Refused(joined.LeftOperand, action) ?? Refused(joined.RightOperand, action),
        _ => Leaf(node, action),
    };

    /// <summary>An interpolation's part: text, or a hole that's a key itself, aligned by a constant and given no format.</summary>
    private static (IOperation Part, DiagnosticDescriptor Why)? Part(IInterpolatedStringContentOperation part, ISymbol? action)
    {
        if (part is IInterpolatedStringTextOperation)
        {
            return null;
        }
        if (part is not IInterpolationOperation hole)
        {
            return (part, Descriptors.KeyFresh);
        }
        if (Refused(hole.Expression, action) is { } refused)
        {
            return refused;
        }
        if (hole.Alignment is { ConstantValue.HasValue: false } alignment)
        {
            return (alignment, Descriptors.KeyFresh);
        }
        return hole.FormatString is null ? null : (hole, Descriptors.KeyCulture);
    }

    /// <summary>
    /// A constant, or a stored value of the action's own parameter: the parameter (what the operation was asked, by way of the
    /// port), then members that keep what they were made with (<see cref="Stored"/>), each read through a type nothing can
    /// change once made (<see cref="Unchanging"/>), so no alias, override or getter can make it another each run. Anything
    /// rooted elsewhere (a local, a call, a field of the action's own class, a static) could be made where it's sent.
    /// </summary>
    private static (IOperation Part, DiagnosticDescriptor Why)? Leaf(IOperation leaf, ISymbol? action)
    {
        if (!leaf.ConstantValue.HasValue)
        {
            for (var at = leaf; ; )
            {
                var (instance, stored) = at switch
                {
                    IFieldReferenceOperation { Instance: { } owner } field => (owner, field.Field.IsReadOnly),
                    IPropertyReferenceOperation { Instance: { } owner, Arguments.Length: 0 } property => (owner, Stored(property.Property)),
                    IArrayElementReferenceOperation element => (element.ArrayReference, false),
                    IParameterReferenceOperation parameter when SymbolEqualityComparer.Default.Equals(parameter.Parameter.ContainingSymbol, action) => (null, true),
                    _ => (null, false),
                };
                if (instance is null)
                {
                    if (!stored)
                    {
                        return (at, Descriptors.KeyFresh);
                    }
                    break;
                }
                var owned = instance is IConversionOperation { OperatorMethod: null } cast ? cast.Operand : instance;
                if (Rooted(owned, action) && (!stored || owned.Type is not { } type || !Unchanging(type)))
                {
                    return (at, Descriptors.KeyShared);
                }
                at = owned;
            }
        }
        return leaf.Type is { } text && !Invariant(text) ? (leaf, Descriptors.KeyCulture) : null;
    }

    /// <summary>Whether a chain of member reads starts at the action's own parameter, so what fails along it is how it's read, not where it's from.</summary>
    private static bool Rooted(IOperation value, ISymbol? action) => value switch
    {
        IParameterReferenceOperation parameter => SymbolEqualityComparer.Default.Equals(parameter.Parameter.ContainingSymbol, action),
        IConversionOperation { OperatorMethod: null } conversion => Rooted(conversion.Operand, action),
        IMemberReferenceOperation { Instance: { } instance } => Rooted(instance, action),
        IArrayElementReferenceOperation element => Rooted(element.ArrayReference, action),
        _ => false,
    };

    /// <summary>
    /// Whether a property keeps what it was made with: get-only or <c>init</c>, never overridden as it's read (not virtual,
    /// abstract, or an override left open), and auto-implemented, its storage seen: a backing field in source read by a
    /// getter with no body (one that reads <c>field</c> may answer anything), or a getter the compiler wrote in metadata. A
    /// getter of anyone's (a fresh <c>Guid</c>, a private field a method changes) may answer
    /// another each read.
    /// </summary>
    private static bool Stored(IPropertySymbol property) =>
        property is { IsStatic: false, IsVirtual: false, IsAbstract: false, GetMethod: { } getter }
        && (property.SetMethod is null || property.SetMethod.IsInitOnly)
        && (!property.IsOverride || property.IsSealed)
        && (property.Locations.Any(l => l.IsInSource)
            ? property.ContainingType.GetMembers().OfType<IFieldSymbol>().Any(f => SymbolEqualityComparer.Default.Equals(f.AssociatedSymbol, property))
                && getter.DeclaringSyntaxReferences.All(r => r.GetSyntax() is not AccessorDeclarationSyntax accessor
                    || accessor is { Body: null, ExpressionBody: null })
            : getter.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.CompilerGeneratedAttribute"));

    /// <summary>
    /// Whether a value of <paramref name="type"/> is written the same under every culture: text, a <c>Guid</c>, a <c>bool</c>,
    /// a <c>char</c>, or an unsigned integer. A signed one isn't (Swedish writes −5 with U+2212, Persian with a direction
    /// mark), nor an enum, whose value no member names is written as such a number, nor a decimal, a float or a date.
    /// </summary>
    private static bool Invariant(ITypeSymbol type)
    {
        var value = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : type;
        return value.SpecialType is SpecialType.System_String or SpecialType.System_Boolean or SpecialType.System_Char
                or SpecialType.System_Byte or SpecialType.System_UInt16 or SpecialType.System_UInt32 or SpecialType.System_UInt64
            || value.ToDisplayString() == "System.Guid";
    }

    /// <summary>
    /// Whether nothing holding a <paramref name="type"/> can change what it reads, as written, its bases included. What a
    /// read-only member holds is judged where it's read through, so this needn't follow it.
    /// </summary>
    private static bool Unchanging(ITypeSymbol type)
    {
        if (type.IsValueType || type.SpecialType == SpecialType.System_String)
        {
            return true;
        }
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Class } named)
        {
            return false;
        }
        for (var at = named; at is not null && at.SpecialType != SpecialType.System_Object; at = at.BaseType)
        {
            foreach (var member in at.GetMembers())
            {
                var changes = member switch
                {
                    IFieldSymbol { IsStatic: false, IsConst: false } field => !field.IsReadOnly,
                    IPropertySymbol { IsStatic: false, SetMethod: { IsInitOnly: false } } => true,
                    _ => false,
                };
                if (changes)
                {
                    return false;
                }
            }
        }
        return true;
    }

    /// <summary>What <paramref name="method"/> does at the vendor (a value of <c>Levee.Http.Acts</c>), or null when it isn't an action.</summary>
    /// <summary>The name an action is declared by, [ProviderAction("name", ...)], for a fix that declares it again.</summary>
    private static string ActionName(ISymbol? method) =>
        method?.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == ActionAttribute)?.ConstructorArguments.FirstOrDefault().Value as string
            ?? "<your-action>";

    private static int? Acts(ISymbol? method) =>
        method?.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == ActionAttribute) is { ConstructorArguments.Length: 2 } action
            && action.ConstructorArguments[1].Value is int acts
            ? acts
            : null;

    /// <summary>The member a caller's name is taken from: a lambda's or local function's is the member it's written in.</summary>
    internal static ISymbol? Caller(ISymbol? symbol)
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
            var places = action.NamedArguments.Where(a => a.Key is "KeyHeader" or "KeyQuery" or "KeyMember" && a.Value.Value is not null).Select(a => a.Key).ToList();
            if (places.Count > 1 && action.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken) is { } declared)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.KeyPlacedTwice, declared.GetLocation(), $"{type.Name}.{method.Name}",
                    string.Join(" and ", places), name ?? "<your-action>"));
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
            var transport = context.Operation switch
            {
                IInvocationOperation i when IsTransport(i.TargetMethod) => i.TargetMethod,
                IMethodReferenceOperation m when IsTransport(m.Method) => m.Method,
                _ => null,
            };
            if (transport is not null)
            {
                if (context.Operation is not IInvocationOperation handed || !HandedOff(handed, context.ContainingSymbol))
                {
                    var caller = Caller(context.ContainingSymbol);
                    context.ReportDiagnostic(Diagnostic.Create(Descriptors.TransportKept, context.Operation.Syntax.GetLocation(),
                        $"{caller?.ContainingType?.Name}.{caller?.Name}", transport.ContainingType.TypeArguments.FirstOrDefault()?.Name ?? "<YourVendorClient>"));
                }
                return;
            }
            var used = context.Operation switch
            {
                IObjectCreationOperation { Type: INamedTypeSymbol type } when Sends(type) => $"new {type.Name}",
                IInvocationOperation i => Member(i.TargetMethod, i.TargetMethod.ReturnType),
                IMethodReferenceOperation m => Member(m.Method, m.Method.ReturnType),
                IPropertyReferenceOperation p when !Configures(p, role) && (Held(p.Property.Type) is null || !KeptTransport(p.Property, p.SemanticModel)) => Member(p.Property, p.Property.Type),
                IFieldReferenceOperation f when Held(f.Field.Type) is null || !KeptTransport(f.Field, f.SemanticModel) => Member(f.Field, f.Field.Type),
                IEventReferenceOperation e => Member(e.Event, e.Event.Type),
                _ => null,
            };
            if (used is not null)
            {
                context.ReportDiagnostic(Raw(role, context.Compilation, context.Operation.Syntax.GetLocation(), used));
            }
        }

        // A web reaches no vendor, so what it sends is its own I/O, not a provider client bypassed.
        private static Diagnostic Raw(Role role, Compilation compilation, Location location, string used) =>
            role == Role.Web ? Diagnostic.Create(Descriptors.WebIo, location, used, Descriptors.WebClientRegistration(compilation)) : Diagnostic.Create(Descriptors.RawHttp, location, used, role);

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
                // A vendor SDK's factory member hands back what it returns: what that may be is held where it's returned (OnReturned).
                if (symbol is IMethodSymbol method && ReturnsToVendor(method))
                {
                    continue;
                }
                // What it's initialized with decides it: the transport kept is LEVEE023 once, as the transport (OnInitialized).
                if (Initializer(symbol) is not null)
                {
                    continue;
                }
                if (Held(heldType) is { } raw && symbol.Locations.FirstOrDefault() is { IsInSource: true } location && !Known.IsLeveeGenerated(location.SourceTree))
                {
                    context.ReportDiagnostic(Raw(role, context.Compilation, location, Holding(type, symbol, raw)));
                }
            }
        }

        /// <summary>
        /// A field or property of a sender's type held by its initializer: refused as held unless what initializes it is the
        /// transport, which the transport's own use already refuses (OnUsed), so a kept transport is refused once.
        /// </summary>
        public void OnInitialized(OperationAnalysisContext context, Role role)
        {
            var (members, value) = context.Operation switch
            {
                IFieldInitializerOperation f => (f.InitializedFields.Cast<ISymbol>().Select(m => (m, ((IFieldSymbol)m).Type)), f.Value),
                IPropertyInitializerOperation p => (p.InitializedProperties.Cast<ISymbol>().Select(m => (m, ((IPropertySymbol)m).Type)), p.Value),
                _ => (Enumerable.Empty<(ISymbol, ITypeSymbol)>(), null),
            };
            if (IsTransportMade(value))
            {
                return;
            }
            foreach (var (member, heldType) in members)
            {
                if (Held(heldType) is { } raw && member.Locations.FirstOrDefault() is { IsInSource: true } location && !Known.IsLeveeGenerated(location.SourceTree))
                {
                    context.ReportDiagnostic(Raw(role, context.Compilation, location, Holding(member.ContainingType, member, raw)));
                }
            }
        }

        private static string Holding(INamedTypeSymbol type, ISymbol member, INamedTypeSymbol raw) =>
            $"{type.Name}.{member.Name}, {(raw.Name.StartsWith("Http", StringComparison.Ordinal) || "AEIOU".IndexOf(raw.Name[0]) >= 0 ? "an" : "a")} {raw.Name},";

        private static bool IsTransportMade(IOperation? value) => Unwrapped(value) is IInvocationOperation made && IsTransport(made.TargetMethod);

        /// <summary>What a field or property declared here is initialized with, as written: null for one with none.</summary>
        private static ExpressionSyntax? Initializer(ISymbol member) => member.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() switch
        {
            VariableDeclaratorSyntax { Initializer.Value: { } value } => value,
            PropertyDeclarationSyntax { Initializer.Value: { } value } => value,
            _ => null,
        };

        /// <summary>A field or property initialized with the transport, as <paramref name="model"/>'s tree declares it: its uses are the transport's, refused where it's made.</summary>
        private static bool KeptTransport(ISymbol member, SemanticModel? model) =>
            model is not null && Initializer(member) is { } value && value.SyntaxTree == model.SyntaxTree && IsTransportMade(model.GetOperation(value));

        /// <summary>
        /// What a vendor SDK's factory member returns is the transport, handed to the SDK as it's made: anything else (a value
        /// cast from what holds one, a local, null) would be an HttpClient of the adapter's own. What's made, called or read
        /// to be returned is held where it's used.
        /// </summary>
        public void OnReturned(OperationAnalysisContext context)
        {
            var returned = (IReturnOperation)context.Operation;
            if (context.ContainingSymbol is not IMethodSymbol method || !OwnReturn(returned) || !ReturnsToVendor(method) || returned.ReturnedValue is not { } value
                || value is IInvocationOperation or IObjectCreationOperation or IPropertyReferenceOperation or IFieldReferenceOperation or IParameterReferenceOperation)
            {
                return;
            }
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.TransportKept, value.Syntax.GetLocation(), $"{method.ContainingType.Name}.{method.Name}",
                "<YourVendorClient>"));
        }

        private static bool IsTransport(IMethodSymbol method) =>
            method.Name == "Transport" && method.ContainingType?.OriginalDefinition.ToDisplayString() == "Levee.Http.ProviderClient<TClient>";

        /// <summary>
        /// The transport handed straight to its vendor's SDK, as written: the argument of a vendor's parameter declared by value
        /// as exactly an <c>HttpClient</c> (an SDK's constructor), or the value returned by a member that overrides or implements
        /// a vendor's member returning exactly one (an SDK's HTTP client factory). Nothing between: no conversion, no local, no
        /// lambda, so no code of the adapter's holds it on the way.
        /// </summary>
        private bool HandedOff(IInvocationOperation transport, ISymbol containing) => transport.Parent switch
        {
            IArgumentOperation { Parameter: { RefKind: RefKind.None } parameter, Parent: IInvocationOperation or IObjectCreationOperation } =>
                IsClient(parameter.OriginalDefinition.Type) && Vendors(parameter.ContainingSymbol.ContainingAssembly),
            IReturnOperation returned => OwnReturn(returned) && containing is IMethodSymbol method && ReturnsToVendor(method),
            _ => false,
        };

        /// <summary>Whether a return is its member's own, not a lambda's or a local function's written in it.</summary>
        private static bool OwnReturn(IReturnOperation returned)
        {
            for (var at = returned.Parent; at is not null; at = at.Parent)
            {
                if (at is IAnonymousFunctionOperation or ILocalFunctionOperation)
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>Whether a member returns exactly an <c>HttpClient</c> for a vendor's member it overrides or implements.</summary>
        private bool ReturnsToVendor(IMethodSymbol method)
        {
            if (method.MethodKind is not (MethodKind.Ordinary or MethodKind.ExplicitInterfaceImplementation) || !IsClient(method.ReturnType))
            {
                return false;
            }
            for (var overridden = method.OverriddenMethod; overridden is not null; overridden = overridden.OverriddenMethod)
            {
                if (Vendors(overridden.ContainingAssembly) && IsClient(overridden.OriginalDefinition.ReturnType))
                {
                    return true;
                }
            }
            return method.ExplicitInterfaceImplementations.Concat(method.ContainingType.AllInterfaces.SelectMany(i => i.GetMembers().OfType<IMethodSymbol>())
                    .Where(m => SymbolEqualityComparer.Default.Equals(method.ContainingType.FindImplementationForInterfaceMember(m), method)))
                .Any(m => Vendors(m.ContainingAssembly) && IsClient(m.OriginalDefinition.ReturnType));
        }

        private bool IsClient(ITypeSymbol type) => _client is not null && SymbolEqualityComparer.Default.Equals(type, _client);

        private readonly INamedTypeSymbol? _client = compilation.GetTypeByMetadataName("System.Net.Http.HttpClient");

        /// <summary>
        /// Whether an assembly is a vendor's: referenced, not the app's (built with Levee, so it declares a role), not Levee's,
        /// and not .NET's own, whose members hold an HttpClient for anyone (a container, a lazy value, a collection).
        /// </summary>
        private bool Vendors(IAssemblySymbol? assembly) =>
            assembly is { Name: var name } && !SymbolEqualityComparer.Default.Equals(assembly, compilation.Assembly) && Roles.Of(assembly) == Role.None
            && !(name.StartsWith("Levee", StringComparison.Ordinal) || name.StartsWith("System", StringComparison.Ordinal) || name.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal)
                || name.StartsWith("Microsoft.AspNetCore.", StringComparison.Ordinal) || name is "netstandard" or "mscorlib");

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
