using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE235 where a module of Levee's own is configured (<c>o.Webhooks(...)</c>) and its package isn't referenced: the call
/// doesn't bind (CS1061), and the compiler can't say which package declares it. <c>LeveeOptions</c> names each module's
/// options and its package, so the build says which reference composes it. The same where a Host or the Tool calls what a
/// module's Host side declares (<c>AddLeveeIdentity</c>, <c>LeveeIdentitySetup</c>) without referencing it.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ModuleOptionsAnalyzer : DiagnosticAnalyzer
{
    private const string Options = "Levee.LeveeOptions";

    private const string ModuleOptionsAttribute = "Levee.ModuleOptionsAttribute";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.OptionsUncomposed, Descriptors.HostSideUnreferenced);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (Roles.Of(start.Options) == Role.None)
            {
                return;
            }
            var referenced = new HashSet<string>(start.Compilation.ReferencedAssemblyNames.Select(a => a.Name), StringComparer.Ordinal);
            var members = LeveeModules.HostSides.Where(h => !referenced.Contains(h.Host))
                .SelectMany(h => h.Members.Select(m => (Side: h, Member: m)))
                .ToDictionary(m => m.Member.Name, StringComparer.Ordinal);
            if (members.Count > 0)
            {
                start.RegisterSyntaxNodeAction(c => OnHostSide(c, members), SyntaxKind.SimpleMemberAccessExpression);
            }
            // A side's choices in the Host's generated activation, whose slot is generated only where the side is referenced.
            var choices = HostChoices.Where(c => !referenced.Contains(c.Value.Host)).ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);
            if (choices.Count > 0)
            {
                start.RegisterSyntaxNodeAction(c => OnHostChoice(c, choices), SyntaxKind.SimpleMemberAccessExpression);
            }
            if (start.Compilation.GetTypeByMetadataName(Options) is not { } options)
            {
                return;
            }
            var modules = options.GetAttributes().Where(a => a.AttributeClass?.ToDisplayString() == ModuleOptionsAttribute && a.ConstructorArguments.Length == 2)
                .Select(a => (Method: a.ConstructorArguments[0].Value as string, Package: a.ConstructorArguments[1].Value as string))
                .Where(m => m.Method is not null && m.Package is not null)
                .ToDictionary(m => m.Method!, m => m.Package!, StringComparer.Ordinal);
            start.RegisterSyntaxNodeAction(c => OnCall(c, options, modules, referenced), SyntaxKind.InvocationExpression);
        });
    }

    private static void OnCall(SyntaxNodeAnalysisContext context, INamedTypeSymbol options, Dictionary<string, string> modules, HashSet<string> referenced)
    {
        var call = (InvocationExpressionSyntax)context.Node;
        if (call.Expression is not MemberAccessExpressionSyntax { Name: { } name } member
            || !modules.TryGetValue(name.Identifier.ValueText, out var package)
            // A package referenced is a call that failed for another reason (its arguments), which the compiler says.
            || referenced.Contains(package)
            || context.SemanticModel.GetSymbolInfo(member, context.CancellationToken) is { Symbol: not null } or { CandidateSymbols.Length: > 0 }
            || !OnOptions(member.Expression, context.SemanticModel, options, modules, context.CancellationToken))
        {
            return;
        }
        context.ReportDiagnostic(Diagnostic.Create(Descriptors.OptionsUncomposed, name.GetLocation(), context.Compilation.AssemblyName, name.Identifier.ValueText, package));
    }

    /// <summary>
    /// A member access that didn't bind, naming what a Host side declares: an extension on the type it extends
    /// (<c>services.AddLeveeIdentity(...)</c>), or the static class itself (<c>LeveeIdentitySetup.MigrateAsync(...)</c>).
    /// </summary>
    private static void OnHostSide(SyntaxNodeAnalysisContext context, Dictionary<string, (LeveeModules.HostSide Side, LeveeModules.HostMember Member)> members)
    {
        var member = (MemberAccessExpressionSyntax)context.Node;
        var model = context.SemanticModel;
        var ct = context.CancellationToken;
        SimpleNameSyntax name;
        if (member.Expression is IdentifierNameSyntax { Identifier.ValueText: var type } named && members.TryGetValue(type, out var found) && found.Member.Receiver is null)
        {
            name = named;
            if (model.GetSymbolInfo(named, ct) is { Symbol: not null } or { CandidateSymbols.Length: > 0 })
            {
                return;
            }
        }
        else if (members.TryGetValue(member.Name.Identifier.ValueText, out found) && found.Member.Receiver is { } receiver
            && member.Parent is InvocationExpressionSyntax && Unbound(member, model, ct) && Receives(member.Expression, receiver, model, members, ct))
        {
            name = member.Name;
        }
        else
        {
            return;
        }
        context.ReportDiagnostic(Diagnostic.Create(Descriptors.HostSideUnreferenced, name.GetLocation(), context.Compilation.AssemblyName, name.Identifier.ValueText,
            found.Side.Host, found.Side.Module));
    }

    /// <summary>Each side's choice in <c>AddLeveeHost</c>, by the option's name: the Host side declaring it and its module's package.</summary>
    private static readonly Dictionary<string, LeveeModules.HostSide> HostChoices = new(StringComparer.Ordinal)
    {
        ["Identity"] = LeveeModules.HostSides.Single(h => h.Host == "Levee.Identity.Host"),
        ["ApiKeys"] = LeveeModules.HostSides.Single(h => h.Host == "Levee.ApiAccess.Host"),
        ["Webhook"] = LeveeModules.HostSides.Single(h => h.Host == "Levee.Inbound.Host"),
    };

    /// <summary>
    /// A choice in <c>AddLeveeHost</c>'s options that didn't bind (<c>o.Identity(...)</c>): its slot is generated where the Host
    /// references the side, so without it the compiler can't say which package declares it.
    /// </summary>
    private static void OnHostChoice(SyntaxNodeAnalysisContext context, Dictionary<string, LeveeModules.HostSide> choices)
    {
        var member = (MemberAccessExpressionSyntax)context.Node;
        if (!choices.TryGetValue(member.Name.Identifier.ValueText, out var side) || member.Parent is not InvocationExpressionSyntax
            || !Unbound(member, context.SemanticModel, context.CancellationToken) || !OnHostOptions(member.Expression))
        {
            return;
        }
        context.ReportDiagnostic(Diagnostic.Create(Descriptors.HostSideUnreferenced, member.Name.GetLocation(), context.Compilation.AssemblyName,
            member.Name.Identifier.ValueText, side.Host, side.Module));
    }

    /// <summary>
    /// Whether <paramref name="receiver"/> is the options <c>AddLeveeHost</c> hands its lambda (<c>o</c> in
    /// <c>builder.AddLeveeHost(host => host.Identity(...))</c>), directly or through the choices chained on it.
    /// </summary>
    private static bool OnHostOptions(ExpressionSyntax receiver)
    {
        while (receiver is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax inner })
        {
            receiver = inner.Expression;
        }
        return receiver is IdentifierNameSyntax { Identifier.ValueText: var name } && receiver.Ancestors().OfType<LambdaExpressionSyntax>().FirstOrDefault() is { } lambda
            && (lambda is SimpleLambdaExpressionSyntax simple ? simple.Parameter.Identifier.ValueText == name
                : lambda is ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters.Count: 1 } parenthesized && parenthesized.ParameterList.Parameters[0].Identifier.ValueText == name)
            && lambda.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax
                { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "AddLeveeHost" } } } };
    }

    private static bool Unbound(MemberAccessExpressionSyntax member, SemanticModel model, CancellationToken ct) =>
        model.GetSymbolInfo(member, ct) is { Symbol: null, CandidateSymbols.Length: 0 };

    /// <summary>
    /// Whether <paramref name="expression"/> is of <paramref name="receiver"/>, or a Host side's call that didn't bind answering
    /// it (<c>AddLeveeIdentity(...).AddLeveeApiKeys()</c>), so each in the chain is told of.
    /// </summary>
    private static bool Receives(ExpressionSyntax expression, string receiver, SemanticModel model,
        Dictionary<string, (LeveeModules.HostSide Side, LeveeModules.HostMember Member)> members, CancellationToken ct)
    {
        if (model.GetTypeInfo(expression, ct).Type is { TypeKind: not TypeKind.Error } type)
        {
            return Is(type, receiver);
        }
        return expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax inner }
            && members.TryGetValue(inner.Name.Identifier.ValueText, out var called) && called.Member is { Receiver: { } its, Returns: { } returns }
            && returns == receiver && Unbound(inner, model, ct) && Receives(inner.Expression, its, model, members, ct);
    }

    private static bool Is(ITypeSymbol type, string receiver)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            if (t.ToDisplayString() == receiver)
            {
                return true;
            }
        }
        return type.AllInterfaces.Any(i => i.ToDisplayString() == receiver);
    }

    /// <summary>
    /// Whether <paramref name="receiver"/> is the options, or a call configuring a module that didn't bind on them, whose answer
    /// the compiler can't type: the chain's later modules are each told of too.
    /// </summary>
    private static bool OnOptions(ExpressionSyntax receiver, SemanticModel model, INamedTypeSymbol options, Dictionary<string, string> modules, CancellationToken ct) =>
        SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(receiver, ct).Type, options)
        || (receiver is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax inner } && modules.ContainsKey(inner.Name.Identifier.ValueText)
            && model.GetSymbolInfo(inner, ct).Symbol is null && OnOptions(inner.Expression, model, options, modules, ct));
}
