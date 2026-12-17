using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Levee.Analyzers;

public sealed partial class OperationGenerator
{
    /// <summary>
    /// A module's model and the context that maps it. In a module's Adapters, each <c>[ModuleModel]</c> method, called by a
    /// public mapping published on the assembly; in the Adapter project that declares the app's context, <c>MapModules()</c>
    /// applying every module it references, published as what it maps; in a composition root, every module it composes
    /// mapped by a context it composes (LEVEE186).
    /// </summary>
    private static void Modules(SourceProductionContext context, Compilation compilation, Role role, List<INamedTypeSymbol> own, bool root)
    {
        // Directives, then assembly attributes, then namespaces: a module's Adapters may reference another module too.
        var usings = new StringBuilder();
        var head = new StringBuilder();
        var source = new StringBuilder();
        if (ModuleMaps(own, role, context) is { Count: > 0 } maps)
        {
            var bridge = ModuleModels.Named("LeveeModule_", compilation.AssemblyName ?? "App");
            head.AppendLine($"[assembly: global::Levee.EntityFrameworkCore.LeveeModuleModel(typeof(global::Levee.Generated.{bridge}))]");
            source.AppendLine("namespace Levee.Generated")
                .AppendLine("{")
                .AppendLine("    /// <summary>This module's model, for the app's context to apply with MapModules().</summary>")
                .AppendLine("    " + Known.GeneratedCode)
                .AppendLine("    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]")
                .AppendLine($"    public static class {bridge}")
                .AppendLine("    {")
                .AppendLine("        public static void Map(global::Microsoft.EntityFrameworkCore.ModelBuilder modelBuilder)")
                .AppendLine("        {");
            foreach (var map in maps)
            {
                var name = SyntaxFacts.GetKeywordKind(map.Name) == SyntaxKind.None ? map.Name : "@" + map.Name;
                source.AppendLine($"            {map.ContainingType.ToDisplayString(Global)}.{name}(modelBuilder);");
            }
            source.AppendLine("        }").AppendLine("    }").AppendLine("}");
        }
        var referenced = ModuleModels.Referenced(compilation);
        // Only a project that declares a context publishes what it maps: one with none would vouch for a mapping nothing makes.
        // Written with no module yet too, so the context calls it from the start and its first module needs no edit to it.
        if (role == Role.Adapter && own.Any(ModuleModels.IsAppContext) && compilation.GetTypeByMetadataName("Microsoft.EntityFrameworkCore.ModelBuilder") is not null)
        {
            var space = "Levee.Generated." + ModuleModels.Named("Modules_", compilation.AssemblyName ?? "App");
            // Imported by this assembly alone: a friend that sees its internals never sees two.
            usings.AppendLine($"global using global::{space};");
            foreach (var module in referenced)
            {
                head.AppendLine($"[assembly: global::Levee.EntityFrameworkCore.LeveeMapsModule(typeof({module.ToDisplayString(Global)}))]");
            }
            foreach (var module in LeveeModules.Referenced(compilation))
            {
                head.AppendLine($"[assembly: global::Levee.EntityFrameworkCore.LeveeComposesModule(typeof({module.Type.ToDisplayString(Global)}))]");
            }
            source.AppendLine($"namespace {space}")
                .AppendLine("{")
                .AppendLine("    " + Known.GeneratedCode)
                .AppendLine("    internal static class LeveeModules")
                .AppendLine("    {")
                .AppendLine("        /// <summary>Every module's model this project references, mapped by the app's context in its OnModelCreating.</summary>")
                .AppendLine("        public static global::Microsoft.EntityFrameworkCore.ModelBuilder MapModules(this global::Microsoft.EntityFrameworkCore.ModelBuilder modelBuilder)")
                .AppendLine("        {");
            foreach (var module in referenced)
            {
                source.AppendLine($"            {module.ToDisplayString(Global)}.Map(modelBuilder);");
            }
            source.AppendLine("            return modelBuilder;").AppendLine("        }").AppendLine("    }").AppendLine("}");
        }
        if (root && !Roles.IsTest(role))
        {
            var mapped = ModuleModels.Mapped(compilation.SourceModule.ReferencedAssemblySymbols);
            foreach (var module in referenced.Where(m => !mapped.Contains(m)))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.ModuleUncomposed, Location.None, compilation.AssemblyName, module.ContainingAssembly.Name));
            }
            // A module of Levee's own with tables is installed by the Tool, which composes from the context's project: one this
            // root composes apart from it would be a Host's the Tool never installs.
            var published = LeveeModules.Published(compilation.SourceModule.ReferencedAssemblySymbols);
            foreach (var module in LeveeModules.Referenced(compilation).Where(m => m.Schema > 0 && !published.Contains(m.Type)))
            {
                var package = module.Type.ContainingAssembly.Name;
                context.ReportDiagnostic(LeveeModules.HostSides.FirstOrDefault(h => h.Module == package) is { } side
                    ? Diagnostic.Create(Descriptors.LeveeModuleUncomposedHostSide, Location.None, compilation.AssemblyName, module.Name, package, side.Host,
                        string.Join(", ", side.Members.Select(m => m.Name)))
                    : Diagnostic.Create(Descriptors.LeveeModuleUncomposed, Location.None, compilation.AssemblyName, module.Name, package));
            }
        }
        if (usings.Length + head.Length + source.Length > 0)
        {
            context.AddSource("Levee.Modules.g.cs", "// <auto-generated/>\n#nullable enable\n" + usings + head + source);
        }
    }

    private const string ModuleModelAttribute = "Levee.EntityFrameworkCore.ModuleModelAttribute";

    /// <summary>The methods marked [ModuleModel] the module's mapping calls; any it can't call, or that isn't the shape, refused (LEVEE185).</summary>
    private static List<IMethodSymbol> ModuleMaps(List<INamedTypeSymbol> own, Role role, SourceProductionContext context)
    {
        static bool Reachable(INamedTypeSymbol? type) =>
            type is null || (type.DeclaredAccessibility is Accessibility.Internal or Accessibility.Public && !type.IsFileLocal && !type.IsGenericType
                && Reachable(type.ContainingType));
        List<IMethodSymbol> found = [];
        foreach (var method in own.SelectMany(t => t.GetMembers()).OfType<IMethodSymbol>()
            .Where(m => m.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == ModuleModelAttribute)))
        {
            var why = role != Role.Adapter ? $"it's in a {role} project, where no context's model reaches it"
                : !method.IsStatic || method.IsGenericMethod || method.MethodKind != MethodKind.Ordinary ? "it isn't a static, non-generic method"
                : method.IsAsync ? "it's async, and a model is built at once"
                : method.DeclaredAccessibility != Accessibility.Internal ? "it isn't internal to its project, so something other than its mapping may call it, and map it twice"
                : !Reachable(method.ContainingType) ? "its mapping can't name the type it's in (a generic type, a file-local one, or one private to another)"
                : method.Parameters.Length != 1 || method.Parameters[0].RefKind != RefKind.None
                    || method.Parameters[0].Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString() != "Microsoft.EntityFrameworkCore.ModelBuilder"
                    ? "it doesn't take the one ModelBuilder its mapping hands it"
                : !method.ReturnsVoid && method.ReturnType.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString() != "Microsoft.EntityFrameworkCore.ModelBuilder"
                    ? "it answers something other than the ModelBuilder, which no one reads"
                : null;
            if (why is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.ModuleModelShape, method.Locations.FirstOrDefault() ?? Location.None,
                    $"{method.ContainingType.Name}.{method.Name}", why, method.Name));
                continue;
            }
            found.Add(method);
        }
        return found;
    }
}

