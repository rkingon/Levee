using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE039: a setting read by name (the configuration's indexer, a section's value, <c>GetValue</c>, <c>Bind</c>,
/// <c>GetConnectionString</c>, a provider's <c>TryGet</c>, an environment variable) anywhere but where the app composes: an
/// <c>[AdapterSetup]</c>, and in a Composition, Host or Tool its entry point and the methods that take what it composes with
/// (a builder, the service collection). A lambda there composes too (it configures, or makes a service), but one that answers
/// a request (mapped as an endpoint, a middleware, or taking the request) runs long after, and is held like any other code.
/// A Web, a Client and a Projection have no settings records to read from (a Web and a Client compose without a generated
/// registration, and a Projection's would be bound only where a Composition references it), so they're left out; tests build the configuration they compose with. Setting a value (<c>configuration["Key"] = ...</c>) reads nothing.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ConfigurationAnalyzer : DiagnosticAnalyzer
{
    private const string Configuration = "Microsoft.Extensions.Configuration.IConfiguration";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.SettingByName);

    public override void Initialize(AnalysisContext context)
    {
        // A file of the app's own marked generated is still the app's: Levee's own output and .NET's generators are left out by path.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var role = Roles.Of(start.Options);
            if (role is Role.None or Role.Web or Role.Client or Role.Projection || Roles.IsTest(role))
            {
                return;
            }
            start.RegisterOperationAction(c =>
            {
                if (!Known.IsFrameworkGenerated(c.Operation.Syntax.SyntaxTree))
                {
                    Known.Unless(c, () => OnRead(c, role));
                }
            }, OperationKind.Invocation, OperationKind.PropertyReference, OperationKind.MethodReference);
        });
    }

    private static void OnRead(OperationAnalysisContext context, Role role)
    {
        if (!Reads(context.Operation, out _) || Outer(context.Operation) || FilterParameters(Root(context.Operation), context.ContainingSymbol)
            || Composing(context.Operation, context.ContainingSymbol, role) is not { } where)
        {
            return;
        }
        // The core reaches no environment at all, which LEVEE012 says.
        if (Roles.IsInner(role) && context.Operation switch
            {
                IInvocationOperation i => Environmental(i.TargetMethod),
                IMethodReferenceOperation m => Environmental(m.Method),
                _ => false,
            })
        {
            return;
        }
        var path = Path(context.Operation);
        // A value's key ends in its member; a section read whole (Bind, Get) is the record's section itself.
        var shape = IsValue(context.Operation) && path is { } read && read.LastIndexOf(':') is var at and > 0
            ? $"[Settings(\"{read.Substring(0, at)}\")] internal sealed record <YourSettings>(<YourType> {Member(read.Substring(at + 1))})"
            : path is { Length: > 0 } section && !IsValue(context.Operation)
                ? $"[Settings(\"{section}\")] internal sealed record <YourSettings>(<YourType> <YourSetting>)"
                : "[Settings(\"<YourSection>\")] internal sealed record <YourSettings>(<YourType> <YourSetting>)";
        var shown = context.Operation.Syntax.ToString();
        context.ReportDiagnostic(Diagnostic.Create(Descriptors.SettingByName, context.Operation.Syntax.GetLocation(),
            context.ContainingSymbol.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat), shown.Length > 80 ? shown.Substring(0, 77) + "..." : shown, where, shape));
    }

    /// <summary>Why this place may not read one, or null where the app composes.</summary>
    private static string? Composing(IOperation operation, ISymbol member, Role role)
    {
        if (role is not (Role.Adapter or Role.Composition or Role.Host or Role.HostPart or Role.Tool))
        {
            return $"in a {role} project, which composes nothing";
        }
        // A request's callback, wherever it's written, runs once the app serves.
        for (var at = operation.Parent; at is not null; at = at.Parent)
        {
            if (at is IAnonymousFunctionOperation lambda && Serves(lambda))
            {
                return "in a callback that runs once the app is serving, not as it composes";
            }
        }
        while (member is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction or MethodKind.LocalFunction } && member.ContainingSymbol is { } outer)
        {
            member = outer;
        }
        return role == Role.Adapter
            ? member.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "Levee.AdapterSetupAttribute")
                ? null
                : "outside an [AdapterSetup], in an adapter's code that runs once the app has started"
            : member is IMethodSymbol method && (IsEntry(method) || method.Parameters.Any(p => ComposesWith(p.Type)))
                ? null
                : "outside the entry point and the methods that take what the app composes with (a builder, the service collection, Levee's options)";
    }

    private static bool IsEntry(IMethodSymbol method) =>
        method.Name == "<Main>$" || (method.IsStatic && method.Name == "Main" && method.MethodKind == MethodKind.Ordinary);

    /// <summary>
    /// What an app composes with: the service collection, a builder (the host's, the web host's, a client's, Oxbow's), and Levee's
    /// options, its modules' among them, configured inside the call that composes the app.
    /// </summary>
    private static bool ComposesWith(ITypeSymbol type) =>
        type.ToDisplayString() is "Microsoft.Extensions.DependencyInjection.IServiceCollection" or "Levee.LeveeOptions"
        || type.Name.EndsWith("Builder", StringComparison.Ordinal) || type.AllInterfaces.Any(i => i.Name.EndsWith("Builder", StringComparison.Ordinal))
        || Derives(type, "Levee.LeveeModuleOptions");

    private static bool Derives(ITypeSymbol type, string name)
    {
        for (var at = type.BaseType; at is not null; at = at.BaseType)
        {
            if (at.ToDisplayString() == name)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// A lambda that answers a request: it takes one, or it's handed to what maps endpoints or middleware (MapGet, Use). A
    /// configuring callback or a service's factory runs as the app composes or first resolves.
    /// </summary>
    private static bool Serves(IAnonymousFunctionOperation lambda)
    {
        if (lambda.Symbol.Parameters.Any(p => p.Type.Name is "HttpContext" or "HttpRequest"))
        {
            return true;
        }
        IOperation? at = lambda.Parent;
        while (at is IDelegateCreationOperation or IConversionOperation or IArgumentOperation)
        {
            at = at.Parent;
        }
        return at is IInvocationOperation call
            && (call.Instance?.Type ?? (call.TargetMethod.IsExtensionMethod ? call.TargetMethod.Parameters.FirstOrDefault()?.Type : null)) is { } receiver
            && new[] { receiver }.Concat(receiver.AllInterfaces).Any(t => t.ToDisplayString() is "Microsoft.AspNetCore.Routing.IEndpointRouteBuilder"
                or "Microsoft.AspNetCore.Builder.IApplicationBuilder");
    }

    /// <summary>The configuration's own reads beyond its interface: the binder's, the extensions', the root's dump.</summary>
    private static readonly string[] Readers =
    [
        "Microsoft.Extensions.Configuration.ConfigurationBinder", "Microsoft.Extensions.Configuration.ConfigurationExtensions",
        "Microsoft.Extensions.Configuration.ConfigurationRootExtensions",
    ];

    /// <summary>A read of the configuration, or of the environment, and what it's read from.</summary>
    private static bool Reads(IOperation operation, out IOperation? source)
    {
        source = null;
        switch (operation)
        {
            // A method group of one is a read wherever it's called.
            case IMethodReferenceOperation reference when Environmental(reference.Method) || Readers.Contains(reference.Method.ContainingType.ToDisplayString()):
                return true;
            case IInvocationOperation invocation when Environmental(invocation.TargetMethod):
                return true;
            case IInvocationOperation invocation when invocation.TargetMethod.Name == "TryGet"
                && invocation.TargetMethod.ContainingType.AllInterfaces.Append(invocation.TargetMethod.ContainingType)
                    .Any(i => i.ToDisplayString() == "Microsoft.Extensions.Configuration.IConfigurationProvider"):
                source = invocation.Instance;
                return true;
            case IPropertyReferenceOperation property when IsConfiguration(property.Property.ContainingType)
                && (property.Property.IsIndexer || property.Property.Name == "Value")
                && !(property.Parent is ISimpleAssignmentOperation assignment && assignment.Target == property):
                source = property.Instance;
                return true;
            case IInvocationOperation invocation when Readers.Contains(invocation.TargetMethod.ContainingType.ToDisplayString())
                && invocation.TargetMethod.Parameters.FirstOrDefault()?.Type is INamedTypeSymbol first && IsConfiguration(first):
                source = invocation.Arguments.FirstOrDefault()?.Value;
                return true;
            case IInvocationOperation invocation when invocation.Instance is not null && IsConfiguration(invocation.TargetMethod.ContainingType)
                && invocation.TargetMethod.Name is "GetSection" or "GetChildren" or "GetRequiredSection":
                source = invocation.Instance;
                return true;
            default:
                return false;
        }
    }

    // One read reported once: GetSection("Acme").Value is one, at its outermost part.
    private static bool Outer(IOperation operation)
    {
        var at = operation;
        for (var parent = operation.Parent; parent is not null; at = parent, parent = parent.Parent)
        {
            if (parent is IConversionOperation or IArgumentOperation)
            {
                continue;
            }
            return Reads(parent, out var source) && source is not null && Unwrapped(source) == Unwrapped(at);
        }
        return false;
    }

    private static IOperation Unwrapped(IOperation operation) =>
        operation is IConversionOperation conversion ? Unwrapped(conversion.Operand) : operation is IArgumentOperation argument ? Unwrapped(argument.Value) : operation;

    private static bool IsValue(IOperation operation) =>
        operation is IPropertyReferenceOperation || operation is IInvocationOperation { TargetMethod.Name: "GetValue" or "GetConnectionString" or "GetEnvironmentVariable" };

    /// <summary>The key a read names, where every part of it is constant: Acme:Key for configuration.GetSection("Acme")["Key"].</summary>
    private static string? Path(IOperation? operation)
    {
        static string? Constant(IOperation? argument) => argument?.ConstantValue is { HasValue: true, Value: string text } ? text : null;
        static string? Join(string? left, string? right) => left is null || right is null ? null : left.Length == 0 ? right : $"{left}:{right}";
        return operation switch
        {
            IPropertyReferenceOperation { Property.IsIndexer: true } indexer => Join(Path(indexer.Instance), Constant(indexer.Arguments.FirstOrDefault()?.Value)),
            IPropertyReferenceOperation { Property.Name: "Value" } value when IsConfiguration(value.Property.ContainingType) => Path(value.Instance),
            IInvocationOperation { TargetMethod.Name: "GetEnvironmentVariable" } environment =>
                Constant(environment.Arguments.FirstOrDefault()?.Value)?.Replace("__", ":"),
            IInvocationOperation { TargetMethod.Name: "GetConnectionString" } connection =>
                Join(Path(connection.Arguments.FirstOrDefault()?.Value), Join("ConnectionStrings", Constant(connection.Arguments.ElementAtOrDefault(1)?.Value))),
            IInvocationOperation { TargetMethod.Name: "GetSection" or "GetRequiredSection" or "GetValue" } named => named.TargetMethod.IsExtensionMethod
                ? Join(Path(named.Arguments.FirstOrDefault()?.Value), Constant(named.Arguments.ElementAtOrDefault(1)?.Value))
                : Join(Path(named.Instance), Constant(named.Arguments.FirstOrDefault()?.Value)),
            IInvocationOperation other when other.TargetMethod.IsExtensionMethod => Path(other.Arguments.FirstOrDefault()?.Value),
            IConversionOperation conversion => Path(conversion.Operand),
            IArgumentOperation argument => Path(argument.Value),
            // Where the configuration itself comes from (a parameter, builder.Configuration): the root of every key.
            { Type: INamedTypeSymbol type } when IsConfiguration(type) => "",
            _ => null,
        };
    }

    /// <summary>The configuration a read starts from: its section's, its value's or its binder's source, followed back.</summary>
    private static IOperation? Root(IOperation? operation) => operation switch
    {
        IPropertyReferenceOperation { Instance: { } instance } property when IsConfiguration(property.Property.ContainingType) => Root(instance),
        IInvocationOperation { Instance: { } instance } invocation when IsConfiguration(invocation.TargetMethod.ContainingType) => Root(instance),
        IInvocationOperation { TargetMethod.IsExtensionMethod: true } extension when Readers.Contains(extension.TargetMethod.ContainingType.ToDisplayString())
            => Root(extension.Arguments.FirstOrDefault()?.Value),
        IConversionOperation conversion => Root(conversion.Operand),
        IArgumentOperation argument => Root(argument.Value),
        _ => operation,
    };

    private const string FeatureManagement = "Microsoft.FeatureManagement";

    /// <summary>
    /// A feature filter's own parameters, from its feature's definition rather than any setting of the app's: the evaluation
    /// context's <c>Parameters</c> in the method that implements the filter's <c>EvaluateAsync</c>, or the configuration a
    /// filter's <c>BindParameters</c> is handed. Each matched by the interface member it implements, whatever it's named.
    /// </summary>
    private static bool FilterParameters(IOperation? root, ISymbol member)
    {
        while (member is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction or MethodKind.LocalFunction } && member.ContainingSymbol is { } outer)
        {
            member = outer;
        }
        if (member is not IMethodSymbol method)
        {
            return false;
        }
        return root switch
        {
            IPropertyReferenceOperation { Property.Name: "Parameters", Instance: IParameterReferenceOperation { Parameter.Ordinal: 0 } context }
                when context.Parameter.Type.ToDisplayString() == $"{FeatureManagement}.FeatureFilterEvaluationContext" && SymbolEqualityComparer.Default.Equals(context.Parameter.ContainingSymbol, method)
                => Implements(method, "EvaluateAsync", i => i.ToDisplayString() == $"{FeatureManagement}.IFeatureFilter"
                    || i.OriginalDefinition.ToDisplayString() == $"{FeatureManagement}.IContextualFeatureFilter<TContext>"),
            IParameterReferenceOperation { Parameter.Ordinal: 0 } parameters when SymbolEqualityComparer.Default.Equals(parameters.Parameter.ContainingSymbol, method)
                => Implements(method, "BindParameters", i => i.ToDisplayString() == $"{FeatureManagement}.IFilterParametersBinder"),
            _ => false,
        };
    }

    private static bool Implements(IMethodSymbol method, string name, Func<INamedTypeSymbol, bool> isInterface) =>
        method.ContainingType.AllInterfaces.Where(isInterface).SelectMany(i => i.GetMembers(name))
            .Any(m => SymbolEqualityComparer.Default.Equals(method.ContainingType.FindImplementationForInterfaceMember(m), method));

    private static bool Environmental(IMethodSymbol method) =>
        method.ContainingType.ToDisplayString() == "System.Environment" && method.Name is "GetEnvironmentVariable" or "GetEnvironmentVariables" or "ExpandEnvironmentVariables";

    // A key that's no C# name (api-key) is the developer's to name.
    private static string Member(string key) =>
        key.Length > 0 && char.ToUpperInvariant(key[0]) + key.Substring(1) is var name && Microsoft.CodeAnalysis.CSharp.SyntaxFacts.IsValidIdentifier(name) ? name : "<YourSetting>";

    private static bool IsConfiguration(INamedTypeSymbol type) =>
        type.ToDisplayString() == Configuration || type.AllInterfaces.Any(i => i.ToDisplayString() == Configuration);
}
