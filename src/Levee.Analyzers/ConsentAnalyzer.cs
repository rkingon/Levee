using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// The front half of a user's consent is Levee's. LEVEE250: an authorization request written by hand, its query text or its
/// keys handed to what builds an outbound request (a redirect, a <c>Uri</c>, a query builder). LEVEE251: a PKCE verifier of the
/// app's own handed to <c>AuthorizationCode&lt;T&gt;.ConsentAsync</c>. LEVEE252: an <c>OAuthConsentCallback</c> made anywhere
/// but the mapping that checked its browser. LEVEE253: a consent's begin and callback mapped apart, as before 0.18, which the
/// compiler names only as a call that doesn't bind.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ConsentAnalyzer : DiagnosticAnalyzer
{
    private const string Callback = "Levee.OAuthConsentCallback";
    private const string Consents = "Levee.Http.AuthorizationCode`1";

    private static readonly string[] QueryText = ["response_type=code", "code_challenge="];

    private static readonly ImmutableHashSet<string> QueryKeys = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, "response_type", "code_challenge", "code_challenge_method");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Descriptors.AuthorizeByHand, Descriptors.VerifierByHand, Descriptors.CallbackByHand, Descriptors.ConsentMappedApart, Descriptors.ConsentBegunApart);

    // The removed overloads' parameter names, which a call naming any other can't have been written against.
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
            start.RegisterOperationAction(c => Known.Unless(c, () => OnSink(c)), OperationKind.Invocation, OperationKind.ObjectCreation, OperationKind.SimpleAssignment);
            var referenced = new HashSet<string>(start.Compilation.ReferencedAssemblyNames.Select(a => a.Name), StringComparer.Ordinal);
            var (web, host) = (referenced.Contains("Levee.Web"), referenced.Contains("Levee.AspNetCore"));
            if (web || host)
            {
                var fix = Fix(web, host, referenced.Contains("Levee.Identity.Host"));
                start.RegisterSyntaxNodeAction(c => OnApart(c, web, host, fix), SyntaxKind.InvocationExpression);
            }
            if (start.Compilation.GetTypeByMetadataName(Consents) is { } consents)
            {
                start.RegisterOperationAction(c => Known.Unless(c, () => OnConsent(c, consents)), OperationKind.Invocation);
            }
            if (start.Compilation.GetTypeByMetadataName(Callback) is { } callback)
            {
                start.RegisterOperationAction(c => Known.Unless(c, () => OnCallback(c, callback)), OperationKind.ObjectCreation, OperationKind.With);
            }
        });
    }

    /// <summary>What builds an outbound request: the text it writes, and of that what it writes as a query's keys.</summary>
    private static (IEnumerable<IOperation> Written, IEnumerable<IOperation> Keys)? Sink(IOperation operation) => operation switch
    {
        IInvocationOperation call when call.TargetMethod.Name.StartsWith("Redirect", StringComparison.Ordinal) => (call.Arguments.Select(a => a.Value), []),
        IInvocationOperation call when (call.TargetMethod.ContainingType.Name, call.TargetMethod.Name) is ("QueryHelpers", "AddQueryString")
            or ("QueryString", "Create") or ("QueryBuilder", "Add") or ("KeyValuePair", "Create") => Query(Named(call.Arguments)),
        IObjectCreationOperation made when made.Type?.ToDisplayString() is "System.Uri" or "System.UriBuilder" =>
            (made.Arguments.Select(a => a.Value), []),
        // A builder's initializer is its Adds, each judged as its own call.
        IObjectCreationOperation made when made.Type is INamedTypeSymbol { Name: "KeyValuePair" or "QueryBuilder" } => Query(Named(made.Arguments)),
        ISimpleAssignmentOperation set when set.Target is IPropertyReferenceOperation { Property.Name: "Query" or "Location" } => ([set.Value], []),
        _ => null,
    };

    // A query builder encodes each value it's handed, so a value is whatever the app searches for ("code_challenge" in a docs
    // search), never the request's syntax: only what it writes as a name, or as the URL it starts from, is read.
    private static (IEnumerable<IOperation>, IEnumerable<IOperation>) Query(IEnumerable<IOperation> named) => (named, named);

    private static IEnumerable<IOperation> Named(IEnumerable<IArgumentOperation> arguments) =>
        arguments.Where(a => a.Parameter?.Name != "value").SelectMany(a => Names(a.Value));

    // A collection handed whole (a dictionary, a builder's initializer): its entries' names alone.
    private static IEnumerable<IOperation> Names(IOperation value) => value switch
    {
        IConversionOperation conversion => Names(conversion.Operand),
        IObjectCreationOperation made => Named(made.Arguments).Concat(made.Initializer is { } init ? init.Initializers.SelectMany(Entry) : []),
        _ => [value],
    };

    private static IEnumerable<IOperation> Entry(IOperation entry) => entry switch
    {
        IInvocationOperation add => Named(add.Arguments),
        ISimpleAssignmentOperation { Target: IPropertyReferenceOperation { Arguments: var index } } when index.Length > 0 => index.Select(a => a.Value),
        _ => [entry],
    };

    private static void OnSink(OperationAnalysisContext context)
    {
        if (Sink(context.Operation) is not var (written, keys))
        {
            return;
        }
        var found = written.SelectMany(Texts).SelectMany(text => QueryText.Where(q => text.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)).FirstOrDefault()
            ?? keys.SelectMany(Texts).FirstOrDefault(QueryKeys.Contains);
        if (found is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.AuthorizeByHand, context.Operation.Syntax.GetLocation(), Where(context.ContainingSymbol), found));
        }
    }

    /// <summary>The constant text an expression writes: its literals and interpolations' text, a local's initializer in the same body followed once.</summary>
    private static IEnumerable<string> Texts(IOperation value)
    {
        var body = value;
        while (body.Parent is { } up)
        {
            body = up;
        }
        foreach (var part in value.DescendantsAndSelf())
        {
            if (Constant(part) is { } text)
            {
                yield return text;
            }
            else if (part is ILocalReferenceOperation local)
            {
                var initial = body.Descendants().OfType<IVariableDeclaratorOperation>()
                    .FirstOrDefault(d => SymbolEqualityComparer.Default.Equals(d.Symbol, local.Local))?.Initializer?.Value;
                foreach (var held in initial?.DescendantsAndSelf().Select(Constant).OfType<string>() ?? [])
                {
                    yield return held;
                }
            }
        }
    }

    private static string? Constant(IOperation part) => part switch
    {
        ILiteralOperation { ConstantValue: { HasValue: true, Value: string text } } => text,
        IInterpolatedStringTextOperation { Text: ILiteralOperation { ConstantValue.Value: string text } } => text,
        _ => null,
    };

    private static void OnConsent(OperationAnalysisContext context, INamedTypeSymbol consents)
    {
        var call = (IInvocationOperation)context.Operation;
        if (call.TargetMethod.Name != "ConsentAsync" || !SymbolEqualityComparer.Default.Equals(call.TargetMethod.ContainingType.OriginalDefinition, consents)
            || call.Arguments.FirstOrDefault(a => a.Parameter?.Name == "codeVerifier") is not { ArgumentKind: ArgumentKind.Explicit } verifier
            || verifier.Value.ConstantValue is { HasValue: true, Value: null })
        {
            return;
        }
        context.ReportDiagnostic(Diagnostic.Create(Descriptors.VerifierByHand, call.Syntax.GetLocation(), Where(context.ContainingSymbol), verifier.Value.Syntax.ToString()));
    }

    private static void OnCallback(OperationAnalysisContext context, INamedTypeSymbol callback)
    {
        var made = context.Operation switch
        {
            IObjectCreationOperation creation => creation.Type,
            IWithOperation with => with.Type,
            _ => null,
        };
        if (SymbolEqualityComparer.Default.Equals(made, callback))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.CallbackByHand, context.Operation.Syntax.GetLocation(), Where(context.ContainingSymbol)));
        }
    }

    /// <summary>
    /// A call of a removed shape, however its receiver is spelled: <c>LeveeConsent.Begin(...)</c> where <c>LeveeConsent</c>
    /// (bare, under Levee.Web's or Levee.AspNetCore's namespace, or an alias of it) names nothing, or a <c>MapLeveeConsent(...)</c>
    /// that doesn't bind, on an endpoint builder or as the extension's static call, with the arguments the removed overloads
    /// took for the package referenced (a web's: the callback and its finish; a Host's: those and its caller, or its scheme and
    /// mapper) and none of the new call's. A new call written wrong (its page or its caller missing) is the compiler's.
    /// </summary>
    private static void OnApart(SyntaxNodeAnalysisContext context, bool web, bool host, string fix)
    {
        var call = (InvocationExpressionSyntax)context.Node;
        if (Known.IsLeveeGenerated(call.SyntaxTree) || call.Expression is not MemberAccessExpressionSyntax member)
        {
            return;
        }
        var model = context.SemanticModel;
        var ct = context.CancellationToken;
        if (member.Name.Identifier.ValueText == "Begin" && RemovedConsent(member.Expression, model, ct))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.ConsentBegunApart, call.GetLocation(), Where(context.ContainingSymbol), fix));
            return;
        }
        if (member.Name is not IdentifierNameSyntax { Identifier.ValueText: "MapLeveeConsent" } || model.GetSymbolInfo(call, ct).Symbol is not null)
        {
            return;
        }
        // The extension called as a static method takes its endpoints as its first parameter, by position or by name.
        var extensions = model.GetSymbolInfo(member.Expression, ct).Symbol as INamedTypeSymbol;
        if (extensions is not null
                ? extensions.Name != "LeveeConsentEndpointRouteBuilderExtensions" || !ConsentNamespaces.Contains(extensions.ContainingNamespace.ToDisplayString())
                : !Routes(model.GetTypeInfo(member.Expression, ct).Type))
        {
            return;
        }
        // The extension's class named is its package's: only that package's removed overloads are the call's.
        var (fromWeb, fromHost) = extensions?.ContainingNamespace.ToDisplayString() switch
        {
            "Levee.Web" => (true, false),
            "Levee.AspNetCore" => (false, true),
            _ => (web, host),
        };
        if (!Removed([.. call.ArgumentList.Arguments], extensions is not null, model, fromWeb, fromHost, ct))
        {
            return;
        }
        context.ReportDiagnostic(Diagnostic.Create(Descriptors.ConsentMappedApart, call.GetLocation(), Where(context.ContainingSymbol), fix));
    }

    /// <summary>
    /// The removed overloads' shape: the arguments bound to one of the overloads the package referenced held, as the compiler
    /// binds them (positional ones in order, named ones by name, each parameter once), the callback a string, its finish one
    /// that takes the callback (never the new call's begin, whose parameters are typed for binding).
    /// </summary>
    private static bool Removed(IReadOnlyList<ArgumentSyntax> arguments, bool extension, SemanticModel model, bool web, bool host, CancellationToken ct)
    {
        foreach (var overload in RemovedOverloads(web, host))
        {
            if (Bind(arguments, extension ? ["endpoints", .. overload] : overload) is not { } bound
                || (extension && !Routes(model.GetTypeInfo(bound["endpoints"], ct).Type))
                || model.GetTypeInfo(bound["callback"], ct).Type?.SpecialType is not (SpecialType.System_String or null))
            {
                continue;
            }
            if (bound["finish"] is ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters: var parameters }
                && !(parameters.Count == 1 && (parameters[0].Type is null || parameters[0].Type!.ToString().EndsWith("OAuthConsentCallback", StringComparison.Ordinal))))
            {
                continue;
            }
            // A scheme that's a path is the new call's callback, its begin before it: never the removed scheme.
            if (bound.TryGetValue("scheme", out var scheme)
                && model.GetConstantValue(scheme, ct) is { HasValue: true, Value: string path } && path.StartsWith("/", StringComparison.Ordinal))
            {
                continue;
            }
            return true;
        }
        return false;
    }

    /// <summary>
    /// The overloads 0.17.2 held, past their endpoints: Levee.Web's took the callback and its finish; Levee.AspNetCore's those
    /// and its caller, or its scheme and mapper. Where both are referenced and the call doesn't name its package's class, it's
    /// either package's but the scheme's, which the new web call's arity takes.
    /// </summary>
    private static IEnumerable<ImmutableArray<string>> RemovedOverloads(bool web, bool host)
    {
        if (web)
        {
            yield return ["callback", "finish"];
        }
        if (host)
        {
            yield return ["callback", "finish", "caller"];
        }
        if (host && !web)
        {
            yield return ["callback", "finish", "scheme", "caller"];
        }
    }

    /// <summary>
    /// <paramref name="arguments"/> bound to <paramref name="parameters"/> as the compiler binds a call: each positional one to
    /// the parameter at its place, each named one to its name, every parameter given once; null where they don't bind.
    /// </summary>
    private static Dictionary<string, ExpressionSyntax>? Bind(IReadOnlyList<ArgumentSyntax> arguments, ImmutableArray<string> parameters)
    {
        if (arguments.Count != parameters.Length)
        {
            return null;
        }
        var bound = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
        for (var i = 0; i < arguments.Count; i++)
        {
            var name = arguments[i].NameColon?.Name.Identifier.ValueText ?? parameters[i];
            if (!parameters.Contains(name) || bound.ContainsKey(name))
            {
                return null;
            }
            bound[name] = arguments[i].Expression;
        }
        return bound;
    }

    private static readonly ImmutableHashSet<string> ConsentNamespaces = ImmutableHashSet.Create(StringComparer.Ordinal, "Levee.Web", "Levee.AspNetCore");

    /// <summary>
    /// The removed <c>LeveeConsent</c> as written: a name that binds to nothing, alone or under a namespace that held it, or an
    /// alias naming it. An app's own type of that name binds, so it's never taken for the removed one.
    /// </summary>
    private static bool RemovedConsent(ExpressionSyntax receiver, SemanticModel model, CancellationToken ct) => receiver switch
    {
        IdentifierNameSyntax { Identifier.ValueText: "LeveeConsent" } => Unbound(receiver, model, ct),
        IdentifierNameSyntax alias => model.GetAliasInfo(alias, ct) is { Target: IErrorTypeSymbol { Name: "LeveeConsent" } },
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "LeveeConsent", Expression: var held } => Unbound(receiver, model, ct)
            && model.GetSymbolInfo(held, ct).Symbol is INamespaceSymbol ns && ConsentNamespaces.Contains(ns.ToDisplayString()),
        _ => false,
    };

    private static bool Unbound(ExpressionSyntax name, SemanticModel model, CancellationToken ct) =>
        model.GetSymbolInfo(name, ct) is { Symbol: null, CandidateSymbols.Length: 0 };

    private static bool Routes(ITypeSymbol? type) =>
        type is not null && (type.ToDisplayString() == RouteBuilder || type.AllInterfaces.Any(i => i.ToDisplayString() == RouteBuilder));

    private const string RouteBuilder = "Microsoft.AspNetCore.Routing.IEndpointRouteBuilder";

    /// <summary>The one call's arguments, past its form's path and before a Host's session: the begin, the callback and its finish.</summary>
    private const string Arguments = "(\"<your-form-path>\", (string <yourKey>) => new <YourConnect>(<yourKey>), \"<your-callback>\", callback => new <YourFinish>(callback)";

    /// <summary>The one call, as the package referenced writes it: a Host's after its finish names the session's scheme and mapper.</summary>
    private const string OneCall = "app.MapLeveeConsent<YourFormPage>" + Arguments;

    /// <summary>
    /// The one call as the package referenced takes it: a web's (Levee.Web) reads the web's session; a Host's (Levee.AspNetCore)
    /// names its session's scheme and mapper, Levee.Identity's where the Host serves it, else its own cookie's, its form the
    /// Host's own page or, where it has none, Levee's plain one.
    /// </summary>
    private static string Fix(bool web, bool host, bool identity)
    {
        var inWeb = OneCall + ")";
        var session = identity
            ? ", LeveeIdentitySession.Scheme, LeveeSignIn.Principal)"
            : ", \"<your-cookie-scheme>\", <YourCaller>)";
        var inHost = OneCall + session + ", or, where the Host has no page of its own for the form, Levee's plain one, app.MapLeveeConsent" + Arguments + session
            + (identity ? "" : ", the scheme of the Host's session cookie and what makes its ClaimsPrincipal the app's Principal (LeveeSignIn.Principal)");
        return (web, host) switch
        {
            (true, true) => $"in a web (Levee.Web), {inWeb}; in a Host (Levee.AspNetCore), {inHost}",
            (false, true) => inHost,
            _ => inWeb,
        };
    }

    private static string Where(ISymbol? symbol) => symbol switch
    {
        IMethodSymbol { MethodKind: MethodKind.AnonymousFunction or MethodKind.LocalFunction } inner => Where(inner.ContainingSymbol),
        { ContainingType: { } type } => $"{type.Name}.{symbol.Name}",
        _ => symbol?.Name ?? "This code",
    };
}