/// <summary>
/// The modules of Levee's own a compilation references (a package's <c>[assembly: LeveeModule(...)]</c>, through any path),
/// and those the app's context's project publishes as composed.
/// </summary>
internal static class LeveeModules
{
    public const string ModuleAttribute = "Levee.LeveeModuleAttribute";

    public const string ComposedAttribute = "Levee.LeveeComposedModuleAttribute";

    public const string ComposesAttribute = "Levee.EntityFrameworkCore.LeveeComposesModuleAttribute";

    public const string HostAttribute = "Levee.LeveeModuleHostAttribute";

    /// <summary>
    /// What each module of Levee's own declares on its Host side, by the module's package: a Host or a Tool left on the module's
    /// package gets a bare CS1061 or CS0103 for these, which names no package, and the Host side isn't referenced to be read.
    /// A member's receiver is the type it extends (null for a static class named), and what it answers where a chain goes on.
    /// </summary>
    public static readonly HostSide[] HostSides =
    [
        new("Levee.Identity", "Levee.Identity.Host",
        [
            new("AddLeveeIdentity", "Microsoft.Extensions.DependencyInjection.IServiceCollection", "Microsoft.AspNetCore.Authentication.AuthenticationBuilder"),
            new("MapLeveeIdentity", "Microsoft.AspNetCore.Routing.IEndpointRouteBuilder", "Microsoft.AspNetCore.Routing.IEndpointRouteBuilder"),
            new("LeveeIdentitySetup", null, null),
        ]),
        new("Levee.ApiAccess", "Levee.ApiAccess.Host",
            [new("AddLeveeApiKeys", "Microsoft.AspNetCore.Authentication.AuthenticationBuilder", "Microsoft.AspNetCore.Authentication.AuthenticationBuilder")]),
        new("Levee.Inbound", "Levee.Inbound.Host", [new("MapLeveeWebhook", "Microsoft.AspNetCore.Routing.IEndpointRouteBuilder", null)]),
    ];

