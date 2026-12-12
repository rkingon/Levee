using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE043: nothing that runs as an operation's handler, or under it, holds ASP.NET Core Identity's or OpenIddict's own
/// managers and stores. Sign-in is the Host's (<c>AddLeveeIdentity</c>): an operation sees only the principal made from the
/// token, and who belongs where is the scope's membership. LEVEE045: a Host sends no operation carrying a secret as a
/// principal it makes there, unless the operation is the sign-in that establishes who its caller is. LEVEE178: guests are
/// declared only where the app has a guest's principal for their tokens to become.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class IdentityAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.IdentityHeld, Descriptors.LinkCheckedByHandler,
        Descriptors.GuestsWithoutRecord);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var role = Roles.Of(start.Options);
            if (role is Role.Host or Role.Test && Roles.UsesLevee(start.Compilation))
            {
                // Judged once the whole project is seen: a guest made anywhere in its own code, however, is a mapping of its own.
                var declared = new ConcurrentBag<Location>();
                var made = 0;
                start.RegisterOperationAction(c => Known.Unless(c, () =>
                {
                    if (c.Operation is IInvocationOperation call && DeclaresGuests(call))
                    {
                        declared.Add(call.Syntax is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } ? access.Name.GetLocation() : call.Syntax.GetLocation());
                    }
                    else if (NamesGuest(c.Operation))
                    {
                        Interlocked.Exchange(ref made, 1);
                    }
                }), OperationKind.Invocation, OperationKind.ObjectCreation, OperationKind.With, OperationKind.TypeOf, OperationKind.MethodReference);
                start.RegisterCompilationEndAction(end =>
                {
                    if (!declared.IsEmpty && GuestlessFix(end.Compilation, Volatile.Read(ref made) == 1) is var (home, visibility))
                    {
                        foreach (var at in declared)
                        {
                            end.ReportDiagnostic(Diagnostic.Create(Descriptors.GuestsWithoutRecord, at, home, visibility));
                        }
                    }
                });
            }
            if (role == Role.Host && Roles.UsesLevee(start.Compilation))
            {
                start.RegisterOperationAction(c => Known.Unless(c, () => OnSentAsMade(c)), OperationKind.Invocation);
                return;
            }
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

    /// <summary>
    /// A send whose input carries a secret, as a principal made where it's sent (inline, a local of the same body, or a field or
    /// property of the Host's initialized with one): the handler would check the credential, which the access policy never sees.
    /// </summary>
    private static void OnSentAsMade(OperationAnalysisContext context)
    {
        var send = (IInvocationOperation)context.Operation;
        if (send.TargetMethod is not { Name: "SendAsync", ContainingType: { Name: "Dispatcher", ContainingNamespace: { Name: "Levee", ContainingNamespace.IsGlobalNamespace: true } } })
        {
            return;
        }
        var operation = send.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0)?.Value is { } argument ? Unwrapped(argument).Type as INamedTypeSymbol : null;
        var principal = send.Arguments.FirstOrDefault(a => a.Parameter?.Name == "principal")?.Value;
        if (operation is null || principal is null || !Known.IsOperation(operation) || SignsIn(operation)
            || Made(Unwrapped(principal), send) is not { } made
            || OperationGenerator.SecretIn(operation, OperationGenerator.Walked(), "") is not { } secret)
        {
            return;
        }
        var where = context.ContainingSymbol is IMethodSymbol { ContainingType: { } owner } method && !method.Name.StartsWith("<", StringComparison.Ordinal)
            ? $"{owner.Name}.{method.Name}" : context.ContainingSymbol.ContainingType?.Name ?? "The Host";
        context.ReportDiagnostic(Diagnostic.Create(Descriptors.LinkCheckedByHandler, send.Syntax.GetLocation(), where, operation.Name, secret, made));
    }

    private static bool DeclaresGuests(IInvocationOperation call) =>
        call.TargetMethod is { Name: "Guests", ContainingType: { Name: "SignInMethods", ContainingNamespace: { Name: "Identity", ContainingNamespace: { Name: "Levee", ContainingNamespace.IsGlobalNamespace: true } } } };

    /// <summary>
    /// Where the guest's record goes and its visibility, when the app maps tokens by its [SignedIn] records (its own and those
    /// of the Composition or Host it references) and none is a guest's, and nothing could make a guest by hand: no
    /// IGuestPrincipal made in its own code (<paramref name="makesGuest"/>), none unmarked in what it references, whose code
    /// it can't see. Null otherwise.
    /// </summary>
    private static (string Home, string Visibility)? GuestlessFix(Compilation compilation, bool makesGuest)
    {
        var referenced = compilation.SourceModule.ReferencedAssemblySymbols.Where(a => Roles.Of(a) is Role.Composition or Role.Host).ToList();
        var theirs = referenced.SelectMany(a => TypesOf(a.GlobalNamespace)).ToList();
        var own = TypesOf(compilation.Assembly.GlobalNamespace).ToList();
        var kinds = own.Concat(theirs).Select(SignedInKind).Where(k => k is not null).ToList();
        if (kinds.Count == 0 || kinds.Contains(GuestKind)
            || theirs.Any(Guest) || makesGuest)
        {
            return null;
        }
        // Beside the others, in the one assembly LEVEE044 lets mark them.
        if (own.Any(t => SignedInKind(t) is not null))
        {
            return (compilation.AssemblyName ?? "this project", "public");
        }
        var home = referenced.First(a => TypesOf(a.GlobalNamespace).Any(t => SignedInKind(t) is not null));
        return (home.Name, Roles.Of(home) == Role.Composition ? "internal" : "public");
    }

    /// <summary>
    /// A guest's principal made or named by the project's own code: <c>new</c>, <c>with</c>, <c>typeof</c>, or a call or delegate
    /// whose type, type arguments or containing type's name one (a factory, <c>Factory&lt;TGuest&gt;.Make()</c>).
    /// </summary>
    private static bool NamesGuest(IOperation operation) => operation switch
    {
        IInvocationOperation call => Mentions(call.Type) || call.TargetMethod.TypeArguments.Any(Mentions) || Mentions(call.TargetMethod.ContainingType),
        IMethodReferenceOperation reference => reference.Method.TypeArguments.Any(Mentions) || Mentions(reference.Method.ContainingType),
        ITypeOfOperation named => Mentions(named.TypeOperand),
        _ => Mentions(operation.Type),
    };

    private static bool Mentions(ITypeSymbol? type) => type switch
    {
        INamedTypeSymbol named => Guest(named) || named.TypeArguments.Any(Mentions) || Mentions(named.ContainingType),
        IArrayTypeSymbol array => Mentions(array.ElementType),
        _ => false,
    };

    private static bool Guest(INamedTypeSymbol type) => type.AllInterfaces.Any(i => i.ToDisplayString() == "Levee.IGuestPrincipal");

    private const int GuestKind = 3;

    private static int? SignedInKind(INamedTypeSymbol type) =>
        type.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "Levee.SignedInAttribute") is { ConstructorArguments.Length: 1 } a && a.ConstructorArguments[0].Value is int kind ? kind : null;

    private static IEnumerable<INamedTypeSymbol> TypesOf(INamespaceSymbol space)
    {
        foreach (var member in space.GetMembers())
        {
            var nested = member switch
            {
                INamespaceSymbol inner => TypesOf(inner),
                INamedTypeSymbol type => Nested(type),
                _ => [],
            };
            foreach (var type in nested)
            {
                yield return type;
            }
        }
    }

    private static IEnumerable<INamedTypeSymbol> Nested(INamedTypeSymbol type) => type.GetTypeMembers().SelectMany(Nested).Prepend(type);

    private static bool SignsIn(INamedTypeSymbol operation) =>
        operation.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == Known.OperationAttribute) is { } declared
        && declared.NamedArguments.Any(n => n.Key == "SignsIn" && n.Value.Value is true);

    /// <summary>The principal's type, where the Host made it for this send: null for one its authentication made, or one it was handed.</summary>
    private static string? Made(IOperation principal, IOperation send)
    {
        switch (principal)
        {
            case IObjectCreationOperation or IWithOperation:
                return IsPrincipal(principal.Type) ? principal.Type!.Name : null;
            case ILocalReferenceOperation local:
                return MadeInto(local.Local, send);
            case IFieldReferenceOperation { Field: { } field } when field.IsStatic || field.IsReadOnly:
                return Initialized(field);
            case IPropertyReferenceOperation { Property: { IsReadOnly: true } property }:
                return Initialized(property);
            default:
                return null;
        }
    }

    /// <summary>
    /// The principal a local holds where it's sent, read from the body in order: its initializer and each assignment before the
    /// send, outside any lambda or local function, a principal made counting, and only an overwrite on the send's own path
    /// (not inside a branch or loop the send isn't in) undoing it.
    /// </summary>
    private static string? MadeInto(ILocalSymbol local, IOperation send)
    {
        var body = send;
        while (body.Parent is { } parent && body is not (IAnonymousFunctionOperation or ILocalFunctionOperation))
        {
            body = parent;
        }
        var path = send.Syntax.AncestorsAndSelf().ToList();
        string? made = null;
        foreach (var (syntax, value) in Assignments(body, local).Where(a => a.Syntax.SpanStart < send.Syntax.SpanStart).OrderBy(a => a.Syntax.SpanStart))
        {
            if (Unwrapped(value) is IObjectCreationOperation or IWithOperation && IsPrincipal(Unwrapped(value).Type))
            {
                if (Reaches(syntax, path))
                {
                    made = Unwrapped(value).Type!.Name;
                }
            }
            else if (syntax.Ancestors().FirstOrDefault(a => a is BlockSyntax or SwitchSectionSyntax || a is IfStatementSyntax or ElseClauseSyntax
                or ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax or ConditionalExpressionSyntax
                or BinaryExpressionSyntax { RawKind: (int)Microsoft.CodeAnalysis.CSharp.SyntaxKind.CoalesceExpression }) is var holder
                && (holder is null || holder is BlockSyntax && path.Contains(holder)))
            {
                made = null;
            }
        }
        return made;
    }

    /// <summary>
    /// Whether an assignment can be what the send sees, read from the syntax alone: not in another arm of a branch the send is
    /// in, and not in a branch of its own that leaves (returns, throws, breaks) before the send.
    /// </summary>
    private static bool Reaches(SyntaxNode assignment, List<SyntaxNode> path)
    {
        var below = assignment.Ancestors().TakeWhile(a => !path.Contains(a)).ToList();
        if (assignment.Ancestors().FirstOrDefault(path.Contains) is IfStatementSyntax or SwitchStatementSyntax or SwitchExpressionSyntax
            or ConditionalExpressionSyntax)
        {
            return false;
        }
        var branched = below.Any(a => a is IfStatementSyntax or ElseClauseSyntax or SwitchSectionSyntax or ConditionalExpressionSyntax);
        return !branched || below.LastOrDefault() is not { } arm
            || !arm.DescendantNodesAndSelf().Any(n => n is ReturnStatementSyntax or ThrowStatementSyntax or ThrowExpressionSyntax or BreakStatementSyntax
                or ContinueStatementSyntax or GotoStatementSyntax);
    }

    private static IEnumerable<(SyntaxNode Syntax, IOperation Value)> Assignments(IOperation body, ILocalSymbol local)
    {
        foreach (var child in body.ChildOperations)
        {
            if (child is IAnonymousFunctionOperation or ILocalFunctionOperation)
            {
                continue;
            }
            switch (child)
            {
                case IVariableDeclaratorOperation { Initializer.Value: { } initialized } declared when SymbolEqualityComparer.Default.Equals(declared.Symbol, local):
                    yield return (child.Syntax, initialized);
                    break;
                case ISimpleAssignmentOperation { Target: ILocalReferenceOperation target } assigned when SymbolEqualityComparer.Default.Equals(target.Local, local):
                    yield return (child.Syntax, assigned.Value);
                    break;
            }
            foreach (var nested in Assignments(child, local))
            {
                yield return nested;
            }
        }
    }

    /// <summary>
    /// The principal's type a field's or property's own initializer makes (<c>= new SystemPrincipal(...)</c>, <c>= x with { }</c>),
    /// read from its declaration: a principal type, set to one it makes.
    /// </summary>
    private static string? Initialized(ISymbol member)
    {
        var type = member switch
        {
            IFieldSymbol f => f.Type,
            IPropertySymbol p => p.Type,
            _ => null,
        };
        if (!IsPrincipal(type))
        {
            return null;
        }
        foreach (var reference in member.DeclaringSyntaxReferences)
        {
            var value = reference.GetSyntax() switch
            {
                VariableDeclaratorSyntax { Initializer.Value: { } v } => v,
                PropertyDeclarationSyntax { Initializer.Value: { } v } => v,
                _ => null,
            };
            while (value is ParenthesizedExpressionSyntax or CastExpressionSyntax)
            {
                value = value is ParenthesizedExpressionSyntax p ? p.Expression : ((CastExpressionSyntax)value).Expression;
            }
            switch (value)
            {
                case ObjectCreationExpressionSyntax made:
                    return made.Type is QualifiedNameSyntax q ? q.Right.Identifier.Text : made.Type.ToString();
                case ImplicitObjectCreationExpressionSyntax or WithExpressionSyntax:
                    return type!.Name;
            }
        }
        return null;
    }

    private static bool IsPrincipal(ITypeSymbol? type)
    {
        for (var t = type as INamedTypeSymbol; t is not null; t = t.BaseType)
        {
            if (t.Name == "Principal" && t.ContainingNamespace is { Name: "Levee", ContainingNamespace.IsGlobalNamespace: true })
            {
                return true;
            }
        }
        return false;
    }

    private static IOperation Unwrapped(IOperation operation)
    {
        while (operation is IConversionOperation or IParenthesizedOperation or IAwaitOperation)
        {
            operation = operation switch
            {
                IConversionOperation c => c.Operand,
                IParenthesizedOperation p => p.Operand,
                IAwaitOperation a => a.Operation,
                _ => operation,
            };
        }
        return operation;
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
