using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE290: only a read keeps its answer, and how it's kept is said only of one that does. LEVEE291: a kept answer's time is
/// its reply's, said by KeepFor in the kept action's own read, which is static, and said at least once. LEVEE292: a kept
/// action's request carries no secret but its credential, since its key is made of the request.
/// </summary>
/// <remarks>
/// A secret is followed as far as the action's body and the methods of its own class it calls: a read of a member marked
/// [Secret] anywhere there, but in what makes its credential, and a body record holding one.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class KeptAnswerAnalyzer : DiagnosticAnalyzer
{
    private const string ActionAttribute = "Levee.Http.ProviderActionAttribute";
    private const string ProviderReply = "Levee.Http.ProviderReply";
    private const string Keeping = "Levee.Http.ProviderKeeping";
    private const string ProviderRequest = "Levee.Http.ProviderRequest";
    private const string ProviderCredential = "Levee.Http.ProviderCredential";

    // Levee.Http.Acts.Reads.
    private const int Reads = 0;

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Descriptors.KeptChange, Descriptors.KeptUndeclared, Descriptors.KeepForUnkept, Descriptors.KeptWithoutTime,
            Descriptors.KeptReadNotStatic, Descriptors.KeptSecret);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var role = Roles.Of(start.Options);
            if (role == Role.None || Roles.IsTest(role) || !Roles.UsesLevee(start.Compilation) || start.Compilation.GetTypeByMetadataName(ActionAttribute) is null)
            {
                return;
            }
            start.RegisterSymbolAction(OnAction, SymbolKind.Method);
            start.RegisterOperationBlockAction(OnBlock);
            var secrets = new Secrets();
            start.RegisterOperationBlockAction(secrets.OnBlock);
            start.RegisterCompilationEndAction(secrets.Report);
        });
    }

    private static readonly string[] Hows = ["KeepsAcrossScopes", "KeepsVersion"];

    private static AttributeData? Declared(ISymbol method) =>
        method.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == ActionAttribute);

    private static bool Named(AttributeData attribute, string name) =>
        attribute.NamedArguments.Any(n => n.Key == name && n.Value.Value is true or (int and not 0));

    private static void OnAction(SymbolAnalysisContext context)
    {
        if (Declared(context.Symbol) is not { } attribute || attribute.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation() is not { } at)
        {
            return;
        }
        var name = attribute.ConstructorArguments.FirstOrDefault().Value as string ?? context.Symbol.Name;
        var acts = attribute.ConstructorArguments.Length > 1 && attribute.ConstructorArguments[1].Value is int value ? value : Reads;
        if (Named(attribute, "Keeps"))
        {
            if (acts != Reads)
            {
                var actsName = attribute.ConstructorArguments[1].Type is INamedTypeSymbol actsType
                    ? actsType.GetMembers().OfType<IFieldSymbol>().FirstOrDefault(f => f.HasConstantValue && Equals(f.ConstantValue, acts))?.Name ?? acts.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : acts.ToString(System.Globalization.CultureInfo.InvariantCulture);
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.KeptChange, at, context.Symbol.Name, actsName, name));
            }
            return;
        }
        foreach (var how in Hows.Where(n => Named(attribute, n)))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.KeptUndeclared, at, context.Symbol.Name, how, name));
        }
    }

    private static void OnBlock(OperationBlockAnalysisContext context)
    {
        if (context.OperationBlocks.Any(b => Known.IsLeveeGenerated(b.Syntax.SyntaxTree)))
        {
            return;
        }
        var owner = context.OwningSymbol as IMethodSymbol;
        var kept = owner is not null && Declared(owner) is { } attribute && Named(attribute, "Keeps");
        var invocations = context.OperationBlocks.SelectMany(b => b.DescendantsAndSelf()).OfType<IInvocationOperation>().ToList();
        var keepFors = invocations.Where(IsKeepFor).ToList();
        if (!kept)
        {
            foreach (var keepFor in keepFors)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.KeepForUnkept, keepFor.Syntax.GetLocation(), owner?.Name ?? "This code"));
            }
            return;
        }
        var location = owner!.Locations.FirstOrDefault() ?? Location.None;
        var reads = invocations.Where(i => i.TargetMethod.Name == "SendAsync" && i.TargetMethod.Parameters.Any(p => IsKeptRead(p.Type)))
            .Select(send => (Send: send, Read: send.Arguments.FirstOrDefault(a => a.Parameter is { } p && IsKeptRead(p.Type))?.Value)).ToList();
        // A read written elsewhere (a method group) is refused as not the action's own: its KeepFor is reported there.
        foreach (var (send, read) in reads)
        {
            if (Unwrapped(read) is not (IDelegateCreationOperation { Target: IAnonymousFunctionOperation { Symbol.IsStatic: true } } or IAnonymousFunctionOperation { Symbol.IsStatic: true }))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.KeptReadNotStatic, read?.Syntax.GetLocation() ?? send.Syntax.GetLocation(), owner.Name));
            }
        }
        if (keepFors.Count == 0 && !reads.Any(r => Unwrapped(r.Read) is IDelegateCreationOperation { Target: IMethodReferenceOperation }))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.KeptWithoutTime, location, owner.Name));
        }
    }

    /// <summary>What each method reads of a secret outside its credential, and which of its own class's methods it calls: judged for each kept action once all are seen.</summary>
    private sealed class Secrets
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<IMethodSymbol, (List<(string What, Location At)> Read, List<(IMethodSymbol Called, Location At)> Calls, bool Kept)> _methods =
            new(SymbolEqualityComparer.Default);

        public void OnBlock(OperationBlockAnalysisContext context)
        {
            if (context.OwningSymbol is not IMethodSymbol method || method.ContainingType is not { } owner || context.OperationBlocks.Any(b => Known.IsLeveeGenerated(b.Syntax.SyntaxTree)))
            {
                return;
            }
            var read = new List<(string What, Location At)>();
            var calls = new List<(IMethodSymbol Called, Location At)>();
            foreach (var block in context.OperationBlocks)
            {
                foreach (var operation in block.DescendantsAndSelf())
                {
                    if (InCredential(operation, block))
                    {
                        continue;
                    }
                    switch (operation)
                    {
                        case IMemberReferenceOperation { Member: IPropertySymbol or IFieldSymbol } member
                            when member.Member.ContainingType is { } holder && OperationGenerator.MarkedSecret(holder, member.Member):
                            read.Add(($"{holder.Name}.{member.Member.Name}", operation.Syntax.GetLocation()));
                            break;
                        case IInvocationOperation { TargetMethod: { ContainingType: { } type } factory }
                            when factory.TypeArguments.Length == 1 && type.ToDisplayString() == ProviderRequest && factory.Name is "Post" or "Put" or "Patch" or "Delete" or "PostForm"
                                && OperationGenerator.SecretIn(factory.TypeArguments[0], OperationGenerator.Walked(), "") is { } path:
                            read.Add(($"{factory.TypeArguments[0].Name}.{path}", operation.Syntax.GetLocation()));
                            break;
                        case IInvocationOperation { TargetMethod: { } called }
                            when SymbolEqualityComparer.Default.Equals(called.ContainingType?.OriginalDefinition, owner.OriginalDefinition)
                                && !SymbolEqualityComparer.Default.Equals(called.OriginalDefinition, method.OriginalDefinition):
                            calls.Add((called.OriginalDefinition, operation.Syntax.GetLocation()));
                            break;
                    }
                }
            }
            _methods[method.OriginalDefinition] = (read, calls, Declared(method) is { } attribute && Named(attribute, "Keeps"));
        }

        public void Report(CompilationAnalysisContext context)
        {
            foreach (var entry in _methods.Where(m => m.Value.Kept))
            {
                var (action, facts) = (entry.Key, entry.Value);
                foreach (var (what, at) in facts.Read)
                {
                    context.ReportDiagnostic(Diagnostic.Create(Descriptors.KeptSecret, at, action.Name, what));
                }
                foreach (var (called, at) in facts.Calls)
                {
                    if (_methods.TryGetValue(called, out var helper) && !helper.Kept && helper.Read.Count > 0)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(Descriptors.KeptSecret, at, action.Name, $"{helper.Read[0].What}, through {called.Name}"));
                    }
                }
            }
        }
    }

    /// <summary>Whether <paramref name="operation"/> is inside what makes the request's credential: a ProviderCredential factory's or WithCredential's arguments.</summary>
    private static bool InCredential(IOperation operation, IOperation root)
    {
        for (var at = operation.Parent; at is not null && at != root.Parent; at = at.Parent)
        {
            if (at is IInvocationOperation { TargetMethod: { } method }
                && (method.ContainingType?.ToDisplayString() == ProviderCredential || (method.Name == "WithCredential" && method.ContainingType?.ToDisplayString() == ProviderRequest)))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsKeepFor(IInvocationOperation invocation) =>
        invocation.TargetMethod is { Name: "KeepFor", ContainingType: { } type } && type.ToDisplayString() is ProviderReply or Keeping;

    private static bool IsKeptRead(ITypeSymbol type) =>
        type is INamedTypeSymbol { Name: "Func", TypeArguments.Length: 2 } func && func.TypeArguments[1] is INamedTypeSymbol returned
        && returned.OriginalDefinition.MetadataName == "Kept`1" && returned.ContainingNamespace?.ToDisplayString() == "Levee.Http";

    private static IOperation? Unwrapped(IOperation? operation)
    {
        while (operation is IConversionOperation conversion)
        {
            operation = conversion.Operand;
        }
        return operation;
    }
}
