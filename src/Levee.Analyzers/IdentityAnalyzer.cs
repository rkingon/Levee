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
/// principal it makes there, unless the operation is the sign-in that establishes who its caller is. LEVEE178 and LEVEE180:
/// guests, and third-party clients' delegates, are declared only where the app's mapping can make their principal.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class IdentityAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.IdentityHeld, Descriptors.LinkCheckedByHandler,
        Descriptors.GuestsWithoutRecord, Descriptors.GuestRecordUnmarked, Descriptors.GuestRecordElsewhere,
        Descriptors.DelegatesWithoutRecord, Descriptors.DelegateRecordUnmarked, Descriptors.DelegateRecordElsewhere,
        Descriptors.StaffDelegatesWithoutRecord, Descriptors.StaffDelegateRecordUnmarked, Descriptors.StaffDelegateRecordElsewhere, Descriptors.StaffDelegatesLater);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var role = Roles.Of(start.Options);
            if ((role == Role.Host || Roles.ComposesTests(role)) && Roles.UsesLevee(start.Compilation))
            {
                // Judged once the whole project is seen, each kind by what its mappings can return.
                var judged = Declarations.Select(d => new Judged(d, OperationGenerator.Published(start.Compilation, d.Call.Metadata))).ToArray();
                var ahead = Ahead(start.Compilation);
                start.RegisterOperationAction(c => Known.Unless(c, () =>
                {
                    foreach (var kind in judged)
                    {
                        kind.Add(c.Operation, c.Compilation.Assembly);
                    }
                }), OperationKind.Invocation, OperationKind.ObjectCreation, OperationKind.With, OperationKind.TypeOf, OperationKind.MethodReference,
                    OperationKind.DelegateCreation, OperationKind.PropertyReference, OperationKind.FieldReference, OperationKind.LocalReference,
                    OperationKind.Conversion, OperationKind.DeclarationPattern, OperationKind.TypePattern, OperationKind.RecursivePattern, OperationKind.IsType);
                start.RegisterOperationBlockAction(c =>
                {
                    if (c.OwningSymbol is IMethodSymbol method && Answers(method))
                    {
                        foreach (var kind in judged)
                        {
                            kind.Mappings.Method(method, c.OperationBlocks, c.Compilation.Assembly);
                        }
                    }
                });
                start.RegisterCompilationEndAction(end =>
                {
                    foreach (var kind in judged.Where(k => !k.Declared.IsEmpty))
                    {
                        if (kind.Declaration.Later is { } later && !ahead)
                        {
                            foreach (var at in kind.Declared)
                            {
                                end.ReportDiagnostic(Diagnostic.Create(later, at));
                            }
                            continue;
                        }
                        if (Unmade(end.Compilation, kind) is { } refusal)
                        {
                            foreach (var at in kind.Declared)
                            {
                                end.ReportDiagnostic(refusal(at));
                            }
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
    /// Whether the project sees what isn't served yet ahead of its release (<c>StaffAhead</c>, internal to Levee.Identity.Host):
    /// Levee's own tests, which keep it tested and prove the start's refusal; never an app's.
    /// </summary>
    private static bool Ahead(Compilation compilation) =>
        compilation.GetTypeByMetadataName(OperationGenerator.StaffDelegates.Container)?.GetMembers("StaffAhead").FirstOrDefault() is { } ahead
        && compilation.IsSymbolAccessibleWithin(ahead, compilation.Assembly);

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

    /// <summary>
    /// A caller AddLeveeIdentity takes whose principal the app's mapping must make: its kind (<c>[SignedIn]</c>'s value), its
    /// interface and those it extends, the call that declares it, and its refusals.
    /// </summary>
    /// <remarks><paramref name="Later"/>: a kind not yet served, refused wherever it's declared, as the Host's start refuses it.</remarks>
    private sealed record Declaration(int Kind, string Caller, string Interface, string[] Wider, OperationGenerator.Declaring Call,
        DiagnosticDescriptor Without, DiagnosticDescriptor Unmarked, DiagnosticDescriptor Elsewhere, DiagnosticDescriptor? Later = null)
    {
        public string Named => Caller.ToLowerInvariant();
    }

    private static readonly Declaration[] Declarations =
    [
        new(3, "Guest", "Levee.IGuestPrincipal", ["Levee.IScopedPrincipal"], OperationGenerator.Guests,
            Descriptors.GuestsWithoutRecord, Descriptors.GuestRecordUnmarked, Descriptors.GuestRecordElsewhere),
        new(4, "Delegate", "Levee.IDelegatePrincipal", ["Levee.IMemberPrincipal", "Levee.IScopedPrincipal", "Levee.IAccessLimitedPrincipal"],
            OperationGenerator.ThirdPartyClients, Descriptors.DelegatesWithoutRecord, Descriptors.DelegateRecordUnmarked, Descriptors.DelegateRecordElsewhere),
        new(7, "StaffDelegate", "Levee.IStaffDelegatePrincipal", ["Levee.IAccessLimitedPrincipal"],
            OperationGenerator.StaffDelegates, Descriptors.StaffDelegatesWithoutRecord, Descriptors.StaffDelegateRecordUnmarked, Descriptors.StaffDelegateRecordElsewhere,
            Descriptors.StaffDelegatesLater),
    ];

    /// <summary>
    /// One kind, as the project declares it (its own call, or a member of its Composition's or TestSupport's that makes it,
    /// <paramref name="published"/>), names its principal in its own code, and maps tokens.
    /// </summary>
    private sealed class Judged(Declaration declaration, ImmutableHashSet<string> published)
    {
        private int _made;

        public Declaration Declaration { get; } = declaration;

        public ConcurrentBag<Location> Declared { get; } = new();

        public Mappings Mappings { get; } = new(declaration);

        public bool Made => Volatile.Read(ref _made) == 1;

        public void Add(IOperation operation, IAssemblySymbol own)
        {
            if (Declares(operation))
            {
                Declared.Add(operation.Syntax is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } ? access.Name.GetLocation() : operation.Syntax.GetLocation());
                return;
            }
            if (operation.Kind is not (OperationKind.DelegateCreation or OperationKind.PropertyReference or OperationKind.FieldReference or OperationKind.LocalReference)
                && Names(operation, Declaration))
            {
                Interlocked.Exchange(ref _made, 1);
            }
            Mappings.Add(operation, own);
        }

        // A setup method group counts where it's handed on (a callback registered), never merely captured.
        private bool Declares(IOperation operation) => operation switch
        {
            IInvocationOperation { TargetMethod: var method } => Declaration.Call.Is(method) || Published(method),
            IObjectCreationOperation { Constructor: { } made } => Published(made),
            IMethodReferenceOperation reference => Published(reference.Method) && Handed(reference),
            IPropertyReferenceOperation { Property: var property } => Published(property.GetMethod) || Published(property.SetMethod),
            _ => false,
        };

        private bool Published(IMethodSymbol? method) => method is not null && published.Count > 0 && OperationGenerator.MemberId(method) is { } id && published.Contains(id);

        private static bool Handed(IOperation reference) => Outer(reference).Parent switch
        {
            IArgumentOperation => true,
            // Kept in a local that's handed on: `Action<...> setup = Shared.Takes; AddLeveeIdentity(..., setup)`.
            IVariableInitializerOperation { Parent: IVariableDeclaratorOperation { Symbol: var local } } => Root(reference).Descendants()
                .Any(o => o is ILocalReferenceOperation used && SymbolEqualityComparer.Default.Equals(used.Local, local) && Outer(used).Parent is IArgumentOperation),
            _ => false,
        };
    }

    private enum Maps { Unseen, MakesNone, ByHand }

    /// <summary>
    /// LEVEE178's or LEVEE180's refusal, when the app maps tokens by its [SignedIn] records (its own and those of the
    /// Composition, Host or TestSupport it references) and none is of the kind, and nothing could make one by hand: none named
    /// in its own code, no mapping of its own the build can't see into, and none unmarked in what it references unless a
    /// mapping is seen (one that's the generated one, or makes none of the kind), since one composed elsewhere may make it.
    /// Null otherwise.
    /// </summary>
    private static Func<Location, Diagnostic>? Unmade(Compilation compilation, Judged judged)
    {
        var kind = judged.Declaration;
        var maps = judged.Mappings.Resolve();
        if (judged.Made || maps == Maps.ByHand)
        {
            return null;
        }
        var referenced = compilation.SourceModule.ReferencedAssemblySymbols.Where(AppReferenced).ToList();
        var theirs = referenced.SelectMany(a => TypesOf(a.GlobalNamespace)).ToList();
        var own = TypesOf(compilation.Assembly.GlobalNamespace).ToList();
        var kinds = own.Concat(theirs).Select(SignedInKind).Where(k => k is not null).ToList();
        if (kinds.Count == 0 || kinds.Contains(kind.Kind))
        {
            return null;
        }
        var unmarked = own.Concat(theirs).Where(t => Implements(t, kind.Interface) && SignedInKind(t) is null && t.TypeKind != TypeKind.Interface && !t.IsAbstract).ToList();
        if (maps == Maps.Unseen && unmarked.Any(t => !SymbolEqualityComparer.Default.Equals(t.ContainingAssembly, compilation.Assembly)))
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
            return at => Diagnostic.Create(kind.Without, at, homeName, visibility);
        }
        var there = unmarked.Where(t => SymbolEqualityComparer.Default.Equals(t.ContainingAssembly, home)).OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
        if (there.Count > 0)
        {
            var mark = OperationGenerator.Fits(there[0], kind.Kind, compilation)
                ? $"mark it where it is, as the app's other [SignedIn] records are, [SignedIn(Caller.{kind.Caller})] on {there[0].Name}"
                : $"mark it where it is, in the {kind.Named}'s shape, {Shape(there[0], visibility, kind)}";
            return at => Diagnostic.Create(kind.Unmarked, at, Names(there), homeName, mark);
        }
        var elsewhere = string.Join(" and ", unmarked.Select(t => t.ContainingAssembly.Name).Distinct());
        var first = unmarked.OrderBy(t => t.Name, StringComparer.Ordinal).First();
        var moved = OperationGenerator.Fits(first, kind.Kind, compilation)
            ? $"{visibility}, and mark it [SignedIn(Caller.{kind.Caller})]"
            : $"marked, in the {kind.Named}'s shape, {Shape(first, visibility, kind)}";
        return at => Diagnostic.Create(kind.Elsewhere, at, Names(unmarked), elsewhere, homeName, moved);
    }

    // Only for a record LEVEE044 would refuse once marked, so what one it takes has (a SessionId) stays.
    private static string Shape(INamedTypeSymbol type, string visibility, Declaration kind) =>
        $"[SignedIn(Caller.{kind.Caller})] {OperationGenerator.ShapeOf(kind.Kind, type.Name, visibility)}";

    private static string Names(IEnumerable<INamedTypeSymbol> types) => string.Join(" or ", types.Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal));

    /// <summary>
    /// The project's mappings from a token to a caller of one kind: each delegate it makes that answers a principal, and
    /// whether it's seen to make none of the kind but by the generated one (<c>LeveeSignIn.Principal</c>), or may make one
    /// by code of the app's whose body the build can't see or a principal from anywhere else. A delegate that can return
    /// none of the kind is a mapping that makes none where it's installed (handed to Levee's) or reaches the generated
    /// one, and no mapping otherwise. The project's own methods are followed into, since their bodies are here.
    /// </summary>
    private sealed class Mappings(Declaration kind)
    {
        private readonly ConcurrentBag<(Body Body, bool Installed)> _lambdas = new();
        private readonly ConcurrentBag<(IMethodSymbol Method, bool Installed)> _groups = new();
        private readonly ConcurrentDictionary<IMethodSymbol, Body> _methods = new(SymbolEqualityComparer.Default);
        private int _seen;
        private int _byHand;

        public void Add(IOperation operation, IAssemblySymbol own)
        {
            switch (operation)
            {
                case IDelegateCreationOperation { Type: { } type, Target: var target } creation when AnswersPrincipal(type):
                    if (target is IAnonymousFunctionOperation lambda)
                    {
                        _lambdas.Add((Body.Of(kind, [lambda.Body], own, lambda.Symbol), Installed(creation)));
                    }
                    else if (target is IMethodReferenceOperation { Method: var method })
                    {
                        if (Generated(method))
                        {
                            Interlocked.Exchange(ref _seen, 1);
                        }
                        else if (SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, own))
                        {
                            _groups.Add((method.OriginalDefinition, Installed(creation)));
                        }
                        else if (AppReferenced(method.ContainingAssembly))
                        {
                            Taken(MayMake(kind, method), Installed(creation));
                        }
                    }
                    break;
                case IPropertyReferenceOperation or IFieldReferenceOperation or IInvocationOperation
                    when operation.Type is INamedTypeSymbol { DelegateInvokeMethod: { } invoke } && Principal(invoke.ReturnType)
                        && AppReferenced(Member(operation)?.ContainingAssembly) && Flows(operation):
                    Taken(MayBe(kind, invoke.ReturnType), Installed(operation));
                    break;
                case ILocalReferenceOperation { Local.Type: INamedTypeSymbol { DelegateInvokeMethod: { } invoke } } local
                    when MayBe(kind, invoke.ReturnType) && Flows(local) && HoldsTheirs(local):
                    Interlocked.Exchange(ref _byHand, 1);
                    break;
            }
        }

        // A delegate of the app's referenced code: one that may make the kind is a mapping by hand; one that can't, installed, makes none.
        private void Taken(bool mayMake, bool installed)
        {
            if (mayMake)
            {
                Interlocked.Exchange(ref _byHand, 1);
            }
            else if (installed)
            {
                Interlocked.Exchange(ref _seen, 1);
            }
        }

        private static ISymbol? Member(IOperation operation) => operation switch
        {
            IPropertyReferenceOperation property => property.Property,
            IFieldReferenceOperation field => field.Field,
            IInvocationOperation call => call.TargetMethod,
            _ => null,
        };

        public void Method(IMethodSymbol method, ImmutableArray<IOperation> blocks, IAssemblySymbol own) => _methods[method.OriginalDefinition] = Body.Of(kind, blocks, own, method);

        public Maps Resolve()
        {
            var found = new List<bool?>
            {
                Volatile.Read(ref _byHand) == 1 ? false : null,
                Volatile.Read(ref _seen) == 1 ? true : null,
            };
            found.AddRange(_lambdas.Select(l => Resolve(l.Body, l.Installed, [])));
            found.AddRange(_groups.Select(g => _methods.TryGetValue(g.Method, out var body) ? Resolve(body, g.Installed, []) : false));
            return found.Contains(false) ? Maps.ByHand : found.Contains(true) ? Maps.MakesNone : Maps.Unseen;
        }

        private bool? Resolve(Body body, bool installed, HashSet<IMethodSymbol> visiting)
        {
            if (!body.Makes)
            {
                return installed || Reaches(body, visiting) ? true : null;
            }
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
                switch (_methods.TryGetValue(call, out var callee) ? Resolve(callee, false, visiting) : false)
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

        private bool Reaches(Body body, HashSet<IMethodSymbol> visiting) =>
            body.CallsGenerated || body.Calls.Any(c => visiting.Add(c) && _methods.TryGetValue(c, out var callee) && Reaches(callee, visiting));
    }

    /// <summary>
    /// What a body that answers a principal does: whether it can hand back one of the kind (what it returns, past widening
    /// alone, or a parameter it sets), calls the generated mapping, calls the project's own methods that answer a principal,
    /// and whether anything else could make one of the kind.
    /// </summary>
    private sealed record Body(bool CallsGenerated, bool Opaque, bool Makes, ImmutableArray<IMethodSymbol> Calls)
    {
        public static Body Of(Declaration kind, IReadOnlyList<IOperation> roots, IAssemblySymbol own, IMethodSymbol function)
        {
            var generated = false;
            var opaque = false;
            var makes = function.Parameters.Any(p => p.RefKind is RefKind.Out or RefKind.Ref && MayBe(kind, p.Type));
            var calls = ImmutableArray.CreateBuilder<IMethodSymbol>();
            foreach (var operation in roots.SelectMany(r => r.DescendantsAndSelf()))
            {
                switch (operation)
                {
                    case IReturnOperation { ReturnedValue: { } value } when Within(operation, roots):
                        makes |= Narrowed(value).Any(t => MayBe(kind, t));
                        break;
                    case IInvocationOperation { TargetMethod: var method } when Generated(method):
                        generated = true;
                        break;
                    case IInvocationOperation { TargetMethod: var method } when method.MethodKind != MethodKind.DelegateInvoke
                        && SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, own) && Answers(method):
                        calls.Add(method.OriginalDefinition);
                        break;
                    // A framework's call that hands back a principal it was given (ValueTask.FromResult) makes no one.
                    case IInvocationOperation { TargetMethod: var method } call when MayMake(kind, method):
                        opaque |= method.MethodKind == MethodKind.DelegateInvoke || AppReferenced(method.ContainingAssembly)
                            || !call.Arguments.Any(a => a.Value.Type is { } given && Principal(given));
                        break;
                    // A principal read from what isn't one (an item, a feature, a user-defined conversion), or held somewhere: anyone.
                    case IConversionOperation { Type: { } to, Operand.Type: { } from } when MayBe(kind, to) && !Principal(from):
                    case ICoalesceOperation { ValueConversion.IsUserDefined: true, Type: { } coalesced } when MayBe(kind, coalesced):
                    case IPatternOperation { NarrowedType: { } narrowed, InputType: { } input } when MayBe(kind, narrowed) && !Principal(input):
                    case IPropertyReferenceOperation { Type: { } type } when MayBe(kind, type):
                    case IFieldReferenceOperation { Type: { } held } when MayBe(kind, held):
                        opaque = true;
                        break;
                }
            }
            return new(generated, opaque, makes, calls.ToImmutable());
        }

        // The body's own return, not one of a lambda or local function inside it.
        private static bool Within(IOperation operation, IReadOnlyList<IOperation> roots)
        {
            for (var at = operation.Parent; at is not null; at = at.Parent)
            {
                if (roots.Any(r => ReferenceEquals(r, at)))
                {
                    return true;
                }
                if (at is IAnonymousFunctionOperation or ILocalFunctionOperation)
                {
                    return false;
                }
            }
            return true;
        }

        // What a returned value can be, past what only widens it; a user-defined conversion or a cast written stays.
        private static IEnumerable<ITypeSymbol?> Narrowed(IOperation value) => value switch
        {
            IConversionOperation { Conversion: { IsImplicit: true, IsUserDefined: false } } c => Narrowed(c.Operand),
            IParenthesizedOperation p => Narrowed(p.Operand),
            ICoalesceOperation { ValueConversion.IsUserDefined: true } c => [c.Type],
            ICoalesceOperation c => Narrowed(c.Value).Concat(Narrowed(c.WhenNull)),
            // A task made of what it's given (ValueTask.FromResult) hands back that alone.
            IInvocationOperation { TargetMethod: { Name: "FromResult", ContainingType: { Name: "Task" or "ValueTask", ContainingNamespace: var tasks } }, Arguments.Length: 1 } made
                when tasks.ToDisplayString() == "System.Threading.Tasks" => Narrowed(made.Arguments[0].Value),
            IConditionalOperation { WhenFalse: { } otherwise } c => Narrowed(c.WhenTrue).Concat(Narrowed(otherwise)),
            ISwitchExpressionOperation s => s.Arms.SelectMany(a => Narrowed(a.Value)),
            IConditionalAccessOperation a => Narrowed(a.WhenNotNull),
            _ => [value.Type],
        };
    }

    private static IOperation Root(IOperation operation)
    {
        while (operation.Parent is { } parent)
        {
            operation = parent;
        }
        return operation;
    }

    /// <summary>Where a value goes, past what only carries it on as a delegate.</summary>
    private static IOperation Outer(IOperation operation)
    {
        var at = operation;
        while (at.Parent is IParenthesizedOperation or IDelegateCreationOperation
            || at.Parent is IConversionOperation { Type: INamedTypeSymbol { DelegateInvokeMethod: not null } })
        {
            at = at.Parent;
        }
        return at;
    }

    // Handed to Levee's own (MapLeveeOperations, MCP's Principal) or a Host part's mapping: the mapping a request is made a caller by.
    private static bool Installed(IOperation operation)
    {
        var at = Outer(operation);
        return at.Parent switch
        {
            IArgumentOperation { Parameter: { } parameter } => (Levee(parameter.ContainingAssembly)
                    || (Roles.Of(parameter.ContainingAssembly) == Role.HostPart && parameter.ContainingSymbol is IMethodSymbol method
                        && HostPartAnalyzer.Mapping((method.ReducedFrom ?? method).OriginalDefinition)))
                && Slot(parameter.OriginalDefinition.Type),
            ISimpleAssignmentOperation { Target: IPropertyReferenceOperation { Property: var property } } assigned when ReferenceEquals(assigned.Value, at) =>
                Levee(property.ContainingAssembly) && Slot(property.OriginalDefinition.Type),
            _ => false,
        };
    }

    // Declared to answer a principal (Principal, or a task of one), not whatever a generic projection (Result.Map) is handed.
    private static bool Slot(ITypeSymbol type) =>
        type is INamedTypeSymbol { DelegateInvokeMethod.ReturnType: INamedTypeSymbol answer }
        && (IsLevee(answer, "Principal") || answer.TypeArguments.Length == 1 && answer.TypeArguments[0] is INamedTypeSymbol inner && IsLevee(inner, "Principal"));

    private static bool Levee(IAssemblySymbol? assembly) => assembly?.Name is "Levee" || assembly?.Name.StartsWith("Levee.", StringComparison.Ordinal) == true;

    /// <summary>
    /// Whether a delegate read goes on as one: handed on, stored where it's kept, returned. One invoked, discarded, asked about
    /// (null, its target) or kept in a local alone is no mapping by itself; the local is judged where it goes.
    /// </summary>
    private static bool Flows(IOperation operation)
    {
        var at = Outer(operation);
        return at.Parent switch
        {
            IInvocationOperation call when ReferenceEquals(call.Instance, at) => false,
            IMemberReferenceOperation member when ReferenceEquals(member.Instance, at) => false,
            IConditionalAccessOperation access when ReferenceEquals(access.Operation, at) => false,
            ISimpleAssignmentOperation { Target: IDiscardOperation or ILocalReferenceOperation } => false,
            IVariableInitializerOperation { Parent: IVariableDeclaratorOperation } => false,
            IExpressionStatementOperation or IConversionOperation or IBinaryOperation or IIsPatternOperation => false,
            IArgumentOperation { Parameter.Type: not INamedTypeSymbol { DelegateInvokeMethod: not null } } => false,
            _ => true,
        };
    }

    /// <summary>
    /// Whether a local holds a delegate read from the app's referenced code where it's used: its assignments before, in
    /// order, one read from there setting it and an overwrite on the use's own path clearing it.
    /// </summary>
    private static bool HoldsTheirs(ILocalReferenceOperation use) => HoldsTheirs(use, new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default));

    private static bool HoldsTheirs(ILocalReferenceOperation use, HashSet<ILocalSymbol> visiting)
    {
        if (!visiting.Add(use.Local))
        {
            return false;
        }
        var path = use.Syntax.AncestorsAndSelf().ToList();
        var holds = false;
        foreach (var (syntax, value) in Assignments(Root(use), use.Local).Where(a => a.Syntax.SpanStart < use.Syntax.SpanStart).OrderBy(a => a.Syntax.SpanStart))
        {
            if (Unwrapped(value) is ILocalReferenceOperation alias)
            {
                holds = HoldsTheirs(alias, visiting) || holds && !Overwrites(syntax, path);
                continue;
            }
            var from = Unwrapped(value) switch
            {
                IPropertyReferenceOperation property => property.Property.ContainingAssembly,
                IFieldReferenceOperation field => field.Field.ContainingAssembly,
                IInvocationOperation call => call.TargetMethod.ContainingAssembly,
                _ => null,
            };
            if (AppReferenced(from))
            {
                holds = true;
            }
            else if (Overwrites(syntax, path))
            {
                holds = false;
            }
        }
        return holds;
    }

    // Answers a principal, by its result or a parameter it sets.
    private static bool Answers(IMethodSymbol method) =>
        Principal(method.ReturnType) || method.Parameters.Any(p => p.RefKind is RefKind.Out or RefKind.Ref && Principal(p.Type));

    private static bool MayMake(Declaration kind, IMethodSymbol method) =>
        MayBe(kind, method.ReturnType) || method.Parameters.Any(p => p.RefKind is RefKind.Out or RefKind.Ref && MayBe(kind, p.Type));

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

    // A test's shared fixtures may hold its mapping and the principal it makes, as a Composition or Host may.
    private static bool AppReferenced(IAssemblySymbol? assembly) => assembly is not null && Roles.Of(assembly) is Role.Composition or Role.Host or Role.TestSupport;

    private static bool AnswersPrincipal(ITypeSymbol type) => type is INamedTypeSymbol { DelegateInvokeMethod: { } invoke } && Principal(invoke.ReturnType);

    private static readonly string[] PrincipalInterfaces =
        ["IScopedPrincipal", "IParentScopedPrincipal", "IMemberPrincipal", "IAccessLimitedPrincipal", "IGuestPrincipal", "IDelegatePrincipal"];

    // A principal, one of Levee's principals' interfaces, or a task or anything else generic of one.
    private static bool Principal(ITypeSymbol type) => type is INamedTypeSymbol named
        && (Derives(named) || PrincipalInterfaces.Any(i => IsLevee(named, i) || named.AllInterfaces.Any(a => IsLevee(a, i))) || named.TypeArguments.Any(Principal));

    /// <summary>
    /// Whether a value of <paramref name="type"/> can be a principal of the kind: one of it, its interface or one it
    /// extends, a principal a record of it could derive from (not sealed), or generic of one. A sealed record of another
    /// kind (AnonymousPrincipal, a person's) never is.
    /// </summary>
    private static bool MayBe(Declaration kind, ITypeSymbol? type) => type switch
    {
        ITypeParameterSymbol => true,
        INamedTypeSymbol { TypeKind: TypeKind.Interface } named => named.ToDisplayString() is var name && (name == kind.Interface || kind.Wider.Contains(name))
            || Implements(named, kind.Interface) || named.TypeArguments.Any(t => MayBe(kind, t)),
        INamedTypeSymbol named => Implements(named, kind.Interface) || (Derives(named) && !named.IsSealed) || named.TypeArguments.Any(t => MayBe(kind, t)),
        _ => false,
    };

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
    /// A principal of the kind made or named by the project's own code: <c>new</c>, <c>with</c>, <c>typeof</c>, a cast or a
    /// pattern to it, or a call or delegate whose type, type arguments or containing type's name one (a factory,
    /// <c>Factory&lt;TGuest&gt;.Make()</c>).
    /// </summary>
    private static bool Names(IOperation operation, Declaration kind) => operation switch
    {
        IInvocationOperation call => Mentions(call.Type, kind) || call.TargetMethod.TypeArguments.Any(t => Mentions(t, kind)) || Mentions(call.TargetMethod.ContainingType, kind),
        IMethodReferenceOperation reference => reference.Method.TypeArguments.Any(t => Mentions(t, kind)) || Mentions(reference.Method.ContainingType, kind),
        ITypeOfOperation named => Mentions(named.TypeOperand, kind),
        IConversionOperation conversion => !conversion.IsImplicit && Mentions(conversion.Type, kind),
        IPatternOperation pattern => Mentions(pattern.NarrowedType, kind),
        IIsTypeOperation tested => Mentions(tested.TypeOperand, kind),
        _ => Mentions(operation.Type, kind),
    };

    private static bool Mentions(ITypeSymbol? type, Declaration kind) => type switch
    {
        INamedTypeSymbol named => Implements(named, kind.Interface) || named.TypeArguments.Any(t => Mentions(t, kind)) || Mentions(named.ContainingType, kind),
        IArrayTypeSymbol array => Mentions(array.ElementType, kind),
        _ => false,
    };

    private static bool Implements(INamedTypeSymbol type, string @interface) => type.AllInterfaces.Any(i => i.ToDisplayString() == @interface);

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
            else if (Overwrites(syntax, path))
            {
                made = null;
            }
        }
        return made;
    }

    // An assignment on the use's own path: not inside a branch or loop the use isn't in.
    private static bool Overwrites(SyntaxNode assignment, List<SyntaxNode> path) =>
        assignment.Ancestors().FirstOrDefault(a => a is BlockSyntax or SwitchSectionSyntax || a is IfStatementSyntax or ElseClauseSyntax
            or ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax or ConditionalExpressionSyntax
            or BinaryExpressionSyntax { RawKind: (int)Microsoft.CodeAnalysis.CSharp.SyntaxKind.CoalesceExpression }) is var holder
        && (holder is null || holder is BlockSyntax && path.Contains(holder));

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
