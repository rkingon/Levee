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
        Descriptors.GuestsWithoutRecord, Descriptors.GuestRecordUnmarked, Descriptors.GuestRecordElsewhere);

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
                var mappings = new Mappings();
                start.RegisterOperationAction(c => Known.Unless(c, () =>
                {
                    if (c.Operation is IInvocationOperation call && DeclaresGuests(call))
                    {
                        declared.Add(call.Syntax is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } ? access.Name.GetLocation() : call.Syntax.GetLocation());
                        return;
                    }
                    if (c.Operation.Kind is not (OperationKind.DelegateCreation or OperationKind.PropertyReference or OperationKind.FieldReference) && NamesGuest(c.Operation))
                    {
                        Interlocked.Exchange(ref made, 1);
                    }
                    mappings.Add(c.Operation, c.Compilation.Assembly);
                }), OperationKind.Invocation, OperationKind.ObjectCreation, OperationKind.With, OperationKind.TypeOf, OperationKind.MethodReference,
                    OperationKind.DelegateCreation, OperationKind.PropertyReference, OperationKind.FieldReference);
                start.RegisterOperationBlockAction(c =>
                {
                    if (c.OwningSymbol is IMethodSymbol method && Answers(method))
                    {
                        mappings.Method(method, c.OperationBlocks, c.Compilation.Assembly);
                    }
                });
                start.RegisterCompilationEndAction(end =>
                {
                    if (!declared.IsEmpty && Guestless(end.Compilation, Volatile.Read(ref made) == 1, mappings.Resolve()) is { } refusal)
                    {
                        foreach (var at in declared)
                        {
                            end.ReportDiagnostic(refusal(at));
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

    private enum Maps { Unseen, Generated, ByHand }

    /// <summary>
    /// LEVEE178's refusal, when the app maps tokens by its [SignedIn] records (its own and those of the Composition, Host or
    /// TestSupport it references) and none is a guest's, and nothing could make a guest by hand: no IGuestPrincipal named in
    /// its own code (<paramref name="makesGuest"/>), and none unmarked in what it references unless every mapping in its own code is the
    /// generated one, since a mapping of the app's own there may make it, in code the build can't see. Null otherwise.
    /// </summary>
    private static Func<Location, Diagnostic>? Guestless(Compilation compilation, bool makesGuest, Maps maps)
    {
        var referenced = compilation.SourceModule.ReferencedAssemblySymbols.Where(AppReferenced).ToList();
        var theirs = referenced.SelectMany(a => TypesOf(a.GlobalNamespace)).ToList();
        var own = TypesOf(compilation.Assembly.GlobalNamespace).ToList();
        var kinds = own.Concat(theirs).Select(SignedInKind).Where(k => k is not null).ToList();
        if (kinds.Count == 0 || kinds.Contains(GuestKind) || makesGuest)
        {
            return null;
        }
        var unmarked = own.Concat(theirs).Where(t => Guest(t) && SignedInKind(t) is null && t.TypeKind != TypeKind.Interface && !t.IsAbstract).ToList();
        if (maps != Maps.Generated && unmarked.Any(t => !SymbolEqualityComparer.Default.Equals(t.ContainingAssembly, compilation.Assembly)))
        {
            return null;
        }
        // Beside the others, in the one assembly LEVEE044 lets mark them.
        var home = own.Any(t => SignedInKind(t) is not null)
            ? compilation.Assembly
            : referenced.First(a => TypesOf(a.GlobalNamespace).Any(t => SignedInKind(t) is not null));
        var visibility = SymbolEqualityComparer.Default.Equals(home, compilation.Assembly) || Roles.Of(home) != Role.Composition ? "public" : "internal";
        var homeName = SymbolEqualityComparer.Default.Equals(home, compilation.Assembly) ? compilation.AssemblyName ?? "this project" : home.Name;
        if (unmarked.Count == 0)
        {
            return at => Diagnostic.Create(Descriptors.GuestsWithoutRecord, at, homeName, visibility);
        }
        var there = unmarked.Where(t => SymbolEqualityComparer.Default.Equals(t.ContainingAssembly, home)).OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
        if (there.Count > 0)
        {
            var mark = OperationGenerator.FitsGuest(there[0], compilation)
                ? $"mark it where it is, as the app's other [SignedIn] records are, [SignedIn(Caller.Guest)] on {there[0].Name}"
                : $"mark it where it is, in the guest's shape, {Shape(there[0], visibility)}";
            return at => Diagnostic.Create(Descriptors.GuestRecordUnmarked, at, Names(there), homeName, mark);
        }
        var elsewhere = string.Join(" and ", unmarked.Select(t => t.ContainingAssembly.Name).Distinct());
        var first = unmarked.OrderBy(t => t.Name, StringComparer.Ordinal).First();
        var moved = OperationGenerator.FitsGuest(first, compilation) ? $"{visibility}, and mark it [SignedIn(Caller.Guest)]" : $"marked, in the guest's shape, {Shape(first, visibility)}";
        return at => Diagnostic.Create(Descriptors.GuestRecordElsewhere, at, Names(unmarked), elsewhere, homeName, moved);
    }

    // Only for a record LEVEE044 would refuse once marked, so what one it takes has (a SessionId) stays.
    private static string Shape(INamedTypeSymbol type, string visibility) =>
        $"[SignedIn(Caller.Guest)] {visibility} sealed record {type.Name}(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal;";

    private static string Names(IEnumerable<INamedTypeSymbol> types) => string.Join(" or ", types.Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal));

    /// <summary>
    /// The project's mappings from a token to a caller: each delegate it makes that answers a principal a guest's could be, and whether it's the
    /// generated one (<c>LeveeSignIn.Principal</c>) alone or may make anyone, by code of the app's whose body the build
    /// can't see or a principal from anywhere else. A delegate that reaches neither can't make the app's records, so it's no
    /// mapping. The project's own methods are followed into, since their bodies are here.
    /// </summary>
    private sealed class Mappings
    {
        private readonly ConcurrentBag<Body> _lambdas = new();
        private readonly ConcurrentBag<IMethodSymbol> _groups = new();
        private readonly ConcurrentDictionary<IMethodSymbol, Body> _methods = new(SymbolEqualityComparer.Default);
        private int _generated;
        private int _byHand;

        public void Add(IOperation operation, IAssemblySymbol own)
        {
            switch (operation)
            {
                case IDelegateCreationOperation { Type: { } type, Target: var target } when AnswersGuest(type):
                    if (target is IAnonymousFunctionOperation lambda)
                    {
                        if (MayReturnGuest(lambda))
                        {
                            _lambdas.Add(Body.Of([lambda.Body], own));
                        }
                    }
                    else if (target is IMethodReferenceOperation { Method: var method } && AnswersGuest(method))
                    {
                        if (Generated(method))
                        {
                            Interlocked.Exchange(ref _generated, 1);
                        }
                        else if (SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, own))
                        {
                            _groups.Add(method.OriginalDefinition);
                        }
                        else if (AppReferenced(method.ContainingAssembly))
                        {
                            Interlocked.Exchange(ref _byHand, 1);
                        }
                    }
                    break;
                case IPropertyReferenceOperation or IFieldReferenceOperation or IInvocationOperation
                    when operation.Type is { } type && AnswersGuest(type) && AppReferenced(Member(operation)?.ContainingAssembly):
                    Interlocked.Exchange(ref _byHand, 1);
                    break;
            }
        }

        private static ISymbol? Member(IOperation operation) => operation switch
        {
            IPropertyReferenceOperation property => property.Property,
            IFieldReferenceOperation field => field.Field,
            IInvocationOperation call => call.TargetMethod,
            _ => null,
        };

        public void Method(IMethodSymbol method, ImmutableArray<IOperation> blocks, IAssemblySymbol own) => _methods[method.OriginalDefinition] = Body.Of(blocks, own);

        public Maps Resolve()
        {
            var found = new List<bool?>
            {
                Volatile.Read(ref _byHand) == 1 ? false : null,
                Volatile.Read(ref _generated) == 1 ? true : null,
            };
            found.AddRange(_lambdas.Select(b => Resolve(b, [])));
            found.AddRange(_groups.Select(m => _methods.TryGetValue(m, out var body) ? Resolve(body, []) : false));
            return found.Contains(false) ? Maps.ByHand : found.Contains(true) ? Maps.Generated : Maps.Unseen;
        }

        private bool? Resolve(Body body, HashSet<IMethodSymbol> visiting)
        {
            if (body.Opaque)
            {
                return false;
            }
            bool? found = body.CallsGenerated ? true : null;
            foreach (var call in body.Calls)
            {
                if (!visiting.Add(call))
                {
                    continue;
                }
                switch (_methods.TryGetValue(call, out var callee) ? Resolve(callee, visiting) : false)
                {
                    case false:
                        return false;
                    case true:
                        found = true;
                        break;
                }
            }
            return found;
        }
    }

    /// <summary>What a body that answers a principal calls: the generated mapping, the project's own methods that answer one, and whether anything else could make anyone.</summary>
    private sealed record Body(bool CallsGenerated, bool Opaque, ImmutableArray<IMethodSymbol> Calls)
    {
        public static Body Of(IEnumerable<IOperation> roots, IAssemblySymbol own)
        {
            var generated = false;
            var calls = ImmutableArray.CreateBuilder<IMethodSymbol>();
            foreach (var operation in roots.SelectMany(r => r.DescendantsAndSelf()))
            {
                switch (operation)
                {
                    case IInvocationOperation { TargetMethod: var method } when Generated(method):
                        generated = true;
                        break;
                    case IInvocationOperation { TargetMethod: var method } when AnswersGuest(method):
                        if (method.MethodKind != MethodKind.DelegateInvoke && SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, own))
                        {
                            calls.Add(method.OriginalDefinition);
                        }
                        // A framework's call that hands back a principal it was given (ValueTask.FromResult) makes no one.
                        else if (method.MethodKind == MethodKind.DelegateInvoke || AppReferenced(method.ContainingAssembly)
                            || !((IInvocationOperation)operation).Arguments.Any(a => a.Value.Type is { } given && Principal(given)))
                        {
                            return new(generated, true, calls.ToImmutable());
                        }
                        break;
                    // A principal read from what isn't one (an item, a feature), or held somewhere: anyone.
                    case IConversionOperation { Type: { } to, Operand.Type: { } from } when MayBeGuest(to) && !Principal(from):
                    case IPatternOperation { NarrowedType: { } narrowed, InputType: { } input } when MayBeGuest(narrowed) && !Principal(input):
                    case IPropertyReferenceOperation { Type: { } type } when MayBeGuest(type):
                    case IFieldReferenceOperation { Type: { } held } when MayBeGuest(held):
                        return new(generated, true, calls.ToImmutable());
                }
            }
            return new(generated, false, calls.ToImmutable());
        }
    }

    // Answers a principal, by its result or a parameter it sets.
    private static bool Answers(IMethodSymbol method) =>
        Principal(method.ReturnType) || method.Parameters.Any(p => p.RefKind is RefKind.Out or RefKind.Ref && Principal(p.Type));

    private static bool Generated(IMethodSymbol method) =>
        method.ContainingType is { Name: "LeveeSignIn" } type && InGenerated(type.ContainingNamespace)
        && type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.CodeDom.Compiler.GeneratedCodeAttribute"
            && a.ConstructorArguments.Length > 0 && Equals(a.ConstructorArguments[0].Value, "Levee"));

    // Levee.Generated, or the namespace of its own a Host whose tests see its internals has under it.
    private static bool InGenerated(INamespaceSymbol? space)
    {
        for (; space is { IsGlobalNamespace: false }; space = space.ContainingNamespace)
        {
            if (space is { Name: "Generated", ContainingNamespace: { Name: "Levee", ContainingNamespace.IsGlobalNamespace: true } })
            {
                return true;
            }
        }
        return false;
    }

    // A test's shared fixtures may hold its mapping and the guest it makes, as a Composition or Host may.
    private static bool AppReferenced(IAssemblySymbol? assembly) => assembly is not null && Roles.Of(assembly) is Role.Composition or Role.Host or Role.TestSupport;

    private static bool AnswersGuest(ITypeSymbol type) => type is INamedTypeSymbol { DelegateInvokeMethod: { } invoke } && MayBeGuest(invoke.ReturnType);

    private static bool AnswersGuest(IMethodSymbol method) =>
        MayBeGuest(method.ReturnType) || method.Parameters.Any(p => p.RefKind is RefKind.Out or RefKind.Ref && MayBeGuest(p.Type));

    // What a lambda hands back, as written: if none could be a guest's (Of(user) as AnonymousPrincipal), it maps no guest.
    private static bool MayReturnGuest(IAnonymousFunctionOperation lambda) =>
        lambda.Body.Descendants().OfType<IReturnOperation>().Any(r => ReturnsFrom(r, lambda) && r.ReturnedValue is { } value && AsWritten(value).Type is { } type && MayBeGuest(type));

    private static bool ReturnsFrom(IReturnOperation operation, IAnonymousFunctionOperation lambda)
    {
        var at = operation.Parent;
        while (at is not null and not IAnonymousFunctionOperation and not ILocalFunctionOperation)
        {
            at = at.Parent;
        }
        return ReferenceEquals(at, lambda);
    }

    // Past what the compiler added alone, so a cast written stays.
    private static IOperation AsWritten(IOperation operation)
    {
        while (operation is IConversionOperation { IsImplicit: true } or IParenthesizedOperation)
        {
            operation = operation is IConversionOperation conversion ? conversion.Operand : ((IParenthesizedOperation)operation).Operand;
        }
        return operation;
    }

    // A principal a guest's could be: a sealed other (AnonymousPrincipal) never is, so what answers only it maps no guest.
    private static bool MayBeGuest(ITypeSymbol type) => type is INamedTypeSymbol named
        && (Guest(named) || IsLevee(named, "IGuestPrincipal") || (Derives(named) && !named.IsSealed) || named.TypeArguments.Any(MayBeGuest));

    // A principal, or a task or anything else generic of one.
    private static bool Principal(ITypeSymbol type) => type is INamedTypeSymbol named
        && (Guest(named) || IsLevee(named, "IGuestPrincipal") || Derives(named) || named.TypeArguments.Any(Principal));

    private static bool Derives(INamedTypeSymbol type)
    {
        for (var at = type; at is not null; at = at.BaseType)
        {
            if (IsLevee(at, "Principal"))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsLevee(INamedTypeSymbol type, string name) =>
        type is { ContainingNamespace: { Name: "Levee", ContainingNamespace.IsGlobalNamespace: true } } && type.Name == name;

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
