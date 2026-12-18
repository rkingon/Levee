using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE212: where Levee.Invitations is composed, its staff's invite to an organization (<c>levee.invitations.invite</c>) is
/// served, and an organization's invitation is delivered only by <c>DeliverToParents</c>: a composition declaring <c>Deliver</c>
/// alone would make one and never send it, so the Host refuses to start. The build says so where it sees the whole
/// configuration, each <c>o.Invitations(i =&gt; ...)</c> a lambda that hands its options to nothing else; one configured in a
/// helper, a method group, or read as the app runs is the start's to refuse.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class InvitationDeliveryAnalyzer : DiagnosticAnalyzer
{
    private const string Options = "Levee.InvitationOptions";
    private const string Extensions = "Levee.InvitationOptionsExtensions";
    private const string Invite = "Levee.Admin.InviteMember";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.ParentDeliveryUndeclared);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var role = Roles.Of(start.Options);
            if (role == Role.None || Roles.IsTest(role)
                || start.Compilation.GetTypeByMetadataName(Options) is not { } options
                || start.Compilation.GetTypeByMetadataName(Extensions) is not { } extensions
                || start.Compilation.GetTypeByMetadataName(Invite) is not { } invite
                || !Served(start.Compilation, invite))
            {
                return;
            }
            var unseen = 0;
            var parents = 0;
            var partitions = new ConcurrentBag<(Location At, string Operation)>();
            start.RegisterOperationAction(c => Known.Unless(c, () =>
            {
                var call = (IInvocationOperation)c.Operation;
                var method = call.TargetMethod;
                if (SymbolEqualityComparer.Default.Equals(method.ContainingType, options) && method.Name == "DeliverToParents")
                {
                    Interlocked.Exchange(ref parents, 1);
                }
                if (!SymbolEqualityComparer.Default.Equals(method.ContainingType, extensions) || method.Name != "Invitations")
                {
                    return;
                }
                if (call.Arguments.FirstOrDefault(a => a.Parameter?.Name == "configure")?.Value is not IDelegateCreationOperation { Target: IAnonymousFunctionOperation lambda }
                    || lambda.Symbol.Parameters.FirstOrDefault() is not { } configured
                    || HandsOn(lambda, configured, options))
                {
                    Interlocked.Exchange(ref unseen, 1);
                    return;
                }
                foreach (var deliver in lambda.Body.Descendants().OfType<IInvocationOperation>()
                    .Where(i => SymbolEqualityComparer.Default.Equals(i.TargetMethod.ContainingType, options) && i.TargetMethod.Name == "Deliver"))
                {
                    partitions.Add((deliver.Syntax.GetLocation(), deliver.TargetMethod.TypeArguments.FirstOrDefault()?.Name ?? "its operation"));
                }
            }), OperationKind.Invocation);
            start.RegisterCompilationEndAction(end =>
            {
                if (Volatile.Read(ref unseen) == 1 || Volatile.Read(ref parents) == 1)
                {
                    return;
                }
                foreach (var (at, operation) in partitions)
                {
                    end.ReportDiagnostic(Diagnostic.Create(Descriptors.ParentDeliveryUndeclared, at, operation));
                }
            });
        });
    }

    /// <summary>Whether a module referenced handles the staff's invite, as Levee.Invitations declares it does.</summary>
    private static bool Served(Compilation compilation, INamedTypeSymbol invite) =>
        compilation.SourceModule.ReferencedAssemblySymbols.Any(a => a.GetAttributes().Any(attribute =>
            attribute.AttributeClass?.ToDisplayString() == Known.HandlesAttribute
            && attribute.ConstructorArguments.FirstOrDefault().Value is INamedTypeSymbol handled && SymbolEqualityComparer.Default.Equals(handled, invite)));

    /// <summary>
    /// Whether <paramref name="lambda"/> hands its options to anything but their own methods: a helper that may declare what
    /// the build can't see.
    /// </summary>
    private static bool HandsOn(IAnonymousFunctionOperation lambda, IParameterSymbol configured, INamedTypeSymbol options) =>
        lambda.Body.Descendants().OfType<IParameterReferenceOperation>().Any(reference => SymbolEqualityComparer.Default.Equals(reference.Parameter, configured)
            && !(reference.Parent is IInvocationOperation { Instance: var instance, TargetMethod.ContainingType: var type }
                && instance == reference && SymbolEqualityComparer.Default.Equals(type, options)));
}
