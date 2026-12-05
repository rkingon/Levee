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
/// held where it's declared, by the generator.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CredentialAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.UnmarkedCredential);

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
        });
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