    public sealed record HostSide(string Module, string Host, HostMember[] Members);

    public sealed record HostMember(string Name, string? Receiver, string? Returns);

    /// <summary>The port of Levee's core an invitation's acceptance needs a module to provide.</summary>
    public const string Invitations = "Levee.IInvitations";

    public const string TakesAttribute = "Levee.LeveeTakesAttribute";

    private const string ProvidedByAttribute = "Levee.ProvidedByModuleAttribute";

    /// <summary>The package of Levee's that composes a module providing <paramref name="port"/>; null for a type no module provides.</summary>
    public static string? PackageOf(ITypeSymbol port) =>
        port.GetAttributes().Where(a => a.AttributeClass?.ToDisplayString() == ProvidedByAttribute)
            .Select(a => a.ConstructorArguments.FirstOrDefault().Value as string).FirstOrDefault(p => p is not null);

    /// <summary>
    /// Each of <paramref name="registered"/> taking a port a module provides in a constructor the container may call (a public
    /// one), with the port: how a handler, an adapter or a helper reaches one, since nothing outside the composition locates a
    /// service (LEVEE005).
    /// </summary>
    public static List<(INamedTypeSymbol Port, string Type)> Taken(IEnumerable<INamedTypeSymbol> registered) =>
        [.. registered.SelectMany(t => t.InstanceConstructors.Where(c => c.DeclaredAccessibility == Accessibility.Public).SelectMany(c => c.Parameters).Select(p => p.Type).OfType<INamedTypeSymbol>()
                .Where(p => PackageOf(p) is not null).Select(p => (Port: p, Type: t.ToDisplayString())))
            .GroupBy(t => (t.Port.ToDisplayString(), t.Type)).Select(g => g.First())];

    /// <summary>Each port a module provides the assemblies' generated code publishes a type of theirs as taking.</summary>
    public static IEnumerable<(INamedTypeSymbol Port, string Type)> TakenBy(IEnumerable<IAssemblySymbol> assemblies) =>
        assemblies.SelectMany(a => a.GetAttributes())
            .Where(a => a.AttributeClass?.ToDisplayString() == TakesAttribute && a.ConstructorArguments.Length == 2)
            .Select(a => (Port: a.ConstructorArguments[0].Value as INamedTypeSymbol, Type: a.ConstructorArguments[1].Value as string))
            .Where(t => t.Port is not null && t.Type is not null)
            .Select(t => (t.Port!, t.Type!));

    /// <summary>The operations a module's package declares it handles (<c>[assembly: LeveeHandles]</c>, written by Levee's own package).</summary>
    public static List<INamedTypeSymbol> Handled(IAssemblySymbol assembly) =>
        [.. assembly.GetAttributes()
            .Where(a => a.AttributeClass?.ToDisplayString() == Known.HandlesAttribute)
            .Select(a => a.ConstructorArguments.FirstOrDefault().Value as INamedTypeSymbol)
            .OfType<INamedTypeSymbol>()];

    /// <summary>Whether a module this compilation references contributes operations: what makes a Host with nothing else of the app's a composition root.</summary>
    public static bool Contribute(Compilation compilation) => Referenced(compilation).Any(m => Handled(m.Type.ContainingAssembly).Count > 0);

    /// <summary>A module: its type, name and schema's version, and each port of Levee's core it provides.</summary>
    public sealed record Module(INamedTypeSymbol Type, string Name, int Schema, IReadOnlyList<ITypeSymbol> Provides);

    /// <summary>Whether one of <paramref name="modules"/> provides <paramref name="port"/>, the very type the compilation's Levee declares.</summary>
    public static bool Provide(Compilation compilation, IEnumerable<Module> modules, string port) =>
        compilation.GetTypeByMetadataName(port) is { } declared && Provide(modules, declared);

    public static bool Provide(IEnumerable<Module> modules, ITypeSymbol port) =>
        modules.Any(m => m.Provides.Any(p => SymbolEqualityComparer.Default.Equals(p, port)));

    /// <summary>The module whose Host side <paramref name="assembly"/> is, by name; null for any other assembly.</summary>
    public static string? HostOf(IAssemblySymbol assembly) =>
        assembly.GetAttributes().Where(a => a.AttributeClass?.ToDisplayString() == HostAttribute)
            .Select(a => a.ConstructorArguments.FirstOrDefault().Value as string).FirstOrDefault(n => n is not null);

