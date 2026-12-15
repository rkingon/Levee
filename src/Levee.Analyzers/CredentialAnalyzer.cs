using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE125 where a credential is sealed: <c>Sealed&lt;T&gt;</c> named, or <c>Sealed.Of</c> called, with a <c>T</c> that isn't a
/// [Credential] record printed by Levee's generator, whose secrets a log or an exception would otherwise print. Its shape is
/// held where it's declared, by the generator. LEVEE216 where an operation reaching every holder hands on a credential it read.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CredentialAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.UnmarkedCredential, Descriptors.CredentialEveryHolder);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (Roles.Of(start.Options) == Role.None
                || start.Compilation.GetTypeByMetadataName("Levee.Sealed`1") is not { } sealedType
                || start.Compilation.GetTypeByMetadataName("Levee.Sealed") is not { } seal)
            {
                return;
            }
            start.RegisterSyntaxNodeAction(c =>
            {
                if (c.SemanticModel.GetSymbolInfo(c.Node, c.CancellationToken).Symbol is INamedTypeSymbol { TypeArguments.Length: 1 } named
                    && SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, sealedType))
                {
                    Check(c.ReportDiagnostic, c.Compilation, named.TypeArguments[0], c.Node.GetLocation());
                }
            }, SyntaxKind.GenericName);
            start.RegisterOperationAction(c =>
            {
                if (c.Operation is not IInvocationOperation { TargetMethod: { IsGenericMethod: true } method })
                {
                    return;
                }
                if (method.Name == "Of" && SymbolEqualityComparer.Default.Equals(method.ContainingType, seal))
                {
                    Check(c.ReportDiagnostic, c.Compilation, method.TypeArguments[0], c.Operation.Syntax.GetLocation());
                    return;
                }
                // A helper generic over what it seals is judged where it's given a type: each of its type parameters it seals,
                // as its signature says, by the type the call gives it.
                var definition = method.OriginalDefinition;
                for (var i = 0; i < definition.TypeParameters.Length; i++)
                {
                    if (Seals(definition.ReturnType, definition.TypeParameters[i], sealedType)
                        || definition.Parameters.Any(p => Seals(p.Type, definition.TypeParameters[i], sealedType)))
                    {
                        Check(c.ReportDiagnostic, c.Compilation, method.TypeArguments[i], c.Operation.Syntax.GetLocation());
                    }
                }
            }, OperationKind.Invocation);
            if (!Roles.IsTest(Roles.Of(start.Options)))
            {
                start.RegisterOperationAction(c => OnHandedOn(c, sealedType), OperationKind.Argument);
            }
        });
    }

    /// <summary>
    /// A credential read from a row (a member of a type <c>Sealed&lt;T&gt;</c>, read there, through a local it alone initializes,
    /// or matched by a pattern) handed by the handler of an operation reaching every holder's rows to what opens one: a port of
    /// the app's (an adapter is handed a credential to send with it, the conventional shape), Levee.Http's credential, or the
    /// handover. Opened there, it's refused as it runs whatever row it's on, so the build says so. A helper of the handler's
    /// own, or a framework's interface, only looks at it; one newly sealed (<c>Sealed.Of</c>) is a rotation's.
    /// </summary>
    private static void OnHandedOn(OperationAnalysisContext context, INamedTypeSymbol sealedType)
    {
        var argument = (IArgumentOperation)context.Operation;
        if (argument.Parent is not IInvocationOperation { TargetMethod: { } callee }
            || !Opens(callee, context.Compilation)
            || Read(argument.Value) is not { } read
            || read.Type is not INamedTypeSymbol { TypeArguments.Length: 1 } type || !SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, sealedType)
            || context.ContainingSymbol is not IMethodSymbol { ContainingType: { } handler } method
            || EveryHolder(handler, method) is not { } operation)
        {
            return;
        }
        context.ReportDiagnostic(Diagnostic.Create(Descriptors.CredentialEveryHolder, argument.Syntax.GetLocation(), handler.Name, operation.Name,
            argument.Value.Syntax.ToString(), $"{callee.ContainingType.Name}.{callee.Name}"));
    }

    /// <summary>What's handed a credential to open it: a port the app declares, or Levee's own ways to one.</summary>
    private static bool Opens(IMethodSymbol callee, Compilation compilation) =>
        callee.ContainingType.ToDisplayString() is "Levee.Http.ProviderCredential" or "Levee.ICredentialHandover"
        || (callee.ContainingType.TypeKind == TypeKind.Interface
            && (SymbolEqualityComparer.Default.Equals(callee.ContainingAssembly, compilation.Assembly) || Roles.Of(callee.ContainingAssembly) != Role.None));

    /// <summary>
    /// The member read <paramref name="value"/> is: directly, as a local its declaration alone initializes, or as a pattern's
    /// variable matching a member (<c>is { Key: { } key }</c>); null for anything else.
    /// </summary>
    private static IOperation? Read(IOperation value)
    {
        while (value is IConversionOperation conversion)
        {
            value = conversion.Operand;
        }
        if (value is not ILocalReferenceOperation local)
        {
            return value is IPropertyReferenceOperation or IFieldReferenceOperation ? value : null;
        }
        var declared = local.Local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
        if (declared is null || Written(local.Local, declared, value.SemanticModel))
        {
            return null;
        }
        return declared switch
        {
            VariableDeclaratorSyntax { Initializer.Value: { } initial } when value.SemanticModel?.GetOperation(initial) is { } initialized => Read(initialized),
            SingleVariableDesignationSyntax { Parent: (RecursivePatternSyntax or DeclarationPatternSyntax or VarPatternSyntax) and { Parent: SubpatternSyntax matched } }
                when matched.ExpressionColon is not null || matched.NameColon is not null => value,
            _ => null,
        };
    }

    /// <summary>Whether <paramref name="local"/> is assigned anywhere after its declaration, which a read of its initial value can't follow.</summary>
    private static bool Written(ILocalSymbol local, SyntaxNode declared, SemanticModel? model) =>
        model is null
        || declared.FirstAncestorOrSelf<MemberDeclarationSyntax>() is not { } member
        || member.DescendantNodes().OfType<AssignmentExpressionSyntax>().Any(a => a.Left is IdentifierNameSyntax { Identifier.ValueText: var name }
            && name == local.Name && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(a.Left).Symbol, local));

    /// <summary>
    /// The operation reaching every holder's rows (<c>Holders = Holders.Any</c>) whose handling <paramref name="method"/> is: the
    /// HandleAsync implementing its handler, implicitly or explicitly, or any method of a handler handling no other operation.
    /// </summary>
    private static INamedTypeSymbol? EveryHolder(INamedTypeSymbol handler, IMethodSymbol method)
    {
        var handled = handler.AllInterfaces.Where(i => Known.Is(i, "IOperationHandler", 2)).ToList();
        var every = handled.Where(i => i.TypeArguments[0].GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == Known.OperationAttribute
            && a.NamedArguments.Any(n => n.Key == "Holders" && n.Value.Value is 1))).ToList();
        if (every.Count == 0)
        {
            return null;
        }
        if (every.Count == handled.Count)
        {
            return (INamedTypeSymbol)every[0].TypeArguments[0];
        }
        return every.FirstOrDefault(i => i.GetMembers("HandleAsync").Any(m => SymbolEqualityComparer.Default.Equals(handler.FindImplementationForInterfaceMember(m), method)))
            ?.TypeArguments[0] as INamedTypeSymbol;
    }

    /// <summary>Whether <paramref name="type"/> is, or holds as a type argument, a <c>Sealed&lt;T&gt;</c> of <paramref name="parameter"/>.</summary>
    private static bool Seals(ITypeSymbol type, ITypeParameterSymbol parameter, INamedTypeSymbol sealedType) => type is INamedTypeSymbol named
        && ((SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, sealedType) && SymbolEqualityComparer.Default.Equals(named.TypeArguments[0], parameter))
            || named.TypeArguments.Any(a => Seals(a, parameter, sealedType)));

    private static void Check(Action<Diagnostic> report, Compilation compilation, ITypeSymbol credential, Location location)
    {
        // A helper generic over what it seals (Levee's own factories, an app's) is judged where it's given a type.
        if (credential is not INamedTypeSymbol type || credential.TypeKind == TypeKind.Error)
        {
            return;
        }
        var name = type.ToDisplayString();
        if (!type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == OperationGenerator.CredentialAttribute))
        {
            report(Diagnostic.Create(Descriptors.UnmarkedCredential, location, name, "it isn't marked [Credential], so nothing holds it to text alone or keeps its secrets out of how it prints",
                OperationGenerator.CredentialShape(type.Name)));
            return;
        }
        if (!SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly)
            && !type.ContainingAssembly.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "Levee.LeveeCredentialAttribute"
                && a.ConstructorArguments.FirstOrDefault().Value is INamedTypeSymbol published && SymbolEqualityComparer.Default.Equals(published, type)))
        {
            report(Diagnostic.Create(Descriptors.UnmarkedCredential, location, name,
                $"{type.ContainingAssembly.Name} was built without Levee's generator writing how it prints, so its secrets may print",
                $"give {type.ContainingAssembly.Name} its role (<LeveeRole> in its project file) and build it with Levee, whose generator writes {type.Name}'s printing; "
                + "or declare the credential in a project that does"));
        }
    }
}
