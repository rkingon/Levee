using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Levee.Analyzers;

public sealed partial class OperationGenerator
{
    /// <summary>A call on AddLeveeIdentity that declares a caller the app's mapping must make, and the key its declarers are published under.</summary>
    internal sealed record Declaring(string Metadata, string Container, string Method)
    {
        public bool Is(IMethodSymbol method) => method.Name == Method && method.ContainingType?.ToDisplayString() == Container;
    }

    internal static readonly Declaring Guests = new("Levee.SignIn.Guests", "Levee.Identity.SignInMethods", "Guests");

    internal static readonly Declaring ThirdPartyClients = new("Levee.SignIn.ThirdPartyClients", "Levee.Identity.LeveeIdentityOptions", "ThirdPartyClients");

    internal static readonly Declaring StaffDelegates = new("Levee.SignIn.StaffDelegates", "Levee.Identity.LeveeThirdPartyClients", "Staff");

    internal static readonly Declaring ParentDelegates = new("Levee.SignIn.ParentDelegates", "Levee.Identity.LeveeThirdPartyClients", "ParentConnections");

    /// <summary>A member as an assembly that calls it names it: an extension by its declaration, a generic one unbound.</summary>
    internal static string? MemberId(IMethodSymbol method) => (method.ReducedFrom ?? method).OriginalDefinition.GetDocumentationCommentId();

    /// <summary>The members the Compositions, Host parts and TestSupport fixtures a project references publish as declaring under <paramref name="key"/>.</summary>
    internal static ImmutableHashSet<string> Published(Compilation compilation, string key) =>
        compilation.SourceModule.ReferencedAssemblySymbols
            .Where(a => Roles.Of(a) is Role.Composition or Role.HostPart or Role.TestSupport)
            .SelectMany(a => a.GetAttributes())
            .Where(a => a.AttributeClass?.ToDisplayString() == "System.Reflection.AssemblyMetadataAttribute" && a.ConstructorArguments.Length == 2
                && Equals(a.ConstructorArguments[0].Value, key))
            .Select(a => a.ConstructorArguments[1].Value as string)
            .OfType<string>()
            .ToImmutableHashSet(StringComparer.Ordinal);

    /// <summary>
    /// In a Composition, a Host part or TestSupport, the Host's or test's build can't see what its members run. So each member whose body
    /// declares guests, third-party clients or staff's connections, or calls a member that does (its own, or one a Composition it references
    /// publishes), or hands one on as a callback, is published: the Host or test calling it declares them, and its mapping
    /// is judged for them (LEVEE178, LEVEE180). One that does so only on a branch (a flag its caller passes) isn't: a caller
    /// may turn them off.
    /// </summary>
    private static void PublishDeclarers(StringBuilder source, Compilation compilation, Role role)
    {
        if (role is not (Role.Composition or Role.HostPart or Role.TestSupport))
        {
            return;
        }
        var uses = new Dictionary<IMethodSymbol, HashSet<IMethodSymbol>>(SymbolEqualityComparer.Default);
        foreach (var tree in compilation.SyntaxTrees)
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var node in tree.GetRoot().DescendantNodes())
            {
                var used = node switch
                {
                    BaseObjectCreationExpressionSyntax => [model.GetSymbolInfo(node).Symbol as IMethodSymbol],
                    SimpleNameSyntax name => Used(model.GetSymbolInfo(name).Symbol, name, model),
                    _ => [],
                };
                if (used.All(u => u is null) || Branched(node) || Member(model.GetEnclosingSymbol(node.SpanStart)) is not { } member)
                {
                    continue;
                }
                if (!uses.TryGetValue(member, out var set))
                {
                    uses[member] = set = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
                }
                foreach (var method in used.OfType<IMethodSymbol>())
                {
                    set.Add((method.ReducedFrom ?? method).OriginalDefinition);
                }
            }
        }
        foreach (var declaring in new[] { Guests, ThirdPartyClients, StaffDelegates, ParentDelegates })
        {
            var published = Published(compilation, declaring.Metadata);
            var declarers = new HashSet<IMethodSymbol>(uses.Where(u => u.Value.Any(m => declaring.Is(m) || MemberId(m) is { } id && published.Contains(id))).Select(u => u.Key),
                SymbolEqualityComparer.Default);
            for (var grew = true; grew;)
            {
                grew = false;
                foreach (var use in uses)
                {
                    if (!declarers.Contains(use.Key) && use.Value.Any(declarers.Contains))
                    {
                        grew = declarers.Add(use.Key);
                    }
                }
            }
            foreach (var id in declarers.Where(d => d.DeclaredAccessibility != Accessibility.Private).Select(MemberId).OfType<string>().OrderBy(i => i, StringComparer.Ordinal))
            {
                source.AppendLine($"[assembly: global::System.Reflection.AssemblyMetadata({Literal(declaring.Metadata)}, {Literal(id)})]");
            }
        }
    }

    // A method called, or handed on as a callback (a method group captured and kept is no call); a property's accessors.
    private static IMethodSymbol?[] Used(ISymbol? symbol, SimpleNameSyntax name, SemanticModel model) => symbol switch
    {
        IMethodSymbol method when Called(name) || Handed(name, model) => [method],
        IPropertySymbol property => [property.GetMethod, property.SetMethod],
        _ => [],
    };

    private static bool Called(SimpleNameSyntax name) => Named(name).Parent is InvocationExpressionSyntax;

    // Handed on, or kept in a local that is: `Action<...> setup = Guests; AddLeveeIdentity(..., setup)`.
    private static bool Handed(SimpleNameSyntax name, SemanticModel model) => Named(name).Parent switch
    {
        ArgumentSyntax => true,
        EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator } when model.GetDeclaredSymbol(declarator) is ILocalSymbol local =>
            declarator.Ancestors().OfType<BlockSyntax>().LastOrDefault() is { } body && body.DescendantNodes().OfType<IdentifierNameSyntax>()
                .Any(i => i.Parent is ArgumentSyntax && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(i).Symbol, local)),
        _ => false,
    };

    // On a branch of the member's body, not run whenever it is.
    private static bool Branched(SyntaxNode node) =>
        node.Ancestors().TakeWhile(a => a is not BaseMethodDeclarationSyntax and not AccessorDeclarationSyntax and not LocalFunctionStatementSyntax)
            .Any(a => a is IfStatementSyntax or ElseClauseSyntax or SwitchSectionSyntax or SwitchExpressionArmSyntax or ConditionalExpressionSyntax
                or ConditionalAccessExpressionSyntax or CatchClauseSyntax or ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax
                or BinaryExpressionSyntax { RawKind: (int)Microsoft.CodeAnalysis.CSharp.SyntaxKind.LogicalAndExpression or (int)Microsoft.CodeAnalysis.CSharp.SyntaxKind.LogicalOrExpression or (int)Microsoft.CodeAnalysis.CSharp.SyntaxKind.CoalesceExpression });

    // The whole of what names it: `Setup.Guests`, not `Guests` alone.
    private static ExpressionSyntax Named(SimpleNameSyntax name) => name.Parent is MemberAccessExpressionSyntax access && access.Name == name ? access : name;

    // What runs a lambda's or local function's body: the member it's written in.
    private static IMethodSymbol? Member(ISymbol? symbol)
    {
        while (symbol is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction or MethodKind.LocalFunction })
        {
            symbol = symbol.ContainingSymbol;
        }
        return symbol as IMethodSymbol;
    }
}
