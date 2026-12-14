using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE196: a Host maps each Host part it references. Referenced alone, a part's pages, callbacks and endpoints are never
/// mapped, and answer 404 to the browser or provider that comes back to them. Its mapping is named as ASP.NET's and Levee's
/// are (MapGet, MapLeveeOperations): a public static <c>Map…</c> extension of the part on the Host's <c>IEndpointRouteBuilder</c>
/// or <c>IApplicationBuilder</c>. Registering its services, or calling another of its helpers, isn't mapping it. LEVEE198:
/// the operations of every Contracts project a part sends are served where the Host composes; otherwise the module wasn't
/// composed, and each send is refused as it's made. The Host side of a module of Levee's own is held the same way: mapped,
/// activated by its <c>Add…</c> where it declares one, and its module composed where the Host composes.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class HostPartAnalyzer : DiagnosticAnalyzer
{
    private const string Endpoints = "Microsoft.AspNetCore.Routing.IEndpointRouteBuilder";
    private const string Pipeline = "Microsoft.AspNetCore.Builder.IApplicationBuilder";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.HostPartUnmapped, Descriptors.HostPartUncomposed,
        Descriptors.ModuleHostUnmapped, Descriptors.ModuleHostInactive, Descriptors.ModuleHostUncomposed);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (Roles.Of(start.Options) != Role.Host || !Roles.UsesLevee(start.Compilation))
            {
                return;
            }
            var parts = start.Compilation.SourceModule.ReferencedAssemblySymbols.Where(a => Roles.Of(a) == Role.HostPart)
                .ToImmutableHashSet<IAssemblySymbol>(SymbolEqualityComparer.Default);
            var modules = start.Compilation.SourceModule.ReferencedAssemblySymbols.Where(a => LeveeModules.HostOf(a) is not null)
                .ToImmutableHashSet<IAssemblySymbol>(SymbolEqualityComparer.Default);
            if (parts.IsEmpty && modules.IsEmpty)
            {
                return;
            }
            var mapped = new ConcurrentDictionary<IAssemblySymbol, byte>(SymbolEqualityComparer.Default);
            var activated = new ConcurrentDictionary<IAssemblySymbol, byte>(SymbolEqualityComparer.Default);
            // Called: a method group kept for later maps nothing until it runs, which the build can't follow.
            start.RegisterOperationAction(c =>
            {
                var method = ((IInvocationOperation)c.Operation).TargetMethod;
                if ((method.ReducedFrom ?? method).OriginalDefinition is { } declared && (parts.Contains(declared.ContainingAssembly) || modules.Contains(declared.ContainingAssembly)))
                {
                    if (Mapping(declared))
                    {
                        mapped.TryAdd(declared.ContainingAssembly, 0);
                    }
                    else if (Activation(declared))
                    {
                        activated.TryAdd(declared.ContainingAssembly, 0);
                    }
                }
            }, OperationKind.Invocation);
            start.RegisterCompilationEndAction(c =>
            {
                foreach (var part in parts.Where(p => !mapped.ContainsKey(p)).OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    c.ReportDiagnostic(Diagnostic.Create(Descriptors.HostPartUnmapped, Location.None, c.Compilation.AssemblyName, part.Name, Fix(part)));
                }
                Uncomposed(c, parts);
                ModuleHosts(c, modules, mapped, activated);
            });
        });
    }

    /// <summary>Each part sending a Contracts project's operations that the Host's composition root doesn't serve.</summary>
    private static void Uncomposed(CompilationAnalysisContext c, ImmutableHashSet<IAssemblySymbol> parts)
    {
        var referenced = c.Compilation.SourceModule.ReferencedAssemblySymbols;
        var root = referenced.FirstOrDefault(a => Roles.Of(a) == Role.Composition) ?? c.Compilation.Assembly;
        var served = root.GetAttributes()
            .Where(a => a.AttributeClass?.ToDisplayString() == "Levee.LeveeServesAttribute")
            .SelectMany(a => a.ConstructorArguments.SelectMany(arg => arg.Kind == TypedConstantKind.Array ? arg.Values : [arg]))
            .Select(v => v.Value).OfType<INamedTypeSymbol>()
            .ToImmutableHashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var rootName = SymbolEqualityComparer.Default.Equals(root, c.Compilation.Assembly) ? c.Compilation.AssemblyName : root.Name;
        foreach (var part in parts.OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            var sent = part.Modules.SelectMany(m => m.ReferencedAssemblySymbols).Where(a => Roles.Of(a) == Role.Contracts);
            foreach (var contracts in sent.OrderBy(a => a.Name, StringComparer.Ordinal))
            {
                var missing = OperationGenerator.AllTypes(contracts.GlobalNamespace)
                    .Where(t => t.DeclaredAccessibility == Accessibility.Public && !t.IsAbstract && Known.IsOperation(t) && !served.Contains(t))
                    .Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
                if (missing.Count > 0)
                {
                    c.ReportDiagnostic(Diagnostic.Create(Descriptors.HostPartUncomposed, Location.None, c.Compilation.AssemblyName, part.Name, contracts.Name,
                        string.Join(", ", missing.Take(3)) + (missing.Count > 3 ? $" and {missing.Count - 3} more" : ""), rootName));
                }
            }
        }
    }

    /// <summary>Each module's Host side the Host references and doesn't map, doesn't activate, or whose module its root doesn't compose.</summary>
    private static void ModuleHosts(CompilationAnalysisContext c, ImmutableHashSet<IAssemblySymbol> modules, ConcurrentDictionary<IAssemblySymbol, byte> mapped,
        ConcurrentDictionary<IAssemblySymbol, byte> activated)
    {
        var root = c.Compilation.SourceModule.ReferencedAssemblySymbols.FirstOrDefault(a => Roles.Of(a) == Role.Composition) ?? c.Compilation.Assembly;
        var rootName = SymbolEqualityComparer.Default.Equals(root, c.Compilation.Assembly) ? c.Compilation.AssemblyName : root.Name;
        var composed = LeveeModules.ComposedBy(root);
        foreach (var host in modules.OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            var module = LeveeModules.HostOf(host)!;
            // A Host side serving no endpoint (an authentication scheme alone) is held to its activation, as one with nothing to
            // activate is held to its mapping.
            if (!mapped.ContainsKey(host) && Members(host).Any(Mapping))
            {
                c.ReportDiagnostic(Diagnostic.Create(Descriptors.ModuleHostUnmapped, Location.None, c.Compilation.AssemblyName, host.Name, module, Fix(host)));
            }
            var activations = Members(host).Where(Activation).Select(m => $"{Receiver(m)}.{m.Name}{TypeArguments(m)}({Arguments(m)})").Distinct(StringComparer.Ordinal).ToList();
            if (activations.Count > 0 && !activated.ContainsKey(host))
            {
                c.ReportDiagnostic(Diagnostic.Create(Descriptors.ModuleHostInactive, Location.None, c.Compilation.AssemblyName, host.Name, module,
                    $"call its activation where the Host registers its services: {string.Join(", or ", activations)}"));
            }
            if (!composed.Contains(module))
            {
                c.ReportDiagnostic(Diagnostic.Create(Descriptors.ModuleHostUncomposed, Location.None, c.Compilation.AssemblyName, host.Name, module, rootName));
            }
        }
    }

    /// <summary>
    /// A public <c>Add…</c> extension on the Host's services, or on its authentication (a scheme a Host side brings): how a
    /// module's Host side is activated.
    /// </summary>
    private static bool Activation(IMethodSymbol method) =>
        method is { IsExtensionMethod: true, DeclaredAccessibility: Accessibility.Public, ContainingType.DeclaredAccessibility: Accessibility.Public }
        && method.Name.StartsWith("Add", StringComparison.Ordinal) && method.Parameters[0].Type is INamedTypeSymbol first
        && first.ToDisplayString() is Services or Authentication;

    private const string Services = "Microsoft.Extensions.DependencyInjection.IServiceCollection";

    private const string Authentication = "Microsoft.AspNetCore.Authentication.AuthenticationBuilder";

    /// <summary>What an activation is called on, as the Host writes it where it registers its services.</summary>
    private static string Receiver(IMethodSymbol method) =>
        method.Parameters[0].Type.ToDisplayString() == Authentication ? "builder.Services.AddAuthentication()" : "builder.Services";

    private static IEnumerable<IMethodSymbol> Members(IAssemblySymbol assembly) =>
        OperationGenerator.AllTypes(assembly.GlobalNamespace).SelectMany(t => t.GetMembers().OfType<IMethodSymbol>()).OrderBy(m => m.Name, StringComparer.Ordinal);

    private static string TypeArguments(IMethodSymbol method) =>
        method.IsGenericMethod ? $"<{string.Join(", ", method.TypeParameters.Select(t => $"<Your{t.Name.TrimStart('T')}>"))}>" : "";

    private static string Arguments(IMethodSymbol method) =>
        string.Join(", ", method.Parameters.Skip(1).Where(p => !p.IsOptional).Select(p => $"<Your{char.ToUpperInvariant(p.Name[0])}{p.Name.Substring(1)}>"));

    /// <summary>A public <c>Map…</c> extension on the Host's endpoints or pipeline: <c>WebApplication</c> is both.</summary>
    internal static bool Mapping(IMethodSymbol method) =>
        method is { IsExtensionMethod: true, DeclaredAccessibility: Accessibility.Public, ContainingType.DeclaredAccessibility: Accessibility.Public }
        && method.Name.StartsWith("Map", StringComparison.Ordinal) && method.Parameters[0].Type is INamedTypeSymbol first
        && (Is(first, Endpoints) || Is(first, Pipeline) || first.AllInterfaces.Any(i => Is(i, Endpoints) || Is(i, Pipeline)));

    private static bool Is(INamedTypeSymbol type, string name) => type.ToDisplayString() == name;

    /// <summary>The part's own mappings, as the Host calls them; the conventional one where it declares none.</summary>
    private static string Fix(IAssemblySymbol part)
    {
        var mappings = OperationGenerator.AllTypes(part.GlobalNamespace)
            .SelectMany(t => t.GetMembers().OfType<IMethodSymbol>())
            .Where(Mapping)
            .OrderBy(m => m.Name, StringComparer.Ordinal)
            .Select(m => $"app.{m.Name}{TypeArguments(m)}({string.Join(", ", m.Parameters.Skip(1).Where(p => !p.IsOptional).Select(p => $"<Your{char.ToUpperInvariant(p.Name[0])}{p.Name.Substring(1)}>"))})")
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return mappings.Count switch
        {
            0 => $"declare its mapping in {part.Name}, public static IEndpointRouteBuilder Map<YourPart>(this IEndpointRouteBuilder endpoints, Func<HttpContext, Principal?> caller), "
                + "mapping its pages, callbacks and endpoints, and call it where the Host maps its surfaces, app.Map<YourPart>(<YourCaller>), the caller the delegate the Host gives MapLeveeOperations",
            1 => $"call its mapping where the Host maps its surfaces, beside MapLeveeOperations: {mappings[0]}",
            _ => $"call the mapping of what this Host serves where it maps its surfaces, beside MapLeveeOperations: {string.Join(", or ", mappings)}",
        };
    }
}
