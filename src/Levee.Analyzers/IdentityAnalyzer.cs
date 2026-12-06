using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE043: nothing that runs as an operation's handler, or under it, holds ASP.NET Core Identity's or OpenIddict's own
/// managers and stores. Sign-in is the Host's (<c>AddLeveeIdentity</c>): an operation sees only the principal made from the
/// token, and who belongs where is the scope's membership.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class IdentityAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.IdentityHeld);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var role = Roles.Of(start.Options);
            // What composes (Composition, a Host, a Tool) registers sign-in and sets up its store; a web signs in over the
            // provider's protocol. Everything else runs where an operation does, or under it.
            if (role == Role.None || Roles.IsTest(role) || !Roles.UsesLevee(start.Compilation)
                || !(Roles.IsInner(role) || role is Role.Adapter or Role.Infrastructure or Role.Projection))
            {
                return;
            }
            start.RegisterSymbolAction(OnHeld, SymbolKind.Method, SymbolKind.Property, SymbolKind.Field);
            start.RegisterOperationAction(c => Known.Unless(c, () => OnHeldLocally(c)), OperationKind.VariableDeclarator, OperationKind.AnonymousFunction,
                OperationKind.LocalFunction, OperationKind.ObjectCreation, OperationKind.TypeOf);
            start.RegisterOperationAction(c => Known.Unless(c, () => OnUsed(c)), OperationKind.Invocation, OperationKind.PropertyReference,
                OperationKind.MethodReference);
        });
    }

    private static void OnHeld(SymbolAnalysisContext context)
    {
        var symbol = context.Symbol;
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
        if (types.Select(Of).FirstOrDefault(t => t is not null) is { } held)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.IdentityHeld, location, $"{owner.Name}.{symbol.Name}", held.Name));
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
            ITypeOfOperation named => ($"typeof({named.TypeOperand.Name})", new[] { named.TypeOperand }),
            _ => ("", []),
        };
        if (context.ContainingSymbol.ContainingType is { } owner && types.Select(Of).FirstOrDefault(t => t is not null) is { } held)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.IdentityHeld, context.Operation.Syntax.GetLocation(), $"{owner.Name}: {name}", held.Name));
        }
    }

    /// <summary>
    /// One reached through what something else holds (<c>other.Users.FindByIdAsync(...)</c>), or resolved from a container by
    /// its type argument (<c>GetRequiredService&lt;UserManager&lt;IdentityUser&gt;&gt;()</c>).
    /// </summary>
    private static void OnUsed(OperationAnalysisContext context)
    {
        if (context.ContainingSymbol.ContainingType is not { } owner)
        {
            return;
        }
        if (context.Operation is IInvocationOperation { TargetMethod.TypeArguments: { Length: > 0 } arguments } resolved
            && arguments.Select(Of).FirstOrDefault(t => t is not null) is { } argument)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.IdentityHeld, context.Operation.Syntax.GetLocation(),
                $"{owner.Name}: {resolved.TargetMethod.Name}<{argument.Name}>", argument.Name));
            return;
        }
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
            IMemberReferenceOperation member => SymbolEqualityComparer.Default.Equals(member.Member.ContainingType, owner),
            _ => false,
        };
        if (!heldHere && Of(receiver?.Type) is { } reached)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.IdentityHeld, context.Operation.Syntax.GetLocation(), $"{owner.Name}: {receiver!.Syntax}", reached.Name));
        }
    }

    private static bool Signs(INamedTypeSymbol type) =>
        (type.ContainingNamespace?.ToDisplayString(), type.Name) is
            ("Microsoft.AspNetCore.Identity", "UserManager" or "SignInManager" or "RoleManager" or "IUserStore" or "IRoleStore")
            or ("OpenIddict.Abstractions", "IOpenIddictApplicationManager" or "IOpenIddictAuthorizationManager" or "IOpenIddictTokenManager"
                or "IOpenIddictScopeManager");

    /// <summary>Identity's or OpenIddict's own, by what it is, implements or derives from, or one wrapped (Lazy&lt;T&gt;, Func&lt;T&gt;).</summary>
    private static INamedTypeSymbol? Of(ITypeSymbol? type) => type switch
    {
        INamedTypeSymbol named when Signs(named.OriginalDefinition) || named.AllInterfaces.Any(i => Signs(i.OriginalDefinition)) || Bases(named).Any(b => Signs(b.OriginalDefinition)) => named,
        INamedTypeSymbol { IsGenericType: true } generic => generic.TypeArguments.Select(Of).FirstOrDefault(c => c is not null),
        IArrayTypeSymbol array => Of(array.ElementType),
        _ => null,
    };

    private static IEnumerable<INamedTypeSymbol> Bases(INamedTypeSymbol type)
    {
        for (var t = type.BaseType; t is not null; t = t.BaseType)
        {
            yield return t;
        }
    }
}
