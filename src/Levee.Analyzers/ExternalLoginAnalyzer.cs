using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE280: a Host that serves Levee.Identity and adds an external sign-in scheme declares external logins. Without the
/// declaration no page offers the scheme, so the Host refuses to start; the build says so where it can see the scheme added,
/// by ASP.NET Core's own registrations. A scheme added only as the app runs, or by a helper of its own, is still the start's to
/// refuse.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ExternalLoginAnalyzer : DiagnosticAnalyzer
{
    private const string SignInMethods = "Levee.Identity.SignInMethods";
    private const string Builder = "Microsoft.AspNetCore.Authentication.AuthenticationBuilder";
    private const string RemoteOptions = "Microsoft.AspNetCore.Authentication.RemoteAuthenticationOptions";
    private const string Authentication = "Microsoft.AspNetCore.Authentication";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.ExternalSchemeUndeclared);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (Roles.Of(start.Options) != Role.Host || !Roles.UsesLevee(start.Compilation)
                || start.Compilation.GetTypeByMetadataName(SignInMethods) is not { } methods
                || start.Compilation.GetTypeByMetadataName(Builder) is not { } builder
                || start.Compilation.GetTypeByMetadataName(RemoteOptions) is not { } remote)
            {
                return;
            }
            var declared = 0;
            var added = new ConcurrentBag<(Location At, string Name, string Call)>();
            start.RegisterOperationAction(c => Known.Unless(c, () =>
            {
                var method = c.Operation switch
                {
                    IInvocationOperation call => call.TargetMethod,
                    IMethodReferenceOperation reference => reference.Method,
                    _ => null,
                };
                if (method is null)
                {
                    return;
                }
                if (method.Name == "ExternalLogins" && SymbolEqualityComparer.Default.Equals(method.ContainingType, methods))
                {
                    Interlocked.Exchange(ref declared, 1);
                }
                else if (c.Operation is IInvocationOperation call && AddsExternal(method, builder, remote) && Offered(call))
                {
                    added.Add((c.Operation.Syntax.GetLocation(), method.Name, Written(call)));
                }
            }), OperationKind.Invocation, OperationKind.MethodReference);
            start.RegisterCompilationEndAction(end =>
            {
                if (Volatile.Read(ref declared) == 1)
                {
                    return;
                }
                foreach (var (at, name, call) in added)
                {
                    end.ReportDiagnostic(Diagnostic.Create(Descriptors.ExternalSchemeUndeclared, at, name, call));
                }
            });
        });
    }

    /// <summary>
    /// A registration of a scheme that signs in at another site, by ASP.NET Core's own authentication packages: a method on the
    /// authentication builder answering it, whose options (its own, or an overload's of the same name) are a remote handler's.
    /// A cookie's or a bearer token's isn't one. Only those packages' registrations are known to add the scheme, each overload
    /// naming no display name giving its handler's: a helper of the app's or a vendor's may add none, which the start judges.
    /// </summary>
    private static bool AddsExternal(IMethodSymbol method, INamedTypeSymbol builder, INamedTypeSymbol remote) =>
        SymbolEqualityComparer.Default.Equals(method.ReturnType, builder)
        && method.ContainingAssembly?.Name is { } package
        && (package == Authentication || package.StartsWith(Authentication + ".", StringComparison.Ordinal))
        && (method.Name == "AddRemoteScheme"
            || method.ContainingType.GetMembers(method.Name).OfType<IMethodSymbol>()
                .Any(m => m.TypeParameters.Any(t => t.ConstraintTypes.Any(c => Remote(c, remote))) || m.Parameters.Any(p => Configures(p.Type, remote))));

    /// <summary>
    /// Whether the start would offer the scheme <paramref name="call"/> adds (<see cref="OfferedSchemes"/>): by the display name
    /// it's given, where the call names one as a constant. An overload naming none gives its handler's default, every remote
    /// handler's a name (Google's "Google"); one given as the app runs is the start's to judge, never the build's.
    /// </summary>
    private static bool Offered(IInvocationOperation call) =>
        call.Arguments.FirstOrDefault(a => a.Parameter?.Name == "displayName") is not { } display
        || display.Value.ConstantValue is { HasValue: true, Value: var name } && OfferedSchemes.Offers(name as string);

    /// <summary>
    /// <paramref name="call"/> as the Fix moves it onto sign-in's authentication: its type arguments and each argument it was
    /// given, a constant (the scheme's name, its display name) as written, the rest the app's own to fill in.
    /// </summary>
    private static string Written(IInvocationOperation call)
    {
        var method = call.TargetMethod;
        var types = method.IsGenericMethod && call.Syntax is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name: GenericNameSyntax } }
            ? "<" + string.Join(", ", method.TypeArguments.Select(t => t.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat))) + ">"
            : "";
        var given = call.Arguments
            .Where(a => a.ArgumentKind == ArgumentKind.Explicit && !(method.IsExtensionMethod && a.Parameter?.Ordinal == 0))
            .OrderBy(a => a.Parameter?.Ordinal ?? 0)
            .Select(a => a.Value.ConstantValue is { HasValue: true } ? a.Value.Syntax.ToString() : $"<Your{Pascal(a.Parameter?.Name ?? "argument")}>");
        return $"{method.Name}{types}({string.Join(", ", given)})";
    }

    private static string Pascal(string name) => name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name.Substring(1);

    private static bool Configures(ITypeSymbol type, INamedTypeSymbol remote) =>
        type is INamedTypeSymbol { Name: "Action", TypeArguments.Length: 1 } action && action.TypeArguments[0] is var options && (Remote(options, remote)
            || options is ITypeParameterSymbol parameter && parameter.ConstraintTypes.Any(c => Remote(c, remote)));

    private static bool Remote(ITypeSymbol type, INamedTypeSymbol remote)
    {
        for (var at = type as INamedTypeSymbol; at is not null; at = at.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(at, remote))
            {
                return true;
            }
        }
        return false;
    }
}
