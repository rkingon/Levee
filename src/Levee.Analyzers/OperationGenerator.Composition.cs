using System.Text;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers;

public sealed partial class OperationGenerator
{
    private static void Compose(SourceProductionContext context, Compilation compilation, Role role, List<OperationModel> own, List<HandlerModel> ownHandlers,
        List<AdapterModel> ownAdapters, string? ownRegistration, List<string> ownRefusals, List<WordLine> ownWords, List<(INamedTypeSymbol Port, string Type)> ownTaken)
    {
        var referenced = compilation.SourceModule.ReferencedAssemblySymbols.Where(a => Roles.Of(a) != Role.None).ToList();
        var refusals = ownRefusals.Concat(referenced.SelectMany(a => a.GetAttributes())
                .Where(a => a.AttributeClass?.ToDisplayString() == "Levee.LeveeRefusesAttribute")
                .Select(a => a.ConstructorArguments.FirstOrDefault().Value as string)
                .OfType<string>())
            .Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal).ToList();
        // A referenced operation's shape was checked where it's declared, from its source, and is checked again by the catalog at
        // start; metadata here hides its private members, so it isn't judged again from it. What else fails here is reported, never
        // left out of the catalog.
        var modules = LeveeModules.Referenced(compilation);
        // A module's operation is in the catalog only where its module is composed: its contracts referenced alone (a web's
        // need, a Projection's) serve nothing of it.
        var operations = own.Concat(referenced.SelectMany(a => AllTypes(a.GlobalNamespace))
                .Where(t => t.DeclaredAccessibility == Accessibility.Public)
                .Select(t => Operation(t, context, compilation: null))
                .Where(o => o is not null)
                .Select(o => o!))
            .Where(o => o.Module is null || modules.Any(m => m.Name == o.Module))
            .ToList();

        var handled = ownHandlers.Select(h => h.Operation)
            .Concat(referenced.SelectMany(a => a.GetAttributes())
                .Where(a => a.AttributeClass?.ToDisplayString() == Known.HandlesAttribute)
                .Select(a => a.ConstructorArguments.FirstOrDefault().Value as INamedTypeSymbol)
                .Where(t => t is not null)
                .Select(t => t!))
            .ToList();
        // A module's operations are handled by its own package alone, as it declares: never by the app's handler, nor another module's.
        // Two packages declaring one module are refused as the composition starts (ModuleChecks.Twice), naming both.
        var byModule = modules.GroupBy(m => m.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.SelectMany(m => LeveeModules.Handled(m.Type.ContainingAssembly)).ToList(), StringComparer.Ordinal);
        // A referenced project's names are held where it's built; one built by an earlier Levee is held here too.
        foreach (var op in operations.Where(o => !own.Contains(o)))
        {
            Reserved(op.Type, op.Name, op.Access, op.Module, op.Location, context);
        }

        var registrations = referenced.SelectMany(a => a.GetAttributes())
            .Where(a => a.AttributeClass?.ToDisplayString() == Known.RegistrationAttribute)
            .Select(a => (a.ConstructorArguments.FirstOrDefault().Value as INamedTypeSymbol)?.ToDisplayString(Global))
            .Where(r => r is not null)
            .Select(r => r!)
            .Concat(ownRegistration is null ? [] : [$"global::Levee.Generated.{ownRegistration}"])
            .OrderBy(r => r, StringComparer.Ordinal)
            .ToList();

        foreach (var op in operations)
        {
            var count = handled.Count(h => SymbolEqualityComparer.Default.Equals(h, op.Type));
            var moduled = op.Module is not null && byModule.TryGetValue(op.Module, out var ofModule) ? ofModule.Count(h => SymbolEqualityComparer.Default.Equals(h, op.Type)) : 0;
            if (op.Module is not null ? moduled != 1 || count != 0 : count != 1)
            {
                context.ReportDiagnostic(count + moduled == 0
                    ? Missing(op)
                    : Diagnostic.Create(Descriptors.DuplicateHandler, op.Location, op.Name, op.Type.ToDisplayString(), count + moduled));
            }
        }
        DuplicateNames(context, operations);
        // Written even when a check failed, so the build reports that check alone, not the composition it would have produced.
        var bindings = Bind(context, compilation, role, referenced, ownAdapters, out var routed);
        operations = [.. operations.GroupBy(o => o.Name, StringComparer.Ordinal).Select(g => g.First())];
        var words = WordsFor(context, compilation, ownWords, operations.Select(o => o.Access));

