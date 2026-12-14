using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// The front half of a user's consent is Levee's. LEVEE250: an authorization request written by hand, its query text or its
/// keys handed to what builds an outbound request (a redirect, a <c>Uri</c>, a query builder). LEVEE251: a PKCE verifier of the
/// app's own handed to <c>AuthorizationCode&lt;T&gt;.ConsentAsync</c>. LEVEE252: an <c>OAuthConsentCallback</c> made anywhere
/// but the mapping that checked its browser.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ConsentAnalyzer : DiagnosticAnalyzer
{
    private const string Callback = "Levee.OAuthConsentCallback";
    private const string Consents = "Levee.Http.AuthorizationCode`1";

    private static readonly string[] QueryText = ["response_type=code", "code_challenge="];

    private static readonly ImmutableHashSet<string> QueryKeys = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, "response_type", "code_challenge", "code_challenge_method");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Descriptors.AuthorizeByHand, Descriptors.VerifierByHand, Descriptors.CallbackByHand);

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

    /// <summary>What builds an outbound request, and whether it writes a query's keys as well as its text.</summary>
    private static (IEnumerable<IOperation> Written, bool Keys)? Sink(IOperation operation) => operation switch
    {
        IInvocationOperation call when call.TargetMethod.Name.StartsWith("Redirect", StringComparison.Ordinal) => (call.Arguments.Select(a => a.Value), false),
        IInvocationOperation call when (call.TargetMethod.ContainingType.Name, call.TargetMethod.Name) is ("QueryHelpers", "AddQueryString")
            or ("QueryString", "Create") or ("QueryBuilder", "Add") or ("KeyValuePair", "Create") => (call.Arguments.Select(a => a.Value), true),
        IObjectCreationOperation made when made.Type?.ToDisplayString() is "System.Uri" or "System.UriBuilder" =>
            (made.Arguments.Select(a => a.Value), false),
        IObjectCreationOperation made when made.Type is INamedTypeSymbol { Name: "KeyValuePair" or "QueryBuilder" } =>
            (made.Arguments.Select(a => a.Value).Concat(made.Initializer is { } init ? [init] : []), true),
        ISimpleAssignmentOperation set when set.Target is IPropertyReferenceOperation { Property.Name: "Query" or "Location" } => ([set.Value], false),
        _ => null,
    };

    private static void OnSink(OperationAnalysisContext context)
    {
        if (Sink(context.Operation) is not var (written, keys))
        {
            return;
        }
        foreach (var text in written.SelectMany(Texts))
        {
            var found = QueryText.FirstOrDefault(q => text.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                ?? (keys && QueryKeys.Contains(text) ? text : null);
            if (found is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.AuthorizeByHand, context.Operation.Syntax.GetLocation(), Where(context.ContainingSymbol), found));
                return;
            }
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

    private static string Where(ISymbol? symbol) => symbol switch
    {
        IMethodSymbol { MethodKind: MethodKind.AnonymousFunction or MethodKind.LocalFunction } inner => Where(inner.ContainingSymbol),
        { ContainingType: { } type } => $"{type.Name}.{symbol.Name}",
        _ => symbol?.Name ?? "This code",
    };
}
