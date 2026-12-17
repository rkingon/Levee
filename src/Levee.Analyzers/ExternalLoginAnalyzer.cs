using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE280: a Host that serves Levee.Identity and adds an external sign-in scheme declares external logins. Without the
/// declaration no page offers the scheme, so the Host refuses to start; the build says so where it can see the scheme added.
/// A scheme added only as the app runs, out of the build's sight, is still the start's to refuse.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ExternalLoginAnalyzer : DiagnosticAnalyzer
{
    private const string SignInMethods = "Levee.Identity.SignInMethods";
    private const string Builder = "Microsoft.AspNetCore.Authentication.AuthenticationBuilder";
    private const string RemoteOptions = "Microsoft.AspNetCore.Authentication.RemoteAuthenticationOptions";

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
            var added = new ConcurrentBag<(Location At, string Call)>();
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
                else if (c.Operation is IInvocationOperation && AddsExternal(method, builder, remote))
                {
                    added.Add((c.Operation.Syntax.GetLocation(), method.Name));
                }
            }), OperationKind.Invocation, OperationKind.MethodReference);
            start.RegisterCompilationEndAction(end =>
            {
                if (Volatile.Read(ref declared) == 1)
                {
                    return;
                }
                foreach (var (at, call) in added)
                {
                    end.ReportDiagnostic(Diagnostic.Create(Descriptors.ExternalSchemeUndeclared, at, call));
                }
            });
        });
    }

    /// <summary>
    /// A registration of a scheme that signs in at another site: a method on the authentication builder answering it, whose
    /// options (its own, or an overload's of the same name) are a remote handler's. A cookie's or a bearer token's isn't one.
    /// </summary>
    private static bool AddsExternal(IMethodSymbol method, INamedTypeSymbol builder, INamedTypeSymbol remote) =>
        SymbolEqualityComparer.Default.Equals(method.ReturnType, builder)
        && (method.Name == "AddRemoteScheme"
            || method.ContainingType.GetMembers(method.Name).OfType<IMethodSymbol>()
                .Any(m => m.TypeParameters.Any(t => t.ConstraintTypes.Any(c => Remote(c, remote))) || m.Parameters.Any(p => Configures(p.Type, remote))));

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