    /// <summary>Each module <paramref name="root"/>'s generated composition says it composes, by name.</summary>
    public static HashSet<string> ComposedBy(IAssemblySymbol root) =>
        new(root.GetAttributes().Where(a => a.AttributeClass?.ToDisplayString() == ComposedAttribute)
            .Select(a => a.ConstructorArguments.FirstOrDefault().Value as string).OfType<string>(), StringComparer.Ordinal);

    /// <summary>Each module, by name: its type, its name, its schema's version and the ports it provides, as constants its package declares.</summary>
    public static List<Module> Referenced(Compilation compilation) =>
        [.. compilation.SourceModule.ReferencedAssemblySymbols
            .Where(a => !SymbolEqualityComparer.Default.Equals(a, compilation.Assembly))
            .SelectMany(a => a.GetAttributes())
            .Where(a => a.AttributeClass?.ToDisplayString() == ModuleAttribute && a.ConstructorArguments.Length == 3)
            .Select(a => (Type: a.ConstructorArguments[0].Value as INamedTypeSymbol, Name: a.ConstructorArguments[1].Value as string,
                Schema: a.ConstructorArguments[2].Value is int schema ? schema : 0, Provides: ProvidedBy(a)))
            .Where(m => m.Type is not null && m.Name is not null)
            .Select(m => new Module(m.Type!, m.Name!, m.Schema, m.Provides))
            .GroupBy(m => m.Type, SymbolEqualityComparer.Default)
            .Select(g => g.First())
            .OrderBy(m => m.Name, StringComparer.Ordinal)];

    private static List<ITypeSymbol> ProvidedBy(AttributeData declared) =>
        [.. declared.NamedArguments.Where(a => a.Key == "Provides" && a.Value.Kind == TypedConstantKind.Array)
            .SelectMany(a => a.Value.Values).Select(v => v.Value).OfType<ITypeSymbol>()];

    /// <summary>Every module the assemblies' contexts' projects publish as composed.</summary>
    public static HashSet<INamedTypeSymbol> Published(IEnumerable<IAssemblySymbol> assemblies) =>
        new(assemblies.SelectMany(a => ModuleModels.Published(a, ComposesAttribute)), SymbolEqualityComparer.Default);
}

/// <summary>A module's model as its Adapters publish it, and the contexts' assemblies that map it.</summary>
internal static class ModuleModels
{
    public const string ModelAttribute = "Levee.EntityFrameworkCore.LeveeModuleModelAttribute";

    public const string MapsAttribute = "Levee.EntityFrameworkCore.LeveeMapsModuleAttribute";

    /// <summary>
    /// A generated name for an assembly exactly (a module's published mapping, a context's MapModules namespace): the identifier
    /// keeps letters and digits, so a hash of the name tells A.B's from A_B's.
    /// </summary>
    public static string Named(string prefix, string assembly)
    {
        var hash = 2166136261u;
        foreach (var c in assembly)
        {
            hash = unchecked((hash ^ c) * 16777619u);
        }
        return $"{prefix}{new string(assembly.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray())}_{hash:x8}";
    }

    /// <summary>Each module's published mapping among the compilation's references, by its assembly's name.</summary>
    public static List<INamedTypeSymbol> Referenced(Compilation compilation) =>
        [.. compilation.SourceModule.ReferencedAssemblySymbols
            .Where(a => !SymbolEqualityComparer.Default.Equals(a, compilation.Assembly))
            .SelectMany(a => Published(a, ModelAttribute))
            .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default)
            .OrderBy(t => t.ContainingAssembly.Name, StringComparer.Ordinal)];

    /// <summary>A context of the app's (abstract or not), as opposed to a library's [SeparateContext] store.</summary>
    public static bool IsAppContext(INamedTypeSymbol type)
    {
        if (type.TypeKind != TypeKind.Class || type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "Levee.EntityFrameworkCore.SeparateContextAttribute"))
        {
            return false;
        }
        for (var t = type.BaseType; t is not null; t = t.BaseType)
        {
            if (t.ToDisplayString() == "Microsoft.EntityFrameworkCore.DbContext")
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Every module mapping the assemblies' contexts apply.</summary>
    public static HashSet<INamedTypeSymbol> Mapped(IEnumerable<IAssemblySymbol> assemblies) =>
        new(assemblies.SelectMany(a => Published(a, MapsAttribute)), SymbolEqualityComparer.Default);

    public static IEnumerable<INamedTypeSymbol> Published(IAssemblySymbol assembly, string attribute) =>
        assembly.GetAttributes()
            .Where(a => a.AttributeClass?.ToDisplayString() == attribute)
            .Select(a => a.ConstructorArguments.FirstOrDefault().Value as INamedTypeSymbol)
            .OfType<INamedTypeSymbol>();
}