        // Levee's core decides the join, and Levee's invitations, where composed, hold what it's decided against. A test's root
        // composes through the app's, as LEVEE210 holds it.
        if (!Roles.IsTest(role) && !LeveeModules.Provide(compilation, modules, LeveeModules.Invitations))
        {
            foreach (var op in operations.Where(o => o.Joins == InvitedJoin))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.InvitationsUncomposed, op.Location, compilation.AssemblyName, op.Type.ToDisplayString()));
            }
        }
        // A port a module provides, taken where no module composed provides it: its stand-in would refuse every call as it runs.
        if (!Roles.IsTest(role))
        {
            foreach (var taking in ownTaken.Concat(LeveeModules.TakenBy(referenced)).Where(t => !LeveeModules.Provide(modules, t.Port))
                .GroupBy(t => t.Port, SymbolEqualityComparer.Default).OrderBy(g => g.Key!.Name, StringComparer.Ordinal))
            {
                var port = (INamedTypeSymbol)taking.Key!;
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.PortUncomposed, Location.None, compilation.AssemblyName, port.Name,
                    string.Join(", ", taking.Select(t => t.Type).Distinct().OrderBy(t => t, StringComparer.Ordinal)), LeveeModules.PackageOf(port)));
            }
        }
        var source = new StringBuilder()
            .AppendLine("// <auto-generated/>")
            .AppendLine("#nullable enable")
            .Append(OwnNamespace(compilation, role, out var ownNamespace))
            .AppendLine(Serves(operations));
        foreach (var module in modules)
        {
            source.AppendLine($"[assembly: global::Levee.LeveeComposedModule({Literal(module.Name)}, {module.Schema}"
                + string.Concat(module.Provides.Select(p => $", typeof({p.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)})")) + ")]");
        }
        source
            .AppendLine($"namespace {ownNamespace}")
            .AppendLine("{")
            .AppendLine("    /// <summary>The app's composition: its catalog, and the registration every host shares.</summary>")
            .AppendLine("    " + Known.GeneratedCode)
            .AppendLine($"    {(role == Role.Composition ? "public" : "internal")} static class LeveeComposition")
            .AppendLine("    {")
            .AppendLine("        /// <summary>Every operation this host can see.</summary>")
            .AppendLine("        public static global::Levee.OperationCatalog Catalog { get; } = new global::Levee.OperationCatalog(new global::Levee.OperationDescriptor[]")
            .AppendLine("        {");
        foreach (var op in operations.OrderBy(o => o.Name, StringComparer.Ordinal))
        {
            source.AppendLine($"            {DescriptorOf(op)},");
        }
        source.AppendLine("        }"
            + (refusals.Count == 0 ? "" : $", refusals: new string[] {{ {string.Join(", ", refusals.Select(Literal))} }}")
            + (words.Count == 0 ? "" : $", words: {WordsArgument(words)}") + ");")
            .AppendLine()
            .AppendLine("        /// <summary>")
            .AppendLine("        /// The modules of Levee's own this app composes, by the one reference to each: what <c>LeveeSchema.Modules</c> installs as")
            .AppendLine("        /// the owner's deploy step, and <see cref=\"AddLeveeOperations\"/> registers.")
            .AppendLine("        /// </summary>")
            .AppendLine("        public static global::System.Collections.Generic.IReadOnlyList<global::Levee.LeveeModule> Modules { get; } = new global::Levee.LeveeModule[]")
            .AppendLine("        {");
        foreach (var module in modules)
        {
            source.AppendLine($"            new {module.Type.ToDisplayString(Global)}(),");
        }
        source.AppendLine("        };")
            .AppendLine()
            .AppendLine("        /// <summary>")
            .AppendLine("        /// The pipeline over <see cref=\"Catalog\"/>, every handler and adapter, and each port bound: to its one adapter, or to the")
            .AppendLine("        /// one its setting in <paramref name=\"configuration\"/> names (checked as the port resolves, and every one as a Host starts).")
            .AppendLine("        /// </summary>")
            .AppendLine("        /// <param name=\"services\">The host's services.</param>")
            .AppendLine("        /// <param name=\"configuration\">The settings that choose adapters.</param>")
            .AppendLine("        /// <param name=\"configure\">Levee's options.</param>")
            .AppendLine("        /// <returns><paramref name=\"services\"/>.</returns>")
            .AppendLine("        public static global::Microsoft.Extensions.DependencyInjection.IServiceCollection AddLeveeOperations(")
            .AppendLine("            this global::Microsoft.Extensions.DependencyInjection.IServiceCollection services,")
            .AppendLine("            global::Microsoft.Extensions.Configuration.IConfiguration? configuration = null,")
            .AppendLine("            global::System.Action<global::Levee.LeveeOptions>? configure = null)")
            .AppendLine("        {")
            .AppendLine(modules.Count == 0
                ? "            global::Levee.LeveeServiceCollectionExtensions.AddLevee(services, Catalog, configure);"
                : "            global::Levee.LeveeServiceCollectionExtensions.AddLeveeComposition(services, Catalog, configure, configuration, Modules);");
        foreach (var r in registrations)
        {
            source.AppendLine($"            {r}.Register(services, configuration);");
        }
        foreach (var (port, setting, adapters) in bindings)
        {
            var lifetimes = string.Join(", ", adapters.Select(a => $"[{Literal(a.Name)}] = (global::Levee.AdapterLifetime){a.Lifetime}"));
            var fallback = Known.DefaultAdapter(port) is { } name ? Literal(name) : "null";
            source.AppendLine($"            global::Levee.PortSelection.Bind<{port.ToDisplayString(Global)}>(services, configuration, {Literal(setting)}, {Literal(port.ToDisplayString())}, "
                + $"new global::System.Collections.Generic.Dictionary<string, global::Levee.AdapterLifetime> {{ {lifetimes} }}, {fallback});");
        }
        foreach (var (port, names, singleton) in routed)
        {
            var type = port.ToDisplayString(Global);
            var all = $"new[] {{ {string.Join(", ", names.Select(Literal))} }}";
            // Those the deployment offers, where the set says which setting lists them: the others aren't registered.
            var offered = Known.OfferedBy(port) is { Length: > 0 } offeredBy
                ? $"global::Levee.PortSelection.Offer<{type}>(services, configuration, {Literal(offeredBy)}, {Literal(port.ToDisplayString())}, {all})"
                : all;
            // As long-lived as its adapters allow: a singleton router may take a set of singletons.
            source.AppendLine("            {").AppendLine($"                var offered = {offered};")
                .AppendLine($"                global::Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.Add{(singleton ? "Singleton" : "Scoped")}<global::Levee.IAdapters<{type}>>(services, "
                + $"provider => new global::Levee.Adapters<{type}>(provider, offered));").AppendLine("            }");
        }
        source.AppendLine("            return services;").AppendLine("        }").AppendLine("    }").AppendLine("}");
        context.AddSource("Levee.Composition.g.cs", source.ToString());
    }

    /// <summary>Whether the port's setting chose the adapter, as the registration asks it; null for an adapter no setting chooses.</summary>
    private static string? Chosen(AdapterModel a) =>
        a.Name is not null && Known.IsMany(a.Port) ? Offered(a)
        : a.Name is not null && Known.SelectedBy(a.Port) is { Length: > 0 } setting
            ? Known.DefaultAdapter(a.Port) is { } fallback
                ? $"global::Levee.PortSelection.Wants(configuration, {Literal(setting)}, {Literal(a.Name)}, {Literal(fallback)})"
                : $"global::Levee.PortSelection.Wants(configuration, {Literal(setting)}, {Literal(a.Name)})"
            : null;

    /// <summary>Whether a set's setting offers the adapter, as its registration and its settings ask it; null for a set no setting offers.</summary>
    private static string? Offered(AdapterModel a) =>
        a.Name is { } name && Known.OfferedBy(a.Port) is { Length: > 0 } offeredBy ? $"global::Levee.PortSelection.Offers(configuration, {Literal(offeredBy)}, {Literal(name)})" : null;

    private const string AdapterSetupAttribute = "Levee.AdapterSetupAttribute";

    /// <summary>
    /// The methods marked [AdapterSetup] that the registration calls, and whether each takes the configuration as optional;
    /// any it can't call, or that something else could, refused (LEVEE118).
    /// </summary>
    private static List<(IMethodSymbol Method, bool Optional)> Setups(List<INamedTypeSymbol> own, Role role, SourceProductionContext context)
    {
        const string Services = "Microsoft.Extensions.DependencyInjection.IServiceCollection";
        const string Configuration = "Microsoft.Extensions.Configuration.IConfiguration";
        static string Named(ITypeSymbol type) => type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString();
        static bool Reachable(INamedTypeSymbol? type) =>
            type is null || (type.DeclaredAccessibility is Accessibility.Internal or Accessibility.Public && !type.IsFileLocal && !type.IsGenericType
                && Reachable(type.ContainingType));
        List<(IMethodSymbol, bool)> found = [];
        foreach (var method in own.SelectMany(t => t.GetMembers()).OfType<IMethodSymbol>()
            .Where(m => m.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == AdapterSetupAttribute)))
        {
            var parameters = method.Parameters;
            var why = role != Role.Adapter ? $"it's in a {role} project, where no adapter's registration calls it"
                : !method.IsStatic || method.IsGenericMethod || method.MethodKind != MethodKind.Ordinary ? "it isn't a static, non-generic method"
                : method.IsAsync ? "it's async, and the app's composition ends before what it awaits does"
                : method.DeclaredAccessibility != Accessibility.Internal
                    ? "it isn't internal to its project, so something other than its registration may call it, and register it twice"
                : !Reachable(method.ContainingType)
                    ? "its registration can't name the type it's in (a generic type, a file-local one, or one private to another): declare it in an internal or public static class"
                : parameters.Length != 2 || parameters.Any(p => p.RefKind != RefKind.None) || Named(parameters[0].Type) != Services || Named(parameters[1].Type) != Configuration
                    ? "it doesn't take (IServiceCollection services, IConfiguration configuration), which its registration hands it"
                : !method.ReturnsVoid && Named(method.ReturnType) != Services ? "it answers something other than the IServiceCollection, which no one reads"
                : null;
            if (why is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.AdapterSetup, method.Locations.FirstOrDefault() ?? Location.None,
                    $"{method.ContainingType.Name}.{method.Name}", why, method.Name));
                continue;
            }
            found.Add((method, parameters[1].Type.NullableAnnotation == NullableAnnotation.Annotated));
        }
        return found;
    }

    /// <summary>
    /// A queued job names its input's type alone, and the worker resolves the one <c>IProcess&lt;TInput&gt;</c> for it, so two
    /// for one input leave which runs to registration order. Across the root's own and every Application it references; a
    /// test part reports only where its own process is one of them, as the app's root reported the rest.
    /// </summary>
    private static void DuplicateProcesses(SourceProductionContext context, Compilation compilation, List<(INamedTypeSymbol Process, ITypeSymbol Input)> own, bool ownOnly)
    {
        var all = own.Concat(compilation.SourceModule.ReferencedAssemblySymbols.Where(a => Roles.Of(a) == Role.Application)
            .SelectMany(a => AllTypes(a.GlobalNamespace)).SelectMany(Processed));
        foreach (var group in all.GroupBy(p => p.Input, SymbolEqualityComparer.Default).Where(g => g.Count() > 1))
        {
            var mine = group.FirstOrDefault(p => own.Contains(p));
            if (ownOnly && mine.Process is null)
            {
                continue;
            }
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.DuplicateProcess, mine.Process?.Locations.FirstOrDefault() ?? Location.None,
                group.Key!.ToDisplayString(), group.Count(), string.Join(", ", group.Select(p => p.Process.ToDisplayString()))));
        }
    }

    /// <summary>
    /// LEVEE103: two distinct operations sharing a name, or the MCP tool name each dot an underscore makes of theirs, each named
    /// with where it's declared. The same declaration reached twice (a module by two references) is one, never two.
    /// </summary>
    private static void DuplicateNames(SourceProductionContext context, IReadOnlyList<OperationModel> operations)
    {
        var distinct = operations.GroupBy(o => o.Type, SymbolEqualityComparer.Default).Select(g => g.First()).ToList();
        foreach (var group in distinct.GroupBy(o => o.Name, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.DuplicateName, group.First().Location, group.Key,
                string.Join(", ", group.Select(o => o.Origin))));
        }
        foreach (var group in distinct.GroupBy(o => o.Tool, StringComparer.Ordinal).Where(g => g.Select(o => o.Name).Distinct(StringComparer.Ordinal).Count() > 1))
        {
            var first = group.First();
            var second = group.First(o => o.Name != first.Name);
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.ToolNameClash, first.Location, first.Name, second.Name, group.Key, first.Origin, second.Origin));
        }
    }

    /// <summary><c>Levee.Join.Invited</c>, as an operation's attribute carries it.</summary>
    private const int InvitedJoin = 2;

    private static string DescriptorOf(OperationModel op)
    {
        var types = $"{op.Type.ToDisplayString(Global)}, {op.Result.ToDisplayString(Argument)}";
        // A join only where it fits (LEVEE129 refuses the rest): its overload takes no other scope.
        var joins = op.Joins != 0 && !op.Streams && !op.Platform && !op.CallerScoped && !op.Unscoped;
        var flags = $"{(joins ? $"(global::Levee.Join){op.Joins}" : op.Platform ? "true" : "false")}, {(op.Internal ? "true" : "false")}"
            + (op.Metadata.Count == 0 ? "" : $", metadata: new global::System.Attribute[] {{ {string.Join(", ", op.Metadata)} }}")
            + (op.Errors.Count == 0 || op.Streams ? "" : $", errors: new string[] {{ {string.Join(", ", op.Errors.Select(Literal))} }}")
            + (op.CallerScoped ? ", callerScoped: true" : "")
            + (op.Unscoped ? ", unscoped: true" : "")
            + (op.ParentLevel && !op.Streams ? ", level: global::Levee.ScopeLevel.Parent" : "")
            // A reference type's nullability is the contract's, lost to the type at run time: carried, so every side reads it.
            + (op.Result is { IsReferenceType: true, NullableAnnotation: not NullableAnnotation.NotAnnotated } ? ", resultNullable: true" : "");
        // Where it takes null below its own place, which no type holds at run time: only where it has a place below.
        var nulls = ContractShape.Nulls(op.Result) is { Length: > 1 } below ? $".HoldingResult({Literal(below)})" : "";
        var holders = op.EveryHolder ? ".ReachingEveryHolder()" : op.Consenting ? ".ConsentingForHolder()" : "";
        var module = op.Module is null ? "" : $".OfModule({Literal(op.Module)})";
        var destructive = op.Destructive ? ".DestructiveCall()" : "";
        var ends = op.EndsPartition ? ".EndingPartition()" : "";
        return (op.Streams
            ? $"global::Levee.OperationDescriptor.CreateSubscription<{types}>({Literal(op.Name)}, {Literal(op.Summary)}, {Literal(op.Access)}, {flags})"
            : $"global::Levee.OperationDescriptor.{(joins ? "CreateJoining" : "Create")}<{types}>({Literal(op.Name)}, {Literal(op.Summary)}, {Literal(op.Access)}, "
                + $"(global::Levee.Effects){op.Effects}, (global::Levee.Idempotency){op.Idempotency}, {flags})") + nulls + holders + module + destructive + ends;
    }

    /// <summary>
    /// A test over an app with a Composition project: its own operations and handlers, added on top of the app's catalog
    /// (<c>AddLeveeTestOperations</c> after the composition's <c>AddLeveeOperations</c>).
    /// </summary>
    private static void ComposeTestPart(SourceProductionContext context, Compilation compilation, Role role, List<OperationModel> own, List<HandlerModel> ownHandlers,
        string? ownRegistration, List<WordLine> ownWords)
    {
        var handled = ownHandlers.Select(h => h.Operation)
            .Concat(compilation.SourceModule.ReferencedAssemblySymbols.SelectMany(a => a.GetAttributes())
                .Where(a => a.AttributeClass?.ToDisplayString() == Known.HandlesAttribute)
                .Select(a => a.ConstructorArguments.FirstOrDefault().Value as INamedTypeSymbol)
                .Where(t => t is not null)
                .Select(t => t!))
            .ToList();
        foreach (var op in own)
        {
            var count = handled.Count(h => SymbolEqualityComparer.Default.Equals(h, op.Type));
            if (count != 1)
            {
                context.ReportDiagnostic(count == 0
                    ? Missing(op)
                    : Diagnostic.Create(Descriptors.DuplicateHandler, op.Location, op.Name, op.Type.ToDisplayString(), count));
            }
        }
        // A test's handler for the app's own operation would quietly replace the app's at run time. One for an operation of the
        // test's own that isn't in own was refused already (LEVEE104), and that refusal is the error to fix.
        foreach (var h in ownHandlers.Where(h => !own.Any(o => SymbolEqualityComparer.Default.Equals(o.Type, h.Operation))
            && !SymbolEqualityComparer.Default.Equals(h.Operation.ContainingAssembly, compilation.Assembly)))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.DuplicateHandler, h.Handler.Locations.FirstOrDefault() ?? Location.None,
                h.Operation.Name, h.Operation.ToDisplayString(), 2));
        }
        var source = new StringBuilder()
            .AppendLine("// <auto-generated/>")
            .AppendLine("#nullable enable")
            .Append(OwnNamespace(compilation, role, out var ownNamespace))
            .AppendLine($"namespace {ownNamespace}")
            .AppendLine("{")
            .AppendLine("    " + Known.GeneratedCode)
            .AppendLine("    internal static class LeveeTestComposition")
            .AppendLine("    {")
            .AppendLine("        /// <summary>This test's own operations.</summary>")
            .AppendLine("        public static global::Levee.OperationDescriptor[] Operations { get; } = new global::Levee.OperationDescriptor[]")
            .AppendLine("        {");
        foreach (var op in own.OrderBy(o => o.Name, StringComparer.Ordinal))
        {
            source.AppendLine($"            {DescriptorOf(op)},");
        }
        source.AppendLine("        };")
            .AppendLine()
            .AppendLine("        /// <summary>This test's operations, handlers and adapters, on top of the app's composition.</summary>")
            .AppendLine("        public static global::Microsoft.Extensions.DependencyInjection.IServiceCollection AddLeveeTestOperations(")
            .AppendLine("            this global::Microsoft.Extensions.DependencyInjection.IServiceCollection services)")
            .AppendLine("        {")
            .AppendLine(ownWords.Count == 0
                ? "            global::Levee.LeveeServiceCollectionExtensions.AddLeveePart(services, Operations);"
                : $"            global::Levee.LeveeServiceCollectionExtensions.AddLeveePart(services, Operations, {WordsArgument(ownWords)});");
        if (ownRegistration is not null)
        {
            source.AppendLine($"            global::Levee.Generated.{ownRegistration}.Register(services);");
        }
        source.AppendLine("            return services;").AppendLine("        }").AppendLine("    }").AppendLine("}");
        context.AddSource("Levee.TestComposition.g.cs", source.ToString());
    }

    /// <summary>
    /// Every port the composition sees, checked against its adapters. In a Host every port must be bound; a test or a Tool
    /// binds what it references. Returns the ports a setting chooses between, each read as it first resolves.
    /// </summary>
    private static List<(INamedTypeSymbol Port, string Setting, (string Name, int Lifetime)[] Adapters)> Bind(SourceProductionContext context, Compilation compilation, Role role,
        List<IAssemblySymbol> referenced, List<AdapterModel> ownAdapters, out List<(INamedTypeSymbol Port, string[] Names, bool Singleton)> routed)
    {
        var ports = AllTypes(compilation.Assembly.GlobalNamespace)
            .Concat(referenced.Where(a => Roles.Of(a) == Role.Application).SelectMany(a => AllTypes(a.GlobalNamespace)).Where(t => t.DeclaredAccessibility == Accessibility.Public))
            .Where(Known.IsPort)
            .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default)
            .ToList();
        var adapts = ownAdapters.Select(a => (Port: (INamedTypeSymbol)a.Port, a.Name, a.Lifetime))
            .Concat(referenced.SelectMany(a => a.GetAttributes())
                .Where(a => a.AttributeClass?.ToDisplayString() == Known.AdaptsAttribute)
                .Where(a => a.ConstructorArguments.Length == 3 && a.ConstructorArguments[0].Value is INamedTypeSymbol)
                .Select(a => (Port: (INamedTypeSymbol)a.ConstructorArguments[0].Value!, Name: a.ConstructorArguments[1].Value as string,
                    Lifetime: a.ConstructorArguments[2].Value is int l ? l : 0)))
            .ToList();

        var bindings = new List<(INamedTypeSymbol, string, (string Name, int Lifetime)[])>();
        routed = [];
        foreach (var port in ports.OrderBy(p => p.ToDisplayString(), StringComparer.Ordinal))
        {
            var mine = adapts.Where(a => SymbolEqualityComparer.Default.Equals(a.Port, port)).ToList();
            var location = port.Locations.FirstOrDefault(l => l.IsInSource) ?? Location.None;
            var setting = Known.SelectedBy(port);
            string? problem = null;
            if (Known.IsMany(port))
            {
                var named = mine.Where(a => a.Name is not null).ToList();
                problem = setting is not null ? "a set (Many) is served by every adapter, so no setting chooses one. Fix: remove SelectedBy, or drop Many if one adapter serves at a time; a deployment that offers only some lists them in OfferedBy's setting"
                    : Known.OfferedBy(port) is { } offeredBy && (string.IsNullOrWhiteSpace(offeredBy) || (named.Count == 0 && mine.Count > 0))
                        ? string.IsNullOrWhiteSpace(offeredBy) ? $"OfferedBy is empty. Fix: name the configuration key that lists the adapters a deployment offers, like Offered:{Short(port)}"
                        : $"OfferedBy lists the adapters a deployment offers by name, and its adapters have none. Fix: name each [Adapter(\"<your-adapter>\")], or remove OfferedBy"
                    : Known.DefaultAdapter(port) is { } fallback ? $"a set (Many) is served by every adapter, so there's no one adapter for Default '{fallback}' to stand in for. Fix: remove Default, or drop Many and add SelectedBy if one adapter serves at a time"
                    : named.Count > 0 && named.Count < mine.Count ? "a routed set names every adapter, or none. Fix: name each [Adapter(\"<your-adapter>\")], or none of them"
                    : named.GroupBy(a => a.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice ? $"two adapters are named '{twice.Key}'. Fix: give each a distinct name"
                    : null;
                if (problem is not null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(Descriptors.PortBinding, location, port.ToDisplayString(), problem));
                }
                else if (named.Count > 0)
                {
                    routed.Add((port, named.Select(a => a.Name!).OrderBy(n => n, StringComparer.Ordinal).ToArray(), named.All(a => a.Lifetime == 1)));
                }
                continue;
            }
            if (mine.Count == 0)
            {
                // A Tool (a migrator, the role bootstrap) binds what it references, as a test does: its operations are few, and
                // one that needs an unbound port fails at its first resolution, naming the port.
                if (role is Role.Host or Role.Composition)
                {
                        context.ReportDiagnostic(Diagnostic.Create(Descriptors.UnboundPort, location, port.ToDisplayString()));
                }
                continue;
            }
            if (Known.OfferedBy(port) is not null)
            {
                problem = $"OfferedBy lists which adapters of a set a deployment offers, and it isn't a set. Fix: remove OfferedBy; SelectedBy = \"Providers:{Short(port)}\" chooses its one adapter, or declare [Port(Many = true, OfferedBy = \"<YourSection>:<YourSet>\")] if all may serve at once";
            }
            else if (setting is null && Known.DefaultAdapter(port) is not null)
            {
                problem = $"it has a Default but no SelectedBy, so there's no setting for it to stand in for. Fix: add [Port(SelectedBy = \"Providers:{Short(port)}\")], or drop Default";
            }
            else if (setting is null)
            {
                problem = mine.Count > 1 ? $"{mine.Count} adapters, and nothing chooses between them. Fix: add [Port(SelectedBy = \"Providers:{Short(port)}\")] and name each [Adapter(\"<your-adapter>\")]; if all serve at once, declare [Port(Many = true)]"
                    : mine[0].Name is { } named ? $"its adapter is named '{named}', but no setting chooses it. Fix: add [Port(SelectedBy = \"Providers:{Short(port)}\")], or drop the name if it's the only adapter there will be" : null;
            }
            else if (string.IsNullOrWhiteSpace(setting))
            {
                problem = $"SelectedBy is empty. Fix: name the configuration key that chooses the adapter, like Providers:{Short(port)}";
            }
            else if (mine.Any(a => string.IsNullOrWhiteSpace(a.Name)))
            {
                problem = $"{setting} chooses its adapter, so each needs a name. Fix: name every adapter, [Adapter(\"<your-adapter>\")], with the value {setting} takes";
            }
            else if (mine.GroupBy(a => a.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
            {
                problem = $"two adapters are named '{twice.Key}'. Fix: give each a distinct name";
            }
            else if (Known.DefaultAdapter(port) is { } fallback && !mine.Any(a => a.Name == fallback))
            {
                problem = $"its Default '{fallback}' names no adapter. Fix: name one of {string.Join(", ", mine.Select(a => $"'{a.Name}'"))}, or add the adapter it names";
            }
            if (problem is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.PortBinding, location, port.ToDisplayString(), problem));
            }
            else if (setting is not null)
            {
                bindings.Add((port, setting, mine.Select(a => (a.Name!, a.Lifetime)).OrderBy(n => n.Item1, StringComparer.Ordinal).ToArray()));
            }
        }
        return bindings;
    }

    /// <summary>The ports <paramref name="type"/> adapts. With a context, reports a named adapter that adapts none.</summary>
    private static List<AdapterModel> Adapted(INamedTypeSymbol type, SourceProductionContext? context)
    {
        if (type.TypeKind != TypeKind.Class || type.IsAbstract || type.IsGenericType || type.DeclaredAccessibility == Accessibility.Private)
        {
            return [];
        }
        var name = Known.AdapterName(type);
        var lifetime = Known.AdapterLifetime(type);
        var ports = type.AllInterfaces.Where(Known.IsPort).Select(p => new AdapterModel(type, p, name, lifetime)).ToList();
        if (ports.Count == 0 && Known.IsNamedAdapter(type))
        {
            context?.ReportDiagnostic(Diagnostic.Create(Descriptors.OrphanAdapter, type.Locations.FirstOrDefault() ?? Location.None, type.ToDisplayString()));
        }
        return ports;
    }

    /// <summary>
    /// A concrete implementation of <paramref name="contract"/> (Levee's), a struct among them: one the registration can't
    /// compose is told so (<see cref="Uncomposable"/>), never left out unsaid.
    /// </summary>
    private static bool Asked(INamedTypeSymbol type, string contract) =>
        type.TypeKind is TypeKind.Class or TypeKind.Struct && !type.IsAbstract && type.AllInterfaces.Any(i => i.ToDisplayString() == contract);

    /// <summary>Why the generated registration can't compose <paramref name="type"/>; null where it can.</summary>
    private static string? Uncomposable(INamedTypeSymbol type) =>
        type.TypeKind == TypeKind.Struct ? "a struct, which the container composes only as a class" : Unnameable(type);

    /// <summary>Why the generated registration can't name <paramref name="type"/>; null where it can.</summary>
    private static string? Unnameable(INamedTypeSymbol type) =>
        type.IsFileLocal ? "file-local"
        : type.IsGenericType ? "generic, with nothing to close it"
        : type.DeclaredAccessibility is not (Accessibility.Internal or Accessibility.Public) ? "private to the type it's in"
        : type.ContainingType is { } outer ? Unnameable(outer) is { } why ? $"in a type that's {why}" : null
        : null;

    private static IEnumerable<HandlerModel> Handled(INamedTypeSymbol type)
    {
        if (type.TypeKind != TypeKind.Class || type.IsAbstract || type.IsGenericType || type.DeclaredAccessibility == Accessibility.Private)
        {
            yield break;
        }
        foreach (var i in type.AllInterfaces.Where(i => Known.Is(i, "IOperationHandler", 2) || Known.Is(i, "ISubscriptionHandler", 2)
            || Known.Is(i, "IResumableSubscriptionHandler", 2)))
        {
            if (i.TypeArguments[0] is INamedTypeSymbol operation)
            {
                var resumes = Known.Is(i, "IResumableSubscriptionHandler", 2);
                yield return new HandlerModel(type, operation, i.TypeArguments[1], resumes || Known.Is(i, "ISubscriptionHandler", 2)) { Resumes = resumes };
            }
        }
    }

    /// <summary>
    /// Application's own classes its handlers and processes take, at any depth: the internal services they share (a store
    /// holding several repositories, a calculation over ports), registered as they are, scoped. A record, a public class, or a
    /// class that takes a value (a string, a number) isn't one: that's settings, which Composition binds and registers.
    /// </summary>
    private static List<INamedTypeSymbol> Helpers(IEnumerable<INamedTypeSymbol> roots, IAssemblySymbol assembly)
    {
        var found = new List<INamedTypeSymbol>();
        var seen = new HashSet<INamedTypeSymbol>(roots, SymbolEqualityComparer.Default);
        var pending = new Queue<INamedTypeSymbol>(seen);
        while (pending.Count > 0)
        {
            var constructor = pending.Dequeue().InstanceConstructors
                .Where(c => c.DeclaredAccessibility is not Accessibility.Private)
                .OrderByDescending(c => c.Parameters.Length)
                .FirstOrDefault();
            foreach (var parameter in constructor?.Parameters ?? [])
            {
                if (parameter.Type is INamedTypeSymbol { TypeKind: TypeKind.Class, IsAbstract: false, IsStatic: false, IsRecord: false } helper && Closed(helper)
                    && !Public(helper)
                    && SymbolEqualityComparer.Default.Equals(helper.ContainingAssembly, assembly)
                    && Injectable(helper) && seen.Add(helper))
                {
                    found.Add(helper);
                    pending.Enqueue(helper);
                }
            }
        }
        return [.. found.OrderBy(t => t.ToDisplayString(), StringComparer.Ordinal)];
    }

    private static bool Public(INamedTypeSymbol type) =>
        type.DeclaredAccessibility == Accessibility.Public && (type.ContainingType is not { } outer || Public(outer));

    /// <summary>A type the container can construct as named: no type parameter left open in it or in a type it's nested in.</summary>
    private static bool Closed(ITypeSymbol type) => type switch
    {
        ITypeParameterSymbol => false,
        IArrayTypeSymbol array => Closed(array.ElementType),
        INamedTypeSymbol named => !named.IsUnboundGenericType && named.TypeArguments.All(Closed) && (named.ContainingType is null || Closed(named.ContainingType)),
        _ => true,
    };

    /// <summary>A class whose widest constructor takes only services (interfaces and classes), never a value.</summary>
    private static bool Injectable(INamedTypeSymbol type) =>
        type.InstanceConstructors.Where(c => c.DeclaredAccessibility is not Accessibility.Private).OrderByDescending(c => c.Parameters.Length).FirstOrDefault() is { } constructor
        && constructor.Parameters.All(p => p.Type.TypeKind is TypeKind.Interface or TypeKind.Class && p.Type.SpecialType != SpecialType.System_String);

    private static IEnumerable<(INamedTypeSymbol Process, ITypeSymbol Input)> Processed(INamedTypeSymbol type) =>
        type.TypeKind != TypeKind.Class || type.IsAbstract || type.IsGenericType || type.DeclaredAccessibility == Accessibility.Private
            ? []
            : type.AllInterfaces.Where(i => Known.Is(i, "IProcess", 1)).Select(i => (type, i.TypeArguments[0]));
}
