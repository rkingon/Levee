using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE117: an access policy, a module's grant, an admission or a flag source holds nothing that acts (the dispatcher, the job queue, Oxbow's client, a
/// vendor's typed provider client) nor anything that resolves services as it runs (<c>IServiceProvider</c> and its kin), and
/// reaches none of them through what it holds: the app's classes it takes, by their own constructors, fields and properties,
/// and a port, by every adapter of it the build sees. A check runs for a call that may be refused, is retried as what that
/// call declares, and runs again on a subscription's recheck, so what it would do is done for no one. A vendor's client
/// reached through a port is its adapter's to use: the client sends nothing but a read outside an operation's handler, and a
/// check runs as none. What the build can't follow (an interface that isn't a port, a port whose adapters this project
/// doesn't see) the dispatcher still bounds as it runs.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CheckAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.CheckActs, Descriptors.CheckLooksUp, Descriptors.CheckActsThrough);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var role = Roles.Of(start.Options);
            // A test's checks are fakes, there to drive what the dispatcher does with them.
            if (role == Role.None || Roles.IsTest(role)
                || start.Compilation.GetTypeByMetadataName("Levee.IAccessPolicy") is not { } policy
                || start.Compilation.GetTypeByMetadataName("Levee.IAdmission") is not { } admission)
            {
                return;
            }
            var grants = start.Compilation.GetTypeByMetadataName("Levee.IAccessGrants");
            var source = start.Compilation.GetTypeByMetadataName("Levee.IFlagSource");
            var reach = new Reach(start.Compilation);
            start.RegisterSymbolAction(symbol =>
            {
                var type = (INamedTypeSymbol)symbol.Symbol;
                if (Kind(type, policy, grants, admission, source) is { } kind)
                {
                    Own(symbol, type, kind, reach);
                }
            }, SymbolKind.NamedType);
            // At a composition root, a referenced project's check is followed through the ports whose adapters only this one sees.
            if (Roles.Composes(role))
            {
                start.RegisterCompilationEndAction(end => Referenced(end, policy, grants, admission, source, reach));
            }
        });
    }

    private static string? Kind(INamedTypeSymbol type, INamedTypeSymbol policy, INamedTypeSymbol? grants, INamedTypeSymbol admission, INamedTypeSymbol? source) =>
        type.TypeKind is not (TypeKind.Class or TypeKind.Struct) || type.IsAbstract ? null
        : type.AllInterfaces.Contains(policy, SymbolEqualityComparer.Default) ? "an access policy"
        : grants is not null && type.AllInterfaces.Contains(grants, SymbolEqualityComparer.Default) ? "a module's grant"
        : type.AllInterfaces.Contains(admission, SymbolEqualityComparer.Default) ? "an admission"
        : source is not null && type.AllInterfaces.Contains(source, SymbolEqualityComparer.Default) ? "a flag source"
        : null;

    private static void Own(SymbolAnalysisContext context, INamedTypeSymbol type, string kind, Reach reach)
    {
        foreach (var (name, held, location) in Held(type, reach.Walks))
        {
            if (location?.IsInSource != true || Known.IsLeveeGenerated(location.SourceTree)
                || reach.Of(held, type.ContainingAssembly, throughPort: false, viaOtherAssembly: false) is not { } found)
            {
                continue;
            }
            // Told once, at the first place it holds one: a parameter stored in a field is one dependency.
            context.ReportDiagnostic(Diagnostic.Create(found.LooksUp ? Descriptors.CheckLooksUp : Descriptors.CheckActs, location, type.Name, kind, name, found.Path));
            return;
        }
    }

    private static void Referenced(CompilationAnalysisContext context, INamedTypeSymbol policy, INamedTypeSymbol? grants, INamedTypeSymbol admission, INamedTypeSymbol? source, Reach reach)
    {
        foreach (var assembly in context.Compilation.SourceModule.ReferencedAssemblySymbols.Where(a => Roles.Of(a) != Role.None && !Roles.IsTest(Roles.Of(a))))
        {
            foreach (var type in Reach.Types(assembly.GlobalNamespace))
            {
                if (Kind(type, policy, grants, admission, source) is not { } kind)
                {
                    continue;
                }
                foreach (var (name, held, _) in Held(type, reach.Walks))
                {
                    // What its own project already saw, it told; here, only what goes through an adapter that project couldn't see.
                    if (reach.Of(held, type.ContainingAssembly, throughPort: false, viaOtherAssembly: false, onlyViaOtherAssembly: true) is { } found)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(Descriptors.CheckActsThrough, Location.None, type.ToDisplayString(), kind, name, found.Path));
                        break;
                    }
                }
            }
        }
    }

    /// <summary>
    /// What a type holds, by name: its constructors' parameters, its fields and properties, and those of each base that's the
    /// app's (<paramref name="ours"/>): a framework base's own fields (a DbContext's services) are the framework's business.
    /// </summary>
    private static IEnumerable<(string Name, ITypeSymbol Type, Location? Location)> Held(INamedTypeSymbol type, Func<INamedTypeSymbol, bool> ours)
    {
        for (var each = type; each is not null && (ReferenceEquals(each, type) || ours(each.OriginalDefinition)); each = each.BaseType)
        {
            foreach (var member in each.GetMembers())
            {
                switch (member)
                {
                    case IFieldSymbol { IsStatic: false, IsImplicitlyDeclared: false } field:
                        yield return (field.Name, field.Type, field.Locations.FirstOrDefault());
                        break;
                    case IPropertySymbol { IsStatic: false } property:
                        yield return (property.Name, property.Type, property.Locations.FirstOrDefault());
                        break;
                    case IMethodSymbol { MethodKind: MethodKind.Constructor, IsStatic: false } constructor when constructor.DeclaredAccessibility != Accessibility.Private:
                        foreach (var parameter in constructor.Parameters)
                        {
                            yield return (parameter.Name, parameter.Type, parameter.Locations.FirstOrDefault());
                        }
                        break;
                }
            }
        }
    }

    private sealed record Found(string Path, bool LooksUp);

    /// <summary>
    /// What a held type reaches: an acting type, a service lookup, or neither, through the app's own classes and the adapters
    /// of its ports. One per compilation; its index of adapters is built once.
    /// </summary>
    private sealed class Reach(Compilation compilation)
    {
        private readonly ImmutableArray<INamedTypeSymbol> _acting = Named(compilation,
            "Levee.Dispatcher", "Levee.IJobs", "Oxbow.IOxbowClient");

        private readonly ImmutableArray<INamedTypeSymbol> _clients = Named(compilation, "Levee.Http.ProviderClient`1");

        private readonly INamedTypeSymbol? _provider = compilation.GetTypeByMetadataName("Levee.Http.ProviderAttribute");

        // What resolves services by type at run time: what it reaches is whatever is asked for.
        private readonly ImmutableArray<INamedTypeSymbol> _lookups = Named(compilation,
            "System.IServiceProvider",
            "Microsoft.Extensions.DependencyInjection.IServiceScopeFactory",
            "Microsoft.Extensions.DependencyInjection.IServiceScope",
            "Microsoft.Extensions.DependencyInjection.AsyncServiceScope",
            "Microsoft.Extensions.DependencyInjection.IKeyedServiceProvider",
            "Microsoft.Extensions.DependencyInjection.ObjectFactory",
            "Microsoft.Extensions.DependencyInjection.ObjectFactory`1");

        private readonly Lazy<ILookup<INamedTypeSymbol, INamedTypeSymbol>> _adapters = new(() => Adapters(compilation));

        private static ImmutableArray<INamedTypeSymbol> Named(Compilation compilation, params string[] names) =>
            [.. names.Select(compilation.GetTypeByMetadataName).OfType<INamedTypeSymbol>()];

        /// <param name="from">The check's assembly: an adapter outside it is one its own project may not have seen.</param>
        /// <param name="onlyViaOtherAssembly">Told only when what it reaches goes through such an adapter.</param>
        public Found? Of(ITypeSymbol held, IAssemblySymbol from, bool throughPort, bool viaOtherAssembly, bool onlyViaOtherAssembly = false) =>
            Walk(held, from, throughPort, viaOtherAssembly, onlyViaOtherAssembly, new HashSet<Visit>(Visit.Comparer)) is { } found
                ? found with { Path = string.Join(" → ", found.Path.Split('\u0001').Where(p => p.Length > 0).Prepend(Display(held))) }
                : null;

        /// <summary>
        /// A type as it's reached, and how: a constructed type is its own (<c>Lazy&lt;Lazy&lt;IJobs&gt;&gt;</c> isn't
        /// <c>Lazy&lt;IJobs&gt;</c>), and what a client is depends on whether a port led to it. Each is walked once, which is
        /// what ends the walk: members are walked on a type's definition, so the types met are those its source writes.
        /// </summary>
        private readonly record struct Visit(ITypeSymbol Type, bool ThroughPort, bool ViaOther)
        {
            public static readonly IEqualityComparer<Visit> Comparer = new ByType();

            private sealed class ByType : IEqualityComparer<Visit>
            {
                public bool Equals(Visit a, Visit b) =>
                    a.ThroughPort == b.ThroughPort && a.ViaOther == b.ViaOther && SymbolEqualityComparer.Default.Equals(a.Type, b.Type);

                public int GetHashCode(Visit visit) => (SymbolEqualityComparer.Default.GetHashCode(visit.Type), visit.ThroughPort, visit.ViaOther).GetHashCode();
            }
        }

        // The path is the types after the first, joined by \u0001: the held type's own name leads it.
        private Found? Walk(ITypeSymbol held, IAssemblySymbol from, bool throughPort, bool viaOther, bool onlyViaOther, HashSet<Visit> seen)
        {
            if (held is IArrayTypeSymbol array)
            {
                return Walk(array.ElementType, from, throughPort, viaOther, onlyViaOther, seen);
            }
            if (held is not INamedTypeSymbol named)
            {
                return null;
            }
            var definition = named.OriginalDefinition;
            bool Is(ImmutableArray<INamedTypeSymbol> set) => set.Any(t => SymbolEqualityComparer.Default.Equals(definition, t));
            // A lookup, or anything that is one (a service container of the app's).
            if (Is(_lookups) || named.AllInterfaces.Any(i => _lookups.Contains(i.OriginalDefinition, SymbolEqualityComparer.Default)))
            {
                return Told(new Found("", LooksUp: true));
            }
            var client = Is(_clients) || _provider is not null && named.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, _provider));
            if (Is(_acting) || client && !throughPort)
            {
                return Told(new Found("", LooksUp: false));
            }
            if (client || !seen.Add(new Visit(named, throughPort, viaOther)))
            {
                return null;
            }
            // What carries it: a Func<>, a Lazy<>, a set of them, an app's generic class over it.
            foreach (var argument in named.TypeArguments)
            {
                if (Walk(argument, from, throughPort, viaOther, onlyViaOther, seen) is { } inArgument)
                {
                    return inArgument;
                }
            }
            if (named.TypeKind == TypeKind.Interface)
            {
                if (!Known.IsPort(definition))
                {
                    return null;
                }
                foreach (var adapter in _adapters.Value[definition])
                {
                    var other = viaOther || !SymbolEqualityComparer.Default.Equals(adapter.ContainingAssembly, from);
                    if (!seen.Add(new Visit(adapter, ThroughPort: true, other)))
                    {
                        continue;
                    }
                    if (Members(adapter, from, throughPort: true, other, onlyViaOther, seen) is { } inAdapter)
                    {
                        return inAdapter with { Path = Join(Display(adapter), inAdapter.Path) };
                    }
                }
                return null;
            }
            return named.TypeKind is TypeKind.Class or TypeKind.Struct && Walks(definition) ? Members(definition, from, throughPort, viaOther, onlyViaOther, seen) : null;

            Found? Told(Found found) => onlyViaOther && !viaOther ? null : found;
        }

        private Found? Members(INamedTypeSymbol type, IAssemblySymbol from, bool throughPort, bool viaOther, bool onlyViaOther, HashSet<Visit> seen)
        {
            foreach (var (_, held, _) in Held(type, Walks))
            {
                if (Walk(held, from, throughPort, viaOther, onlyViaOther, seen) is { } found)
                {
                    return found with { Path = Join(Display(held), found.Path) };
                }
            }
            return null;
        }

        /// <summary>The app's own classes, whose dependencies the build sees: this project's, and any project built with Levee.</summary>
        public bool Walks(INamedTypeSymbol type) =>
            SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly) || Roles.Of(type.ContainingAssembly) != Role.None;

        /// <summary>Every port's adapters the build sees: this project's own classes, and those of each Adapter it references.</summary>
        private static ILookup<INamedTypeSymbol, INamedTypeSymbol> Adapters(Compilation compilation) =>
            compilation.SourceModule.ReferencedAssemblySymbols.Where(a => Roles.Of(a) == Role.Adapter)
                .SelectMany(a => Types(a.GlobalNamespace))
                .Concat(Types(compilation.Assembly.GlobalNamespace))
                .Where(t => t.TypeKind == TypeKind.Class && !t.IsAbstract)
                .SelectMany(t => t.AllInterfaces.Where(Known.IsPort).Select(p => (Port: p.OriginalDefinition, Adapter: t)))
                .ToLookup(p => p.Port, p => p.Adapter, SymbolEqualityComparer.Default as IEqualityComparer<INamedTypeSymbol>);

        public static IEnumerable<INamedTypeSymbol> Types(INamespaceSymbol ns)
        {
            foreach (var type in ns.GetTypeMembers())
            {
                yield return type;
                foreach (var nested in Nested(type))
                {
                    yield return nested;
                }
            }
            foreach (var child in ns.GetNamespaceMembers())
            {
                foreach (var type in Types(child))
                {
                    yield return type;
                }
            }
        }

        private static IEnumerable<INamedTypeSymbol> Nested(INamedTypeSymbol type) => type.GetTypeMembers().SelectMany(t => Nested(t).Prepend(t));

        private static string Join(string first, string rest) => rest.Length == 0 ? first : first + "\u0001" + rest;

        private static string Display(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
    }
}
