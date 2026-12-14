using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE186: a module's model reaches the unit of work only through the app's context. An Adapter project referencing a
/// module's Adapters maps it in every context it declares (each but a library's [SeparateContext] store), by
/// <c>MapModules()</c> on the ModelBuilder its OnModelCreating is given; and wherever <c>AddLeveePostgres&lt;T&gt;</c> makes
/// T the unit of work, T maps every module that project sees. LEVEE210: there too, T's project references every module of
/// Levee's own with tables the project composes, since the Tool composes through it.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ModuleModelAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Descriptors.ModuleUnmapped, Descriptors.ModuleUnregistered, Descriptors.LeveeModuleUnregistered);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var role = Roles.Of(start.Options);
            var modules = ModuleModels.Referenced(start.Compilation);
            var levees = LeveeModules.Referenced(start.Compilation).Where(m => m.Schema > 0).ToList();
            if (role == Role.None || Roles.IsTest(role) || modules.Count + levees.Count == 0)
            {
                return;
            }
            start.RegisterOperationAction(c => OnRegistration(c, modules, levees), OperationKind.Invocation);
            if (modules.Count == 0 || role != Role.Adapter || start.Compilation.GetTypeByMetadataName("Microsoft.EntityFrameworkCore.DbContext") is not { } dbContext)
            {
                return;
            }
            var contexts = new ConcurrentBag<INamedTypeSymbol>();
            var mapping = new ConcurrentDictionary<INamedTypeSymbol, byte>(SymbolEqualityComparer.Default);
            start.RegisterSymbolAction(c =>
            {
                var type = (INamedTypeSymbol)c.Symbol;
                if (type is { TypeKind: TypeKind.Class, IsAbstract: false } && Derives(type, dbContext)
                    && !type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "Levee.EntityFrameworkCore.SeparateContextAttribute"))
                {
                    contexts.Add(type);
                }
            }, SymbolKind.NamedType);
            start.RegisterOperationAction(c =>
            {
                if (c.Operation is IInvocationOperation { TargetMethod: { Name: "MapModules", ContainingType: { Name: "LeveeModules" } maps } } call
                    && maps.ContainingNamespace.ToDisplayString().StartsWith("Levee.Generated.Modules_", StringComparison.Ordinal)
                    && call.Arguments.FirstOrDefault()?.Value is IParameterReferenceOperation { Parameter.ContainingSymbol: IMethodSymbol { Name: "OnModelCreating", IsOverride: true } onModel }
                    && SymbolEqualityComparer.Default.Equals(c.ContainingSymbol, onModel) && Unconditional(call.Syntax))
                {
                    mapping.TryAdd(onModel.ContainingType, 0);
                }
            }, OperationKind.Invocation);
            start.RegisterCompilationEndAction(c =>
            {
                // A project with no context of its own maps nothing; where the unit of work is made, its context is held to the modules.
                var names = string.Join(", ", modules.Select(m => m.ContainingAssembly.Name));
                foreach (var type in contexts.OrderBy(t => t.Name, StringComparer.Ordinal))
                {
                    if (!Maps(type, dbContext, mapping, modules))
                    {
                        c.ReportDiagnostic(Diagnostic.Create(Descriptors.ModuleUnmapped, type.Locations.FirstOrDefault() ?? Location.None, c.Compilation.AssemblyName, names, type.Name));
                    }
                }
            });
        });
    }

    /// <summary>
    /// Whether the call runs whenever OnModelCreating does: a statement of its body, or its expression body, perhaps in a chain of
    /// calls. Under a condition, a loop or a lambda, one model of the context would have the module and another not.
    /// </summary>
    private static bool Unconditional(SyntaxNode call)
    {
        for (var node = call.Parent; node is not null; node = node.Parent)
        {
            switch (node)
            {
                case Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax or Microsoft.CodeAnalysis.CSharp.Syntax.MemberAccessExpressionSyntax
                    or Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionStatementSyntax or Microsoft.CodeAnalysis.CSharp.Syntax.ArgumentSyntax
                    or Microsoft.CodeAnalysis.CSharp.Syntax.ArgumentListSyntax:
                    continue;
                case Microsoft.CodeAnalysis.CSharp.Syntax.ArrowExpressionClauseSyntax { Parent: Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax }:
                    return true;
                case Microsoft.CodeAnalysis.CSharp.Syntax.BlockSyntax { Parent: Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax }:
                    return true;
                default:
                    return false;
            }
        }
        return false;
    }

    private static bool Derives(INamedTypeSymbol type, INamedTypeSymbol dbContext)
    {
        for (var t = type.BaseType; t is not null; t = t.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(t, dbContext))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Whether the OnModelCreating the context runs maps the modules: its own, or the one it inherits, written here and calling
    /// MapModules on its ModelBuilder, or in a base of another project whose own MapModules applies each of them.
    /// </summary>
    private static bool Maps(INamedTypeSymbol type, INamedTypeSymbol dbContext, ConcurrentDictionary<INamedTypeSymbol, byte> mapping, List<INamedTypeSymbol> modules)
    {
        for (var t = type; t is not null && !SymbolEqualityComparer.Default.Equals(t, dbContext); t = t.BaseType)
        {
            if (!t.GetMembers("OnModelCreating").OfType<IMethodSymbol>().Any(m => m.IsOverride))
            {
                continue;
            }
            return t.Locations.Any(l => l.IsInSource)
                ? mapping.ContainsKey(t)
                : modules.All(ModuleModels.Mapped([t.ContainingAssembly]).Contains);
        }
        return false;
    }

    private static void OnRegistration(OperationAnalysisContext context, List<INamedTypeSymbol> modules, List<LeveeModules.Module> levees)
    {
        if (context.Operation is not IInvocationOperation { TargetMethod: { Name: "AddLeveePostgres", TypeArguments.Length: 1 } method }
            || method.TypeArguments[0] is not INamedTypeSymbol unit
            || method.ContainingType.ToDisplayString() != "Levee.EntityFrameworkCore.LeveePostgresServiceCollectionExtensions")
        {
            return;
        }
        var assemblies = new List<IAssemblySymbol>();
        for (var t = unit; t is not null; t = t.BaseType)
        {
            assemblies.Add(t.ContainingAssembly);
        }
        var mapped = ModuleModels.Mapped(assemblies);
        foreach (var module in modules.Where(m => !mapped.Contains(m)))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.ModuleUnregistered, context.Operation.Syntax.GetLocation(), unit.Name,
                module.ContainingAssembly.Name, unit.ContainingAssembly.Name));
        }
        var published = LeveeModules.Published(assemblies);
        foreach (var module in levees.Where(m => !published.Contains(m.Type)))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.LeveeModuleUnregistered, context.Operation.Syntax.GetLocation(), unit.Name, module.Name,
                unit.ContainingAssembly.Name, module.Type.ContainingAssembly.Name));
        }
    }
}
