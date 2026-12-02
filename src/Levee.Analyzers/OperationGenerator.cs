using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Levee.Analyzers;

/// <summary>
/// In every roled project: the assembly's role attribute, and its handlers' registration. In a Host or Test project, the
/// composition root: the catalog of every operation it can see, and <c>AddLeveeOperations</c> registering the pipeline
/// and every handler. Missing, duplicate and malformed operations fail the build here.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed partial class OperationGenerator : IIncrementalGenerator
{
    private static readonly SymbolDisplayFormat Global = SymbolDisplayFormat.FullyQualifiedFormat;

    /// <summary>What this generator publishes on an assembly beyond its role (<c>LeveeRole</c>'s <c>Metadata</c>): 1, <c>LeveeHeldSecret</c>.</summary>
    private const int HeldSecretsMetadata = 1;

    /// <summary>For type arguments: keeps a result's <c>?</c>, which <c>typeof</c> can't take but a generic argument must.</summary>
    private static readonly SymbolDisplayFormat Argument =
        SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);
    private static readonly Regex OperationName = new("^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)*$", RegexOptions.CultureInvariant);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var role = context.AnalyzerConfigOptionsProvider.Select((o, _) => Roles.Parse(Roles.Declared(o.GlobalOptions)));
        context.RegisterSourceOutput(context.CompilationProvider.Combine(role), (spc, pair) => Generate(spc, pair.Left, pair.Right));
    }

    private static void Generate(SourceProductionContext context, Compilation compilation, Role role)
    {
        if (role == Role.None || !Roles.UsesLevee(compilation))
        {
            return;
        }

        var own = AllTypes(compilation.Assembly.GlobalNamespace).ToList();
        var operations = own.Select(t => Operation(t, context, compilation)).Where(o => o is not null).Select(o => o!).ToList();
        var handlers = own.SelectMany(Handled).ToList();
        var processes = role is Role.Application or Role.Test ? own.SelectMany(Processed).ToList() : [];
        var helpers = role is Role.Application or Role.Test
            ? Helpers(handlers.Select(h => h.Handler).Concat(processes.Select(p => p.Process)), compilation.Assembly)
            : [];
        // A contract is Contracts'; the platform's own (internal) operations may sit with the application; a test declares its own.
        if (role is not (Role.Contracts or Role.Application or Role.Test or Role.TestSupport))
        {
            foreach (var op in operations)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.MalformedOperation, op.Location, op.Type.ToDisplayString(),
                    $"an operation is declared in a {role} project. Fix: declare it in Contracts, or in Application if it's the platform's own (Internal = true)"));
            }
        }
        // An operation in Application is out of every client's sight (Contracts' catalog doesn't see it), so it may only be internal.
        foreach (var op in role == Role.Application ? operations.Where(o => !o.Internal) : [])
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.MalformedOperation, op.Location, op.Type.ToDisplayString(),
                "an operation in Application is the platform's own, never a client's. Fix: declare it Internal = true, or move it to Contracts"));
        }
        // A test's fakes are wired by the test itself; only one it marks [Adapter] is composed like an Adapter project's.
        var adapters = role switch
        {
            Role.Adapter => own.SelectMany(t => Adapted(t, context)).ToList(),
            Role.Test or Role.TestSupport => own.Where(Known.IsNamedAdapter).SelectMany(t => Adapted(t, context)).ToList(),
            _ => [],
        };
        var setups = Setups(own, role, context);
        // The composition root is the Composition project when there is one, which every Host shares; else the Host (or a test) itself.
        var referencedRoles = compilation.SourceModule.ReferencedAssemblySymbols.Select(Roles.Of).ToList();
        var composed = referencedRoles.Contains(Role.Composition);
        // A process that sees no application (it only calls one, through an SDK) has nothing to compose.
        var application = referencedRoles.Contains(Role.Application) || handlers.Count > 0 || operations.Count > 0;
        var settings = SettingsOf(own, role, composed, application, adapters, context);
        var registration = "LeveeRegistration_" + Identifier(compilation.AssemblyName ?? "App");
        var registers = handlers.Count > 0 || adapters.Count > 0 || processes.Count > 0 || helpers.Count > 0 || setups.Count > 0 || settings.Count > 0;
        var refusals = Refusals(own, context);
        var events = ProductEvents(own, role, compilation, context);
        Vocabulary.Check(context, compilation, operations.SelectMany(o => new ITypeSymbol[] { o.Type, o.Result }).Concat(events));

        var source = new StringBuilder()
            .AppendLine("// <auto-generated/>")
            .AppendLine("#nullable enable")
            .AppendLine($"[assembly: global::Levee.LeveeRole({Literal(role.ToString())}, Metadata = {HeldSecretsMetadata})]");
        foreach (var code in refusals)
        {
            source.AppendLine($"[assembly: global::Levee.LeveeRefuses({Literal(code)})]");
        }
        foreach (var op in operations)
        {
            // Kept for a key's retry unless it may carry a secret, as the dispatcher decides from the same marks (LeveeJson.FindSecret).
            var replayable = SecretIn(op.Result, Walked(), "") is null;
            source.AppendLine($"[assembly: global::Levee.LeveeContract(typeof({op.Type.ToDisplayString(Global)}), {Literal(ContractShape.Of(op.Type, op.Result, replayable))})]");
        }
        PublishSettings(source, settings);
        foreach (var declared in events)
        {
            source.AppendLine($"[assembly: global::Levee.LeveeEvent(typeof({declared.ToDisplayString(Global)}), {Literal(ContractShape.OfEvent(declared))})]");
        }
        foreach (var type in own)
        {
            if (HeldUnseen(type, out var unpublished) is { } held)
            {
                source.AppendLine(held);
            }
            else if (unpublished is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.Unpublished, type.Locations.FirstOrDefault() ?? Location.None,
                    type.ToDisplayString(), unpublished.Identity.Name));
            }
        }
        if (registers)
        {
            source.AppendLine($"[assembly: global::Levee.LeveeRegistration(typeof(global::Levee.Generated.{registration}))]");
            foreach (var h in handlers)
            {
                source.AppendLine($"[assembly: global::Levee.LeveeHandles(typeof({h.Operation.ToDisplayString(Global)}))]");
            }
            foreach (var a in adapters)
            {
                source.AppendLine($"[assembly: global::Levee.LeveeAdapts(typeof({a.Port.ToDisplayString(Global)}), {(a.Name is null ? "null" : Literal(a.Name))}, (global::Levee.AdapterLifetime){a.Lifetime})]");
            }
            source.AppendLine()
                .AppendLine("namespace Levee.Generated")
                .AppendLine("{")
                .AppendLine("    /// <summary>This assembly's handlers and adapters, for the composition root to register.</summary>")
                .AppendLine("    [global::System.CodeDom.Compiler.GeneratedCode(\"Levee\", \"0.0.1\")]")
                .AppendLine("    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]")
                .AppendLine($"    public static class {registration}")
                .AppendLine("    {")
                .AppendLine("        /// <summary>Registers every handler, and every adapter but those a port's setting in <paramref name=\"configuration\"/> didn't choose.</summary>")
                .AppendLine("        /// <param name=\"services\">The composition root's services.</param>")
                .AppendLine("        /// <param name=\"configuration\">The settings that choose adapters; without them, every adapter is registered.</param>")
                .AppendLine("        public static void Register(global::Microsoft.Extensions.DependencyInjection.IServiceCollection services,")
                .AppendLine("            global::Microsoft.Extensions.Configuration.IConfiguration? configuration = null)")
                .AppendLine("        {");
            // Checked before anything is registered, so a root that passed no configuration is told with nothing half-done.
            if (setups.FirstOrDefault(s => !s.Optional) is { Method: { } required })
            {
                source.AppendLine("            if (configuration is null)").AppendLine("            {")
                    .AppendLine("                throw new global::System.InvalidOperationException(" + Literal($"{required.ContainingType.Name}.{required.Name} sets up {compilation.AssemblyName}'s adapters "
                        + "from the configuration: pass it to AddLeveeOperations, or take IConfiguration? and read it as the adapter is resolved.") + ");")
                    .AppendLine("            }");
            }
            foreach (var h in handlers)
            {
                var contract = h.Streams ? "ISubscriptionHandler" : "IOperationHandler";
                source.AppendLine("            global::Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddScoped<"
                    + $"global::Levee.{contract}<{h.Operation.ToDisplayString(Global)}, {h.Result.ToDisplayString(Argument)}>, {h.Handler.ToDisplayString(Global)}>(services);");
            }
            foreach (var helper in helpers)
            {
                source.AppendLine("            global::Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddScoped<"
                    + $"{helper.ToDisplayString(Global)}>(services);");
            }
            foreach (var (process, input) in processes)
            {
                source.AppendLine("            global::Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddScoped<"
                    + $"global::Levee.IProcess<{input.ToDisplayString(Global)}>, {process.ToDisplayString(Global)}>(services);");
            }
            const string Di = "global::Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions";
            const string Resolve = "global::Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService";
            // One instance per adapter, however many ports it serves: its ports resolve to it, not to copies of it.
            // An adapter its port's setting didn't choose isn't registered: its dependencies needn't resolve where it isn't used.
            foreach (var adapter in adapters.GroupBy(a => a.Adapter, SymbolEqualityComparer.Default))
            {
                var first = adapter.First();
                var type = first.Adapter.ToDisplayString(Global);
                var lifetime = first.Lifetime switch { 1 => "Singleton", 2 => "Transient", _ => "Scoped" };
                var conditions = adapter.Select(Chosen).ToList();
                var indent = "            ";
                if (conditions.All(c => c is not null))
                {
                    source.AppendLine($"            if ({string.Join(" || ", conditions)})").AppendLine("            {");
                    indent = "                ";
                }
                source.AppendLine($"{indent}{Di}.Add{lifetime}<{type}>(services);");
                foreach (var a in adapter)
                {
                    var port = a.Port.ToDisplayString(Global);
                    // Each port by its own condition: an adapter chosen or offered for one port isn't another's for it.
                    var gate = Chosen(a) is { } wants && (indent.Length == 12 || conditions.Count > 1) ? $"if ({wants}) " : "";
                    if (a.Name is null || Known.IsMany(a.Port))
                    {
                        source.AppendLine($"{indent}{gate}{Di}.Add{lifetime}<{port}>(services, static provider => {Resolve}<{type}>(provider));");
                    }
                    if (a.Name is not null)
                    {
                        source.AppendLine($"{indent}{gate}{Di}.AddKeyed{lifetime}<{port}>(services, {Literal(a.Name)}, static (provider, _) => {Resolve}<{type}>(provider));");
                    }
                }
                if (indent.Length > 12)
                {
                    source.AppendLine("            }");
                }
            }
            if (settings.Count > 0)
            {
                BindSettings(source, settings, adapters);
            }
            if (setups.Count > 0)
            {
                // Once per collection, however many roots compose it: a provider's typed client registered twice is refused.
                source.AppendLine("            if (!global::System.Linq.Enumerable.Any(services, static d => d.ServiceType == typeof(SetUp)))").AppendLine("            {")
                    .AppendLine("                global::Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(services, new SetUp());");
                foreach (var (setup, optional) in setups)
                {
                    var name = SyntaxFacts.GetKeywordKind(setup.Name) == SyntaxKind.None ? setup.Name : "@" + setup.Name;
                    source.AppendLine($"                {setup.ContainingType.ToDisplayString(Global)}.{name}(services, {(optional ? "configuration" : "configuration!")});");
                }
                source.AppendLine("            }");
            }
            source.AppendLine("        }");
            if (setups.Count > 0)
            {
                source.AppendLine().AppendLine("        private sealed class SetUp { }");
            }
            source.AppendLine("    }").AppendLine("}");
        }
        context.AddSource("Levee.Assembly.g.cs", source.ToString());
        PrintSettings(context, settings);

        if (role == Role.Composition || (role is Role.Host or Role.Tool or Role.Test && !composed && application))
        {
            Compose(context, compilation, role, operations, handlers, adapters, registers ? registration : null, refusals);
            DuplicateProcesses(context, compilation, processes, ownOnly: false);
            DuplicateSections(context, compilation, settings);
            PortsOnSecrets(context, compilation, settings);
        }
        else if (role is Role.Host or Role.Tool && !composed)
        {
            // A host that only calls an application (through an SDK) serves nothing, whatever Contracts it references.
            context.AddSource("Levee.Serves.g.cs", "// <auto-generated/>\n" + Serves([]) + "\n");
        }
        else if (role == Role.Test && composed && registers)
        {
            ComposeTestPart(context, compilation, operations, handlers, registration);
            DuplicateProcesses(context, compilation, processes, ownOnly: true);
        }
        if (role == Role.Contracts && operations.Any(o => !o.Internal))
        {
            CatalogContracts(context, compilation, operations);
        }
    }

    /// <summary>The codes this assembly's access policies and admissions declare they refuse with, each checked for shape.</summary>
    private static List<string> Refusals(List<INamedTypeSymbol> own, SourceProductionContext context)
    {
        var codes = new List<string>();
        foreach (var type in own.Where(t => t.AllInterfaces.Any(i => i.ToDisplayString() is "Levee.IAccessPolicy" or "Levee.IAdmission")))
        {
            var declared = type.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "Levee.RefusesAttribute");
            foreach (var code in declared?.ConstructorArguments.SelectMany(a => a.Kind == TypedConstantKind.Array ? a.Values : [a]).Select(v => v.Value as string ?? "") ?? [])
            {
                if (!OperationName.IsMatch(code))
                {
                    context.ReportDiagnostic(Diagnostic.Create(Descriptors.MalformedOperation, type.Locations.FirstOrDefault() ?? Location.None, type.ToDisplayString(),
                        $"refusal code '{code}' isn't lowercase snake_case segments joined by dots. Fix: name it <area>.<reason>, like access.tenant"));
                    continue;
                }
                codes.Add(code);
            }
        }
        return codes;
    }

    /// <summary>
    /// The product events this assembly declares (a <c>[ProductEvent]</c> record that isn't an operation), each held to the
    /// shape the catalog publishes and the audit redacts by; and a <c>[ProductEvent]</c> on an operation held to naming its
    /// event (LEVEE119). Downstream reports are keyed by an event's name, so a name is never empty and never two events'.
    /// </summary>
    private static List<INamedTypeSymbol> ProductEvents(List<INamedTypeSymbol> own, Role role, Compilation compilation, SourceProductionContext context)
    {
        var declared = new List<(INamedTypeSymbol Type, string Name)>();
        foreach (var type in own)
        {
            if (type.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == Known.ProductEventAttribute) is not { } attribute)
            {
                continue;
            }
            void Report(string problem) => context.ReportDiagnostic(Diagnostic.Create(Descriptors.MalformedEvent, type.Locations.FirstOrDefault() ?? Location.None,
                type.ToDisplayString(), problem));
            var name = attribute.ConstructorArguments.Length == 1 ? attribute.ConstructorArguments[0].Value as string ?? "" : null;
            var ignore = attribute.NamedArguments.Any(a => a.Key == "Ignore" && a.Value.Value is true);
            if (name is not null && string.IsNullOrWhiteSpace(name))
            {
                Report("its [ProductEvent] name is empty, and downstream reports are keyed by it. Fix: name it as the reports call it, "
                    + "[ProductEvent(\"<Your Event Name>\")], or leave the name out for the type's own (an operation's: its catalog name)");
                continue;
            }
            if (Known.IsOperation(type))
            {
                if (name is not null && ignore)
                {
                    Report($"its [ProductEvent] names its event '{name}' and leaves it out (Ignore = true). Fix: keep one: the name, or Ignore = true for an operation that's no event (a poll, a history read)");
                }
                continue;
            }
            if (ignore)
            {
                Report("Ignore = true leaves out an operation's own event, and this isn't an operation: an event the app declares is sent only when a handler tracks it. "
                    + "Fix: remove Ignore, and track it only where it happened; to send none, stop tracking it");
                continue;
            }
            if (role is not (Role.Contracts or Role.Test or Role.TestSupport))
            {
                Report($"a product event is declared in a {role} project, but it's part of the contract the catalog publishes, read downstream. "
                    + "Fix: declare it in Contracts, beside the operations whose handlers track it; a test declares its own in its project");
                continue;
            }
            if (!type.IsRecord || type.TypeKind != TypeKind.Class || !type.IsSealed || type.IsGenericType || type.DeclaredAccessibility != Accessibility.Public
                || type.ContainingType is not null || ShapeOf(type) != ContractLanguage.Shape.Record)
            {
                Report($"a product event is a public sealed record of its members, top-level and not generic, which the catalog names by its type and the audit writes as an object. "
                    + $"Fix: declare it as [ProductEvent] public sealed record {type.Name}(<YourMembers>), its members its parameters");
                continue;
            }
            if (Untyped(type, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default), "") is { } untyped)
            {
                Report($"its {untyped} is untyped, so the catalog can't show what it holds and the audit can't redact it. Fix: give it a type of its own");
                continue;
            }
            if (Shapeless(type, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default), "", input: false, compilation) is { } shapeless)
            {
                Report($"its {shapeless.Path} {shapeless.Problem}");
                continue;
            }
            declared.Add((type, name ?? type.Name));
        }
        foreach (var named in declared.GroupBy(d => d.Name, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            foreach (var (type, _) in named.Skip(1))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.MalformedEvent, type.Locations.FirstOrDefault() ?? Location.None, type.ToDisplayString(),
                    $"its event is named '{named.Key}', as {named.First().Type.ToDisplayString()}'s is, so downstream can't tell them apart. Fix: give each its own name, [ProductEvent(\"<Your Event Name>\")]"));
            }
        }
        return [.. declared.GroupBy(d => d.Name, StringComparer.Ordinal).Select(g => g.First().Type)];
    }

    /// <summary>
    /// What a client may call, in the project that declares it: the CLI, MCP and an app's own checks read the contract by
    /// name, offline, without the application or its composition. Named for the assembly, so a client of several sees each.
    /// </summary>
    private static void CatalogContracts(SourceProductionContext context, Compilation compilation, List<OperationModel> operations)
    {
        var ns = string.Join(".", (compilation.AssemblyName ?? "App").Split('.').Select(p => Identifier(p)).Select(p => char.IsDigit(p[0]) ? "_" + p : p));
        var source = new StringBuilder()
            .AppendLine("// <auto-generated/>")
            .AppendLine("#nullable enable")
            .AppendLine($"namespace {ns}")
            .AppendLine("{")
            .AppendLine("    /// <summary>The contract this project declares, for clients: no handlers, nothing internal.</summary>")
            .AppendLine("    [global::System.CodeDom.Compiler.GeneratedCode(\"Levee\", \"0.0.1\")]")
            .AppendLine("    public static class LeveeCatalog")
            .AppendLine("    {")
            .AppendLine("        /// <summary>Every operation this project declares that a client may call: internal ones aren't.</summary>")
            .AppendLine("        public static global::Levee.OperationCatalog Catalog { get; } = new global::Levee.OperationCatalog(new global::Levee.OperationDescriptor[]")
            .AppendLine("        {");
        foreach (var op in operations.Where(o => !o.Internal).OrderBy(o => o.Name, StringComparer.Ordinal))
        {
            source.AppendLine($"            {DescriptorOf(op)},");
        }
        source.AppendLine("        });").AppendLine("    }").AppendLine("}");
        context.AddSource("Levee.Contracts.g.cs", source.ToString());
    }

    private static void Compose(SourceProductionContext context, Compilation compilation, Role role, List<OperationModel> own, List<HandlerModel> ownHandlers,
        List<AdapterModel> ownAdapters, string? ownRegistration, List<string> ownRefusals)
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
        var operations = own.Concat(referenced.SelectMany(a => AllTypes(a.GlobalNamespace))
                .Where(t => t.DeclaredAccessibility == Accessibility.Public)
                .Select(t => Operation(t, context, compilation: null))
                .Where(o => o is not null)
                .Select(o => o!))
            .ToList();

        var handled = ownHandlers.Select(h => h.Operation)
            .Concat(referenced.SelectMany(a => a.GetAttributes())
                .Where(a => a.AttributeClass?.ToDisplayString() == Known.HandlesAttribute)
                .Select(a => a.ConstructorArguments.FirstOrDefault().Value as INamedTypeSymbol)
                .Where(t => t is not null)
                .Select(t => t!))
            .ToList();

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
            if (count != 1)
            {
                context.ReportDiagnostic(count == 0
                    ? Missing(op)
                    : Diagnostic.Create(Descriptors.DuplicateHandler, op.Location, op.Name, op.Type.ToDisplayString(), count));
            }
        }
        foreach (var group in operations.GroupBy(o => o.Name, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.DuplicateName, group.First().Location, group.Key,
                string.Join(", ", group.Select(o => o.Type.ToDisplayString()))));
        }
        // Written even when a check failed, so the build reports that check alone, not the composition it would have produced.
        var bindings = Bind(context, compilation, role, referenced, ownAdapters, out var routed);
        operations = [.. operations.GroupBy(o => o.Name, StringComparer.Ordinal).Select(g => g.First())];

        var source = new StringBuilder()
            .AppendLine("// <auto-generated/>")
            .AppendLine("#nullable enable")
            .Append(OwnNamespace(compilation, role, out var ownNamespace))
            .AppendLine(Serves(operations))
            .AppendLine($"namespace {ownNamespace}")
            .AppendLine("{")
            .AppendLine("    /// <summary>The app's composition: its catalog, and the registration every host shares.</summary>")
            .AppendLine("    [global::System.CodeDom.Compiler.GeneratedCode(\"Levee\", \"0.0.1\")]")
            .AppendLine($"    {(role == Role.Composition ? "public" : "internal")} static class LeveeComposition")
            .AppendLine("    {")
            .AppendLine("        /// <summary>Every operation this host can see.</summary>")
            .AppendLine("        public static global::Levee.OperationCatalog Catalog { get; } = new global::Levee.OperationCatalog(new global::Levee.OperationDescriptor[]")
            .AppendLine("        {");
        foreach (var op in operations.OrderBy(o => o.Name, StringComparer.Ordinal))
        {
            source.AppendLine($"            {DescriptorOf(op)},");
        }
        source.AppendLine(refusals.Count == 0 ? "        });" : $"        }}, refusals: new string[] {{ {string.Join(", ", refusals.Select(Literal))} }});")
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
            .AppendLine("            global::Levee.LeveeServiceCollectionExtensions.AddLevee(services, Catalog, configure);");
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

    private static string DescriptorOf(OperationModel op)
    {
        var types = $"{op.Type.ToDisplayString(Global)}, {op.Result.ToDisplayString(Argument)}";
        var flags = $"{(op.Platform ? "true" : "false")}, {(op.Internal ? "true" : "false")}"
            + (op.Metadata.Count == 0 ? "" : $", metadata: new global::System.Attribute[] {{ {string.Join(", ", op.Metadata)} }}")
            + (op.Errors.Count == 0 || op.Streams ? "" : $", errors: new string[] {{ {string.Join(", ", op.Errors.Select(Literal))} }}")
            + (op.CallerScoped ? ", callerScoped: true" : "")
            + (op.Unscoped ? ", unscoped: true" : "")
            // A reference type's nullability is the contract's, lost to the type at run time: carried, so every side reads it.
            + (op.Result is { IsReferenceType: true, NullableAnnotation: not NullableAnnotation.NotAnnotated } ? ", resultNullable: true" : "");
        return op.Streams
            ? $"global::Levee.OperationDescriptor.CreateSubscription<{types}>({Literal(op.Name)}, {Literal(op.Summary)}, {Literal(op.Access)}, {flags})"
            : $"global::Levee.OperationDescriptor.Create<{types}>({Literal(op.Name)}, {Literal(op.Summary)}, {Literal(op.Access)}, "
                + $"(global::Levee.Effects){op.Effects}, (global::Levee.Idempotency){op.Idempotency}, {flags})";
    }

    /// <summary>
    /// A test over an app with a Composition project: its own operations and handlers, added on top of the app's catalog
    /// (<c>AddLeveeTestOperations</c> after the composition's <c>AddLeveeOperations</c>).
    /// </summary>
    private static void ComposeTestPart(SourceProductionContext context, Compilation compilation, List<OperationModel> own, List<HandlerModel> ownHandlers,
        string? ownRegistration)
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
        // A test's handler for the app's own operation would quietly replace the app's at run time.
        foreach (var h in ownHandlers.Where(h => !own.Any(o => SymbolEqualityComparer.Default.Equals(o.Type, h.Operation))))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.DuplicateHandler, h.Handler.Locations.FirstOrDefault() ?? Location.None,
                h.Operation.Name, h.Operation.ToDisplayString(), 2));
        }
        var source = new StringBuilder()
            .AppendLine("// <auto-generated/>")
            .AppendLine("#nullable enable")
            .Append(OwnNamespace(compilation, Role.Test, out var ownNamespace))
            .AppendLine($"namespace {ownNamespace}")
            .AppendLine("{")
            .AppendLine("    [global::System.CodeDom.Compiler.GeneratedCode(\"Levee\", \"0.0.1\")]")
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
            .AppendLine("            global::Levee.LeveeServiceCollectionExtensions.AddLeveePart(services, Operations);");
        if (ownRegistration is not null)
        {
            source.AppendLine($"            global::Levee.Generated.{ownRegistration}.Register(services);");
        }
        source.AppendLine("            return services;").AppendLine("        }").AppendLine("    }").AppendLine("}");
        context.AddSource("Levee.TestComposition.g.cs", source.ToString());
    }

    /// <summary>The operation <paramref name="type"/> declares, or null. With a context, reports what's malformed about it.</summary>
    /// <param name="compilation">The compilation declaring <paramref name="type"/>, whose source its contract's shape is judged from; null
    /// for an operation a referenced assembly declares, judged there.</param>
    private static OperationModel? Operation(INamedTypeSymbol type, SourceProductionContext? context, Compilation? compilation)
    {
        var attribute = type.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == Known.OperationAttribute);
        var contract = type.AllInterfaces.FirstOrDefault(i => Known.Is(i, "IOperation", 1) || Known.Is(i, "ISubscription", 1));
        var streams = contract is not null && Known.Is(contract, "ISubscription", 1);
        if (attribute is null && contract is null)
        {
            return null;
        }

        var location = type.Locations.FirstOrDefault() ?? Location.None;
        void Report(string problem) =>
            context?.ReportDiagnostic(Diagnostic.Create(Descriptors.MalformedOperation, location, type.ToDisplayString(), problem));

        if (type.TypeKind != TypeKind.Class || type.IsAbstract || type.IsGenericType)
        {
            if (attribute is not null || !type.IsAbstract)
            {
                Report("an operation is a non-generic, non-abstract class or record. Fix: declare it as a public sealed record");
            }
            return null;
        }
        if (attribute is null || contract is null)
        {
            Report("an operation needs both [Operation(name, access)] and IOperation<TResult> (or ISubscription<TItem>). Fix: add the one it lacks; dotnet levee generate operation writes the whole shape");
            return null;
        }
        if (!type.IsSealed)
        {
            Report("an operation is sealed, so no subclass carries more than its contract. Fix: declare it a public sealed record");
            return null;
        }
        if (type.AllInterfaces.Count(i => Known.Is(i, "IOperation", 1) || Known.Is(i, "ISubscription", 1)) > 1)
        {
            Report("it declares more than one contract, so a caller sending it as one reads the result of another. Fix: implement exactly one "
                + "IOperation<TResult> or ISubscription<TItem>; what else it answers is an operation of its own");
            return null;
        }
        if (compilation is not null && Untyped(type, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default), "") is { } untyped)
        {
            Report($"its input's {untyped} is untyped, so its schema, redaction and the strict wire can't see what it holds. Fix: give it a type of its own");
            return null;
        }
        foreach (var (what, walked) in new[] { ("input", (ITypeSymbol)type), ("result", contract.TypeArguments[0]) })
        {
            if (compilation is not null && Shapeless(walked, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default), "", what == "input", compilation) is { } shapeless)
            {
                Report($"its {what}'s {shapeless.Path} {shapeless.Problem}");
                return null;
            }
        }
        if (compilation is not null && Unpublished([type, contract.TypeArguments[0]]) is { } unpublished)
        {
            context?.ReportDiagnostic(Diagnostic.Create(Descriptors.Unpublished, location, type.ToDisplayString(), unpublished.Identity.Name));
            return null;
        }
        if (type.DeclaredAccessibility != Accessibility.Public || type.ContainingType is not null)
        {
            Report("an operation is a public top-level type, so every host can catalog it. Fix: make it public and move it out of its containing type");
            return null;
        }

        var name = attribute.ConstructorArguments.ElementAtOrDefault(0).Value as string ?? "";
        var access = attribute.ConstructorArguments.ElementAtOrDefault(1).Value as string ?? "";
        if (!OperationName.IsMatch(name))
        {
            Report($"name '{name}' isn't lowercase snake_case segments joined by dots. Fix: name it <area>.<verb> or <area>.<noun>.<verb>, like notes.create or billing.invoice_lines.list");
            return null;
        }
        if (string.IsNullOrWhiteSpace(access))
        {
            Report("access is empty. Fix: name what the caller needs in the app's own vocabulary (member, admin, platform-admin); the app's IAccessPolicy decides it");
            return null;
        }

        var named = attribute.NamedArguments.Where(a => a.Value.Kind != TypedConstantKind.Array).ToDictionary(a => a.Key, a => a.Value.Value);
        var effects = named.TryGetValue("Effects", out var e) && e is int ei ? ei : 1;
        var idempotency = named.TryGetValue("Idempotency", out var i) && i is int ii ? ii : 0;
        var summary = named.TryGetValue("Summary", out var s) && s is string ss ? ss : "";
        var platform = named.TryGetValue("Platform", out var pl) && pl is true;
        var @internal = named.TryGetValue("Internal", out var it) && it is true;
        var callerScoped = named.TryGetValue("CallerScoped", out var cs) && cs is true;
        var unscoped = named.TryGetValue("Unscoped", out var un) && un is true;
        var metadata = type.GetAttributes()
            .Where(a => a.AttributeClass?.GetAttributes().Any(m => m.AttributeClass?.ToDisplayString() == Known.MetadataAttribute) == true)
            .Select(Construct)
            .ToList();
        var errors = attribute.NamedArguments.FirstOrDefault(a => a.Key == "Errors").Value is { Kind: TypedConstantKind.Array } declared
            ? declared.Values.Select(v => v.Value as string ?? "").ToList()
            : [];
        if (errors.FirstOrDefault(c => !OperationName.IsMatch(c)) is { } badCode)
        {
            Report($"error code '{badCode}' isn't lowercase snake_case segments joined by dots. Fix: name it <area>.<reason>, like notes.too_long");
            return null;
        }
        if (streams && errors.Count > 0)
        {
            Report("a subscription declares no error codes of its handler's: it's refused as it opens, or ended on a recheck, by the access policy's and admissions' own codes, and by Levee's when it fails. Fix: remove Errors");
            return null;
        }
        if (streams && (effects != 1 || idempotency != 0))
        {
            Report("a subscription only reads, and holds nothing to repeat. Fix: leave Effects and Idempotency unset; a write is its own operation");
            return null;
        }
        if (streams && SecretIn(type, Walked(), "") is { } secret)
        {
            Report($"its input's {secret} is a [Secret], but a subscription's input travels in its URL, which proxies and access logs keep. Fix: pass a reference to the secret, or open the stream with an operation that takes it in its body");
            return null;
        }
        if ((effects & ~1) == 0 && SecretIn(contract.TypeArguments[0], Walked(), "") is { } shown)
        {
            context?.ReportDiagnostic(Diagnostic.Create(Descriptors.ReadSecret, location, name, streams ? "item" : "result", shown));
        }
        if (type.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "Levee.CachedAttribute") is { } cached
            && Uncacheable.Of(streams, (effects & ~1) != 0, platform, cached.NamedArguments.FirstOrDefault(a => a.Key == "Seconds").Value.Value as int? ?? 0,
                SecretIn(type, Walked(), "")) is { } uncacheable)
        {
            context?.ReportDiagnostic(Diagnostic.Create(Descriptors.Uncacheable, cached.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? location, name,
                uncacheable.Why, uncacheable.Fix));
        }
        // External (4) is held to Idempotent (1): no rollback undoes it, and everything that runs an operation runs it again.
        if ((effects & 4) != 0 && idempotency != 1)
        {
            context?.ReportDiagnostic(Diagnostic.Create(Descriptors.ExternalIdempotency, location, name, IdempotencyText(idempotency)));
        }
        else if ((effects & ~1) != 0 && idempotency == 0)
        {
            context?.ReportDiagnostic(Diagnostic.Create(Descriptors.WriteIdempotency, location, name, EffectsText(effects)));
        }
        if (type.AllInterfaces.Any(i => Known.Is(i, "IVersionedOperation", 0)))
        {
            if ((effects & 2) == 0)
            {
                context?.ReportDiagnostic(Diagnostic.Create(Descriptors.VersionedWrites, location, name));
            }
            if (!type.AllInterfaces.Any(i => Known.Is(i, "IVersionedOperation", 1)))
            {
                context?.ReportDiagnostic(Diagnostic.Create(Descriptors.VersionedNamesRoot, location, name));
            }
        }
        var scoped = type.AllInterfaces.Any(i => Known.Is(i, "IScopedOperation", 0));
        var scopes = (scoped ? 1 : 0) + (platform ? 1 : 0) + (callerScoped ? 1 : 0) + (unscoped ? 1 : 0);
        if (scopes != 1)
        {
            context?.ReportDiagnostic(Diagnostic.Create(Descriptors.ScopeUndeclared, location, name,
                scopes == 0 ? "doesn't say whose rows it may see" : "declares more than one scope"));
        }

        return new OperationModel(type, contract.TypeArguments[0], name, access, summary, effects, idempotency, platform, @internal, streams, metadata,
            errors, callerScoped, unscoped, location);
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

    private static readonly HashSet<string> UntypedNames =
    [
        "System.Text.Json.JsonElement", "System.Text.Json.JsonDocument", "System.Text.Json.Nodes.JsonNode", "System.Text.Json.Nodes.JsonObject",
        "System.Text.Json.Nodes.JsonArray", "System.Text.Json.Nodes.JsonValue", "System.Array",
        "System.Collections.Specialized.OrderedDictionary", "System.Collections.Specialized.HybridDictionary",
        "System.Collections.Specialized.ListDictionary",
    ];

    // Non-generic collections (ArrayList, Hashtable, IEnumerable) and the dynamic types (ExpandoObject) hold objects.
    private static bool IsUntypedNamespace(ITypeSymbol type) =>
        type.ContainingNamespace?.ToDisplayString() is "System.Collections" or "System.Dynamic";

    /// <summary>
    /// A type's full metadata name, as <see cref="ContractLanguage"/> names the framework's (System.Int32,
    /// System.Collections.Generic.List`1, a nested one's holder in it), or null for a type of the app's: declared in source, or
    /// by a roled assembly. The runtime check reads the same from <c>Type.FullName</c>, so the two can't name a type apart.
    /// </summary>
    internal static string? MetadataName(INamedTypeSymbol type) =>
        !type.DeclaringSyntaxReferences.IsEmpty || Roles.Of(type.ContainingAssembly) != Role.None ? null : FullName(type);

    private static string FullName(INamedTypeSymbol type) =>
        type.ContainingType is { } holder ? $"{FullName(holder)}+{type.MetadataName}"
            : type.ContainingNamespace is { IsGlobalNamespace: false } ns ? $"{ns.ToDisplayString()}.{type.MetadataName}" : type.MetadataName;

    private const string Language = "Fix: a contract is values (strings, numbers, bool, Guid, dates and times, enums, value objects), lists and "
        + "dictionaries of them, and plain positional records, record X(A a, B b), whose members are their parameters; a choice of shapes is "
        + "an abstract record with no members whose [JsonDerivedType(typeof(X), \"x\")] subtypes are plain positional records";

    /// <summary>
    /// The path to the first type in a contract outside the contract language, with what's wrong, or null. The language is small
    /// enough that a type's schema is its parameter list: values, lists and dictionaries of them, plain positional records, and
    /// a choice of them. Whatever else C# can say about a type (a constructor, an initializer, a base, a JSON attribute) is
    /// outside it, so there's nothing for the schema and the wire to disagree about.
    /// </summary>
    // stored: judged for a job to keep, where a record a Contracts project's operations carry is that project's (LEVEE104
    // judged it there), not this one's to own. own: the assembly whose records are the contract's own; this compilation's, unless
    // another's walk is being retraced.
    internal static (string Path, string Problem)? Shapeless(ITypeSymbol type, HashSet<ITypeSymbol> seen, string path, bool input, Compilation compilation,
        bool stored = false, IAssemblySymbol? own = null)
    {
        var mine = own ?? compilation.Assembly;
        var here = path.Length == 0 ? type.ToDisplayString() : path;
        if (!seen.Add(type))
        {
            return null;
        }
        if (type is IArrayTypeSymbol array)
        {
            return array.Rank == 1 ? Shapeless(array.ElementType, seen, path, input, compilation, stored, own) : (here, $"is a many-dimensional array. Fix: an array of arrays");
        }
        if (type is not INamedTypeSymbol named)
        {
            return (here, $"is {type.ToDisplayString()}, which isn't in the contract language. {Language}");
        }
        if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return Shapeless(named.TypeArguments[0], seen, path, input, compilation, stored, own);
        }
        var name = MetadataName(named);
        if (named.TypeKind == TypeKind.Enum)
        {
            var values = named.GetMembers().OfType<IFieldSymbol>().Where(f => f.HasConstantValue).ToList();
            var json = named.GetAttributes().Concat(values.SelectMany(f => f.GetAttributes())).FirstOrDefault(a => JsonAttribute(a));
            return ContractLanguage.EnumProblem(named.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.FlagsAttribute"),
                    json?.AttributeClass!.Name, [.. values.Select(f => (f.Name, f.ConstantValue, ContractShape.EnumName(f)))]) is { } problem
                ? (here, problem)
                : null;
        }
        if (name is not null && (ContractLanguage.Scalars.Contains(name)
            || named.ContainingType is null && named.ContainingAssembly.Name == "Levee" && ContractLanguage.LeveeRecords.Contains(name)))
        {
            return null;
        }
        if (MetadataName(named.OriginalDefinition) is { } collection && ContractLanguage.Collections.Contains(collection))
        {
            if (named.TypeArguments.Length == 2 && named.TypeArguments[0] is var key && key.TypeKind != TypeKind.Enum
                && !(key is INamedTypeSymbol keyType && MetadataName(keyType) is { } keyName && ContractLanguage.Key(keyName)))
            {
                return (here, $"is a dictionary keyed by {key.ToDisplayString()}. Fix: key it by a string, number, Guid, date or enum");
            }
            return named.TypeArguments.Select(t => Shapeless(t, seen, path, input, compilation, stored, own)).FirstOrDefault(p => p is not null);
        }
        // A value object: one scalar, written by its own converter, on its type.
        var declared = named.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "Levee.ValueObjectAttribute");
        var converted = named.GetAttributes().Any(a => JsonAttribute(a, "JsonConverterAttribute"));
        if (declared is not null || converted)
        {
            return declared is null
                ? (here, "is written by a converter of its own, which no schema can read. Fix: say what it writes on the type, [ValueObject(typeof(string))] (with Format or Pattern if it has one)")
                : !converted
                    ? (here, "is a [ValueObject] with no converter of its own. Fix: put the converter that writes it as that scalar on the type, [JsonConverter(typeof(<YourConverter>))] beside [ValueObject]")
                    : declared.ConstructorArguments.FirstOrDefault().Value is ITypeSymbol wire
                        && (wire is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : wire) is var scalar
                        ? scalar.TypeKind == TypeKind.Enum
                            ? (here, $"is a value object written as the enum {scalar.Name}, whose names the catalog doesn't show through it. Fix: make the member's "
                                + $"type {scalar.Name} itself, or write the value object as a string, [ValueObject(typeof(string))]")
                            : !(scalar is INamedTypeSymbol wired && MetadataName(wired) is { } wireName && ContractLanguage.ValueWires.Contains(wireName))
                                ? (here, $"is a value object written as {scalar.ToDisplayString()}, which isn't one JSON value. Fix: [ValueObject(typeof(string))], or a number, bool, Guid or date")
                                : null
                        : null;
        }
        if (named.ContainingNamespace?.ToDisplayString() is "System" || named.ContainingNamespace?.ToDisplayString().StartsWith("System.", StringComparison.Ordinal) == true
            || !named.IsRecord || named.TypeKind != TypeKind.Class)
        {
            return (here, $"is {named.ToDisplayString()}, which isn't in the contract language. {Language}");
        }
        if (stored && !SymbolEqualityComparer.Default.Equals(named.ContainingAssembly, mine) && Roles.Of(named.ContainingAssembly) == Role.Contracts)
        {
            return Judged(named.ContainingAssembly, compilation).Contains(named)
                ? null
                : (here, $"is {named.ContainingAssembly.Name}'s, and no operation there carries it, so LEVEE104 never judged it. Fix: declare what a job keeps "
                    + "as a plain positional record beside the process (record X(A a, B b)), or keep a contract's own record that an operation carries");
        }
        if (!SymbolEqualityComparer.Default.Equals(named.ContainingAssembly, mine))
        {
            return (here, $"is {named.ContainingAssembly.Name}'s, not this contract's own. Fix: declare the contract's own record beside the operation (mapping in the handler), or carry the value as a value object or an enum");
        }
        // A choice of shapes says only which subtypes it is; anything more, the subtype says.
        var subtypes = named.GetAttributes().Where(a => JsonAttribute(a, "JsonDerivedTypeAttribute")).ToList();
        if (named.GetAttributes().FirstOrDefault(a => JsonAttribute(a) && !(named.IsAbstract && JsonAttribute(a, "JsonDerivedTypeAttribute"))) is { } attribute)
        {
            return (here, $"carries [{attribute.AttributeClass!.Name.Replace("Attribute", "")}], which changes how the wire reads it apart from what its schema says. {Language}");
        }
        if (named.IsAbstract)
        {
            if (ContractLanguage.RetiredProblem(choice: true, ContractShape.Retired(named), []) is { } retiredChoice)
            {
                return (here, retiredChoice);
            }
            if (named.BaseType?.SpecialType != SpecialType.System_Object || Declares(named) || subtypes.Count == 0
                || named.GetMembers().OfType<IPropertySymbol>().Any(p => !p.IsStatic && Seen(p))
                || subtypes.Any(d => d.ConstructorArguments.Length < 2 || !SymbolEqualityComparer.Default.Equals((d.ConstructorArguments[0].Value as INamedTypeSymbol)?.BaseType, named)))
            {
                return (here, $"isn't a choice of shapes the wire reads: an abstract record with no members and no base, each subtype deriving from it and named by a discriminator. {Language}");
            }
            // A case is one subtype under one discriminator, each way: "1" and 1 are two discriminators on the wire, and two
            // subtypes under one leave a reader no way to tell them apart; one subtype under two the wire refuses to configure.
            if (subtypes.GroupBy(d => (d.ConstructorArguments[1].Type?.SpecialType, d.ConstructorArguments[1].Value)).FirstOrDefault(g => g.Count() > 1) is { } shared)
            {
                return (here, $"names {string.Join(" and ", shared.Select(d => ((ITypeSymbol)d.ConstructorArguments[0].Value!).Name))} by one discriminator, "
                    + $"{shared.First().ConstructorArguments[1].ToCSharpString()}, so a reader can't tell which it was sent. Fix: give each [JsonDerivedType] a discriminator of its own");
            }
            if (subtypes.GroupBy(d => (ISymbol)d.ConstructorArguments[0].Value!, SymbolEqualityComparer.Default).FirstOrDefault(g => g.Count() > 1) is { } twice)
            {
                return (here, $"names {twice.Key.Name} by {string.Join(" and ", twice.Select(d => d.ConstructorArguments[1].ToCSharpString()))}, and the wire can't "
                    + "write one case under two names. Fix: name each subtype by one [JsonDerivedType]");
            }
            if (subtypes.Select(d => (INamedTypeSymbol)d.ConstructorArguments[0].Value!).Select(t => ContractLanguage.CaseProblem(t.Name, ShapeOf(t))).FirstOrDefault(p => p is not null) is { } uncased)
            {
                return (here, uncased);
            }
            return subtypes.Select(d => (ITypeSymbol)d.ConstructorArguments[0].Value!).Select(t => Shapeless(t, seen, path, input, compilation, stored, own)).FirstOrDefault(p => p is not null);
        }
        if (named.BaseType is { SpecialType: not SpecialType.System_Object } baseType
            && !(baseType.IsAbstract && baseType.GetAttributes().Any(a => JsonAttribute(a, "JsonDerivedTypeAttribute") && SymbolEqualityComparer.Default.Equals(a.ConstructorArguments.FirstOrDefault().Value as ITypeSymbol, named))))
        {
            return (here, $"derives from {baseType.Name}: a record's only base is the choice of shapes that names it. {Language}");
        }
        if (Declares(named))
        {
            return (here, $"declares a member or constructor besides its parameters, which decides on its own what the wire reads or writes. {Language}");
        }
        var positional = ContractShape.Positional(named).ToList();
        if (positional.GroupBy(p => ContractShape.WireName(named, p), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } collide)
        {
            return (here, $"writes {string.Join(" and ", collide.Select(p => p.Name))} under one name, {collide.Key}, which the wire reads whatever its case, so "
                + "it can't tell them apart. Fix: give each member a wire name of its own ([property: JsonPropertyName(\"<your-wire-name>\")])");
        }
        if (ContractLanguage.RetiredProblem(choice: false, ContractShape.Retired(named), [.. positional.Select(p => (p.Name, ContractShape.WireName(named, p)))]) is { } retired)
        {
            return (here, retired);
        }
        foreach (var parameter in positional)
        {
            if (Unwritable(parameter) is { } problem)
            {
                return (path.Length == 0 ? parameter.Name : $"{path}.{parameter.Name}", problem);
            }
        }
        foreach (var member in named.GetMembers().OfType<IPropertySymbol>().Where(p => !p.IsStatic && p.DeclaredAccessibility == Accessibility.Public))
        {
            var at = path.Length == 0 ? member.Name : $"{path}.{member.Name}";
            if (member.GetAttributes().FirstOrDefault(a => JsonAttribute(a) && !ContractLanguage.MemberAttributes.Contains(a.AttributeClass!.Name)) is { } onMember)
            {
                return (at, $"carries [{onMember.AttributeClass!.Name.Replace("Attribute", "")}], which changes how the wire reads it apart from what its schema says. {Language}");
            }
            if (Shapeless(member.Type, seen, at, input, compilation, stored, own) is { } found)
            {
                return found;
            }
        }
        return null;
    }

    /// <summary>What a type of the app's is to the catalog, as <see cref="ContractShape"/> describes it.</summary>
    private static ContractLanguage.Shape ShapeOf(INamedTypeSymbol type) =>
        type.TypeKind == TypeKind.Enum ? ContractLanguage.Shape.Enum
        : type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "Levee.ValueObjectAttribute" || JsonAttribute(a, "JsonConverterAttribute")) ? ContractLanguage.Shape.Value
        : type.IsAbstract ? ContractLanguage.Shape.Choice
        : ContractLanguage.Shape.Record;

    /// <summary>
    /// Why a member's default isn't a value the wire writes and reads back as itself, so the published catalog can't show what
    /// a caller who leaves it out is sent as, or null: a struct's zero (only its converter knows its JSON), null where the member
    /// takes none (read in, it can't be written back out), an enum value with no name, a number JSON has none for, text JSON
    /// can't carry.
    /// </summary>
    private static string? Unwritable(IParameterSymbol member)
    {
        if (!member.HasExplicitDefaultValue)
        {
            return null;
        }
        var nullable = member.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
        var type = nullable ? ((INamedTypeSymbol)member.Type).TypeArguments[0] : member.Type;
        return member.ExplicitDefaultValue switch
        {
            null when member.Type.IsValueType && !nullable =>
                $"defaults to {type.ToDisplayString()}'s zero (= default), which its converter writes as it likes, so no schema can show what a caller that leaves it out "
                + "is read as. Fix: no default, or make it nullable and default to null",
            null when !ContractShape.TakesNull(member) =>
                "defaults to null, which the member doesn't take: a caller that leaves it out is read with a null the wire refuses to write back. "
                + "Fix: make it nullable, or default to a value",
            string text when Unpaired(text) => "defaults to text with half a surrogate pair, which JSON can't carry. Fix: a default of whole characters, or none",
            char single when char.IsSurrogate(single) => "defaults to half a surrogate pair, which JSON can't carry. Fix: a default of a whole character, or none",
            double number when double.IsNaN(number) || double.IsInfinity(number) => NotFinite(number.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            float number when float.IsNaN(number) || float.IsInfinity(number) => NotFinite(number.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            { } value when type.TypeKind == TypeKind.Enum && !type.GetMembers().OfType<IFieldSymbol>().Any(f => f.HasConstantValue && Equals(f.ConstantValue, value)) =>
                $"defaults to {value}, which names no member of {type.Name}, and the wire writes an enum by its name. Fix: default to one of its members, or have no default",
            _ => null,
        };

        static string NotFinite(string number) =>
            $"defaults to {number}, which the wire can't write: it writes numbers as JSON numbers, and JSON has none for it. Fix: a finite default, or none";

        static bool Unpaired(string text)
        {
            for (var i = 0; i < text.Length; i++)
            {
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    i++;
                }
                else if (char.IsSurrogate(text[i]))
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>A System.Text.Json attribute (of the given name), or one a library derives from one.</summary>
    private static bool JsonAttribute(AttributeData attribute, string? name = null)
    {
        for (var t = attribute.AttributeClass; t is not null; t = t.BaseType)
        {
            if (t.ContainingNamespace?.ToDisplayString() == "System.Text.Json.Serialization" && (name is null || t.Name == name))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Whether a record declares anything the wire would see besides its positional parameters: a public property or field (or
    /// one [JsonInclude] adds), or a constructor of its own. A private member, or an interface's implemented explicitly, it doesn't.
    /// </summary>
    private static bool Declares(INamedTypeSymbol record) =>
        record.GetMembers().Any(m => !m.IsStatic && m.DeclaringSyntaxReferences.Any(r => r.GetSyntax() switch
        {
            Microsoft.CodeAnalysis.CSharp.Syntax.PropertyDeclarationSyntax property => property.ExplicitInterfaceSpecifier is null && Seen(m),
            Microsoft.CodeAnalysis.CSharp.Syntax.VariableDeclaratorSyntax => m is IFieldSymbol && Seen(m),
            Microsoft.CodeAnalysis.CSharp.Syntax.ConstructorDeclarationSyntax => true,
            _ => false,
        }));

    private static bool Seen(ISymbol member) =>
        member.DeclaredAccessibility == Accessibility.Public || member.GetAttributes().Any(a => JsonAttribute(a, "JsonIncludeAttribute"));

    /// <summary>The path to the first member of an input, at any depth, typed as anything at all (object, raw JSON, dynamic), or null.</summary>
    private static string? Untyped(ITypeSymbol type, HashSet<ITypeSymbol> seen, string path)
    {
        if (type.SpecialType == SpecialType.System_Object || type.TypeKind == TypeKind.Dynamic || UntypedNames.Contains(type.OriginalDefinition.ToDisplayString())
            || IsUntypedNamespace(type))
        {
            return path.Length == 0 ? type.ToDisplayString() : path;
        }
        if (!seen.Add(type))
        {
            return null;
        }
        if (type is IArrayTypeSymbol array)
        {
            return Untyped(array.ElementType, seen, path);
        }
        if (type is not INamedTypeSymbol named)
        {
            return null;
        }
        foreach (var argument in named.TypeArguments)
        {
            if (Untyped(argument, seen, path) is { } inArgument)
            {
                return inArgument;
            }
        }
        // The BCL's own types (string, DateTimeOffset, collections) are typed; the app's are walked.
        if (named.ContainingNamespace?.ToDisplayString() is { } ns && (ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal)))
        {
            return null;
        }
        // An interface's members include those it inherits.
        var declared = named.TypeKind == TypeKind.Interface ? named.AllInterfaces.Prepend(named).SelectMany(i => i.GetMembers()) : named.GetMembers();
        foreach (var member in declared)
        {
            var at = path.Length == 0 ? member.Name : $"{path}.{member.Name}";
            if (Wired(member) is { } memberType && Untyped(memberType, seen, at) is { } found)
            {
                return found;
            }
        }
        foreach (var derived in named.GetAttributes().Where(a => a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonDerivedTypeAttribute"))
        {
            if (derived.ConstructorArguments.FirstOrDefault().Value is ITypeSymbol subtype && Untyped(subtype, seen, path) is { } inDerived)
            {
                return inDerived;
            }
        }
        if (named.BaseType is { SpecialType: not SpecialType.System_Object } baseType && Untyped(baseType, seen, path) is { } inBase)
        {
            return inBase;
        }
        // A collection of the app's own carries its items by the interface it implements (IEnumerable<object>), or none at all.
        if (named.AllInterfaces.Any(i => i.ToDisplayString() == "System.Collections.IEnumerable")
            && !named.AllInterfaces.Any(i => i.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.IEnumerable<T>"))
        {
            return path.Length == 0 ? type.ToDisplayString() : path;
        }
        foreach (var contract in named.AllInterfaces.Where(i => i.ContainingNamespace?.ToDisplayString() != "Levee"))
        {
            foreach (var argument in contract.TypeArguments)
            {
                if (Untyped(argument, seen, path) is { } inContract)
                {
                    return inContract;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// The member's type if System.Text.Json carries it, as its default member selection does: a public property, or a field
    /// or non-public property [JsonInclude] adds, unless [JsonIgnore] always drops it. Null for anything else.
    /// </summary>
    private static ITypeSymbol? Wired(ISymbol member)
    {
        if (member.IsStatic || member.IsImplicitlyDeclared)
        {
            return null;
        }
        var attributes = member.GetAttributes();
        // A condition other than Always (WhenWritingNull, WhenWritingDefault) still carries the member some of the time.
        if (attributes.Any(a => a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonIgnoreAttribute"
            && a.NamedArguments.All(n => n.Key != "Condition" || n.Value.Value is 1)))
        {
            return null;
        }
        var included = attributes.Any(a => a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonIncludeAttribute");
        return member switch
        {
            IPropertySymbol { IsIndexer: false } p when p.DeclaredAccessibility == Accessibility.Public || included => p.Type,
            IFieldSymbol f when included => f.Type,
            _ => null,
        };
    }

    private static IEnumerable<INamedTypeSymbol> Bases(INamedTypeSymbol type)
    {
        for (var t = type.BaseType; t is not null; t = t.BaseType)
        {
            yield return t;
        }
    }

    private static bool IsSecret(AttributeData attribute) => attribute.AttributeClass?.ToDisplayString() == "Levee.SecretAttribute";

    /// <summary>The path to the first [Secret] member of a contract type, at any depth and in any declared subtype, or null.</summary>
    /// <param name="whole">Inside a value its own converter writes: the wire's redaction can't see which members it writes, so
    /// every one it holds counts, by the rule <c>LeveeJson.FindSecret</c> counts them by (<c>SecretHolding</c>).</param>
    private static string? SecretIn(ITypeSymbol type, HashSet<ITypeSymbol> walk, string path, bool whole = false)
    {
        if (!walk.Add(type) || type is not INamedTypeSymbol named)
        {
            return type is IArrayTypeSymbol array ? SecretIn(array.ElementType, walk, path, whole) : null;
        }
        whole |= named.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "Levee.ValueObjectAttribute" || JsonAttribute(a, "JsonConverterAttribute"));
        // The BCL's own types hold no [Secret]; their type arguments may. A record of the app's carries a type argument only
        // through a member typed by it, which its members, substituted, already show.
        foreach (var argument in Bcl(named) || whole ? named.TypeArguments : [])
        {
            if (SecretIn(argument, walk, path, whole) is { } inArgument)
            {
                return inArgument;
            }
        }
        // A declared polymorphic base may arrive as any of its derived types, each on the wire as itself.
        foreach (var derived in whole ? [] : named.GetAttributes().Where(a => a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonDerivedTypeAttribute"))
        {
            if (derived.ConstructorArguments.FirstOrDefault().Value is ITypeSymbol subtype && SecretIn(subtype, walk, path) is { } inDerived)
            {
                return inDerived;
            }
        }
        // A collection of the app's own (a named List<Leaf>) carries its items by what it derives from and implements.
        // Only a collection's items travel: an operation's or a subscription's own result types (IOperation<T>) don't.
        foreach (var carried in whole ? [] : Bases(named).Concat(named.AllInterfaces).Where(t => t.ContainingNamespace?.ToDisplayString() is { } ns
            && (ns == "System.Collections.Generic" || ns.StartsWith("System.Collections.", StringComparison.Ordinal))).SelectMany(t => t.TypeArguments))
        {
            if (SecretIn(carried, walk, path) is { } inItems)
            {
                return inItems;
            }
        }
        // An interface's members include those it inherits; a class's, its bases'.
        IEnumerable<INamedTypeSymbol> declaring = named.TypeKind == TypeKind.Interface ? named.AllInterfaces.Prepend(named) : Bases(named).Prepend(named);
        foreach (var t in declaring.Where(t => !Bcl(t)))
        {
            if (Unseen(t, walk, path, whole) is { } unseen)
            {
                return unseen;
            }
            foreach (var member in t.GetMembers())
            {
                if ((whole ? Held(member) : Wired(member)) is not { } memberType)
                {
                    continue;
                }
                var at = path.Length == 0 ? member.Name : $"{path}.{member.Name}";
                if (MarkedSecret(named, member))
                {
                    return at;
                }
                if (SecretIn(memberType, walk, at, whole) is { } nested)
                {
                    return nested;
                }
            }
        }
        return null;
    }

    /// <summary>A member of <paramref name="type"/> marked [Secret] on itself, or on the interface member it implements.</summary>
    private static bool MarkedSecret(INamedTypeSymbol type, ISymbol member) =>
        member.GetAttributes().Any(IsSecret) || (member is IPropertySymbol property && type.AllInterfaces
            .SelectMany(i => i.GetMembers().OfType<IPropertySymbol>())
            .Any(i => i.GetAttributes().Any(IsSecret) && SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(i), property)));

    private static HashSet<ITypeSymbol> Walked() => new(SymbolEqualityComparer.Default);

    /// <summary>
    /// What a type compiled elsewhere holds where this compilation can't look (a reference assembly keeps only what another
    /// assembly may touch), as its own generator published it (<c>LeveeHeldSecret</c>): where a secret is, and the type
    /// arguments its unseen members carry, walked here. An assembly built before Levee published what it hides is refused on
    /// its own (<see cref="Unpublished(IEnumerable{ITypeSymbol})"/>), not answered here.
    /// </summary>
    private static string? Unseen(INamedTypeSymbol type, HashSet<ITypeSymbol> walk, string path, bool whole)
    {
        if (!type.DeclaringSyntaxReferences.IsEmpty)
        {
            return null;
        }
        var definition = type.OriginalDefinition;
        var held = type.ContainingAssembly?.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "Levee.LeveeHeldSecretAttribute"
            && a.ConstructorArguments.Length == 4 && a.ConstructorArguments[0].Value is INamedTypeSymbol published
            && SymbolEqualityComparer.Default.Equals(published.OriginalDefinition, definition));
        if (held is null)
        {
            return null;
        }
        if (held.ConstructorArguments[whole ? 2 : 1].Value is string at)
        {
            return path.Length == 0 ? at : $"{path}.{at}";
        }
        var arguments = InScope(type, t => t.TypeArguments).ToList();
        foreach (var ordinal in held.ConstructorArguments[3].Values.Select(v => v.Value).OfType<int>().Where(o => o < arguments.Count))
        {
            if (SecretIn(arguments[ordinal], walk, path, whole) is { } carried)
            {
                return carried;
            }
        }
        return null;
    }

    /// <summary>
    /// What a type has for each type parameter in its scope, its containing types' first (<c>Outer&lt;T&gt;.Slot</c>'s members may
    /// be typed by <c>T</c>): the order <c>LeveeHeldSecret</c> numbers them in, published and read back.
    /// </summary>
    private static IEnumerable<T> InScope<T>(INamedTypeSymbol type, Func<INamedTypeSymbol, IEnumerable<T>> own) =>
        (type.ContainingType is { } holder ? InScope(holder, own) : []).Concat(own(type));

    /// <summary>What a roled assembly's generator publishes on it (<c>LeveeRole</c>'s <c>Metadata</c>); -1 for one Levee didn't build.</summary>
    private static int Published(IAssemblySymbol assembly) =>
        assembly.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == Known.RoleAttribute) is { } role
            ? role.NamedArguments.FirstOrDefault(n => n.Key == "Metadata").Value.Value as int? ?? 0
            : -1;

    /// <summary>
    /// The first roled assembly the types reach that was built before its generator published what it hides, or null: what
    /// such an assembly hides no compilation against it can see, so whether a key keeps an answer reaching it can't be said.
    /// A pass of its own over everything the types reach (type arguments, subtypes, bases, items, members), apart from
    /// <see cref="SecretIn"/>, which stops at the first secret it finds.
    /// </summary>
    private static IAssemblySymbol? Unpublished(IEnumerable<ITypeSymbol> types)
    {
        var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var pending = new Stack<ITypeSymbol>(types);
        while (pending.Count > 0)
        {
            var type = pending.Pop();
            if (!seen.Add(type))
            {
                continue;
            }
            if (type is IArrayTypeSymbol array)
            {
                pending.Push(array.ElementType);
                continue;
            }
            if (type is not INamedTypeSymbol named)
            {
                continue;
            }
            if (named.DeclaringSyntaxReferences.IsEmpty && named.ContainingAssembly is { } assembly && Published(assembly) is < HeldSecretsMetadata and >= 0)
            {
                return assembly;
            }
            foreach (var argument in InScope(named, t => t.TypeArguments))
            {
                pending.Push(argument);
            }
            foreach (var derived in named.GetAttributes().Where(a => JsonAttribute(a, "JsonDerivedTypeAttribute")))
            {
                if (derived.ConstructorArguments.FirstOrDefault().Value is ITypeSymbol subtype)
                {
                    pending.Push(subtype);
                }
            }
            foreach (var related in Bases(named).Concat(named.AllInterfaces))
            {
                pending.Push(related);
            }
            foreach (var member in Bcl(named) ? [] : named.GetMembers())
            {
                if ((Held(member) ?? Wired(member)) is { } memberType)
                {
                    pending.Push(memberType);
                }
            }
        }
        return null;
    }

    /// <summary>
    /// A type of this assembly whose members another assembly can't see (neither public nor protected: a reference assembly
    /// drops them) hold a secret, by the rule <see cref="SecretIn"/> counts members by, each way: as the wire writes the type,
    /// and as a converter writes it whole. Published for <see cref="Unseen"/> in the generator compiling against it, with the
    /// type parameters in its scope those members are typed by. Hidden members reaching an assembly that publishes nothing
    /// (<paramref name="unpublished"/>) leave it unsaid.
    /// </summary>
    private static string? HeldUnseen(INamedTypeSymbol type, out IAssemblySymbol? unpublished)
    {
        unpublished = null;
        if (type.IsImplicitlyDeclared || !NamedAtAssembly(type))
        {
            return null;
        }
        var unseen = type.GetMembers().Where(m => m.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal)).ToList();
        var typed = unseen.Select(m => Held(m) ?? Wired(m)).OfType<ITypeSymbol>().ToList();
        if (Unpublished(typed) is { } reached)
        {
            unpublished = reached;
            return null;
        }
        string? Found(Func<ISymbol, ITypeSymbol?> holds, bool whole)
        {
            foreach (var member in unseen)
            {
                if (holds(member) is not { } memberType)
                {
                    continue;
                }
                if (member.GetAttributes().Any(IsSecret))
                {
                    return member.Name;
                }
                if (SecretIn(memberType, Walked(), member.Name, whole) is { } nested)
                {
                    return nested;
                }
            }
            return null;
        }
        var wired = Found(Wired, whole: false);
        var written = Found(Held, whole: true);
        var carried = InScope(type, t => t.TypeParameters).Select((p, ordinal) => (p, ordinal)).Where(x => typed.Any(t => Mentions(t, x.p))).Select(x => x.ordinal).ToList();
        return wired is null && written is null && carried.Count == 0
            ? null
            : $"[assembly: global::Levee.LeveeHeldSecret(typeof({Unbound(type)}), {Optional(wired)}, {Optional(written)}{string.Concat(carried.Select(o => $", {o}"))})]";
    }

    private static string Optional(string? value) => value is null ? "null" : Literal(value);

    /// <summary>
    /// Whether an assembly attribute can name the type: no private or protected type holds it, and it isn't file-local, which
    /// no other file names (nor another assembly reaches, so it has nothing to publish).
    /// </summary>
    private static bool NamedAtAssembly(INamedTypeSymbol type)
    {
        for (var t = type; t is not null; t = t.ContainingType)
        {
            if (t.IsFileLocal || t.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>The type as <c>typeof</c> names it with its type parameters left open (<c>Outer&lt;&gt;.Row</c>).</summary>
    private static string Unbound(INamedTypeSymbol type)
    {
        var escaped = SyntaxFacts.GetKeywordKind(type.Name) == SyntaxKind.None ? type.Name : "@" + type.Name;
        var name = type.TypeParameters.Length == 0 ? escaped : $"{escaped}<{new string(',', type.TypeParameters.Length - 1)}>";
        return type.ContainingType is { } holder ? $"{Unbound(holder)}.{name}"
            : type.ContainingNamespace is { IsGlobalNamespace: false } ns ? $"{ns.ToDisplayString(Global)}.{name}" : $"global::{name}";
    }

    private static bool Mentions(ITypeSymbol type, ITypeParameterSymbol parameter) => type switch
    {
        ITypeParameterSymbol p => SymbolEqualityComparer.Default.Equals(p, parameter),
        IArrayTypeSymbol array => Mentions(array.ElementType, parameter),
        INamedTypeSymbol named => named.TypeArguments.Any(a => Mentions(a, parameter)),
        _ => false,
    };

    private static bool Bcl(INamedTypeSymbol type) => type.ContainingNamespace is { IsGlobalNamespace: false } ns && !SecretHolding.Walks(ns.ToDisplayString());

    /// <summary>The member's type if a value written whole holds it where anything may read it, by the rule the dispatcher keeps answers by (SecretHolding).</summary>
    private static ITypeSymbol? Held(ISymbol member)
    {
        var included = member.GetAttributes().Any(a => JsonAttribute(a, "JsonIncludeAttribute"));
        return member switch
        {
            IPropertySymbol p when SecretHolding.Holds(property: true, instance: !p.IsStatic, declaredByCompiler: p.IsImplicitlyDeclared, indexer: p.IsIndexer,
                publicRead: p.GetMethod is { DeclaredAccessibility: Accessibility.Public }, included) => p.Type,
            IFieldSymbol f when SecretHolding.Holds(property: false, instance: !f.IsStatic, declaredByCompiler: f.IsImplicitlyDeclared, indexer: false,
                publicRead: f.DeclaredAccessibility == Accessibility.Public, included) => f.Type,
            _ => null,
        };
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

    private static IEnumerable<HandlerModel> Handled(INamedTypeSymbol type)
    {
        if (type.TypeKind != TypeKind.Class || type.IsAbstract || type.IsGenericType || type.DeclaredAccessibility == Accessibility.Private)
        {
            yield break;
        }
        foreach (var i in type.AllInterfaces.Where(i => Known.Is(i, "IOperationHandler", 2) || Known.Is(i, "ISubscriptionHandler", 2)))
        {
            if (i.TypeArguments[0] is INamedTypeSymbol operation)
            {
                yield return new HandlerModel(type, operation, i.TypeArguments[1], Known.Is(i, "ISubscriptionHandler", 2));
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

    /// <summary>
    /// What LEVEE104 judged as a Contracts project built: every type its walk of that project's operations reached, the
    /// walk itself retraced, so another project may take exactly those as judged and nothing the walk didn't reach.
    /// </summary>
    private static HashSet<ITypeSymbol> Judged(IAssemblySymbol contracts, Compilation compilation)
    {
        var judged = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var operation in AllTypes(contracts.GlobalNamespace).Where(t => t.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == Known.OperationAttribute)))
        {
            Shapeless(operation, judged, "", input: true, compilation, own: contracts);
            foreach (var contract in operation.AllInterfaces.Where(i => Known.Is(i, "IOperation", 1) || Known.Is(i, "ISubscription", 1)))
            {
                Shapeless(contract.TypeArguments[0], judged, "", input: false, compilation, own: contracts);
            }
        }
        return judged;
    }

    internal static IEnumerable<INamedTypeSymbol> AllTypes(INamespaceSymbol ns)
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
            foreach (var type in AllTypes(child))
            {
                yield return type;
            }
        }
    }

    private static IEnumerable<INamedTypeSymbol> Nested(INamedTypeSymbol type) =>
        type.GetTypeMembers().SelectMany(t => new[] { t }.Concat(Nested(t)));

    private static string EffectsText(int effects) =>
        string.Join(" | ", new[] { (1, "Read"), (2, "Write"), (4, "External") }.Where(f => (effects & f.Item1) != 0).Select(f => f.Item2));

    private static string IdempotencyText(int idempotency) => idempotency switch
    {
        1 => "Idempotent",
        2 => "Conflicts",
        3 => "None",
        _ => "nothing (Safe)",
    };

    private static string Literal(string value) => SymbolDisplay.FormatLiteral(value, quote: true);

    /// <summary>A composition root's word on what it serves: its catalog's operations, none for a host that only calls.</summary>
    private static string Serves(IEnumerable<OperationModel> operations) =>
        $"[assembly: global::Levee.LeveeServes({string.Join(", ", operations.OrderBy(o => o.Name, StringComparer.Ordinal).Select(o => $"typeof({o.Type.ToDisplayString(Global)})"))})]";

    private static string Identifier(string name) => new(name.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());

    /// <summary>
    /// Where a root's internal composition is declared: Levee.Generated, or, in an assembly that grants its internals to
    /// another (a Tool or Host whose tests reach its own code), a namespace of its own that only it imports. In Levee.Generated
    /// the friend would see it beside its own composition (CS0436) or the Composition project's (CS0433).
    /// </summary>
    /// <returns>The global using that brings it into this assembly's code alone, or nothing.</returns>
    private static string OwnNamespace(Compilation compilation, Role role, out string name)
    {
        const string Shared = "Levee.Generated";
        var friends = role != Role.Composition && compilation.Assembly.GetAttributes()
            .Any(a => a.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.InternalsVisibleToAttribute");
        name = friends ? $"{Shared}.Own_{Identifier(compilation.AssemblyName ?? "App")}" : Shared;
        return friends ? $"global using global::{name};\n" : "";
    }

    /// <summary>A port's name as its setting's key says it: IHomePrices is chosen by Providers:HomePrices.</summary>
    private static string Short(INamedTypeSymbol port) =>
        port.Name.Length > 1 && port.Name[0] == 'I' && char.IsUpper(port.Name[1]) ? port.Name.Substring(1) : port.Name;

    /// <summary>LEVEE101, naming the handler the operation needs as it's declared, so the fix is the class to write.</summary>
    private static Diagnostic Missing(OperationModel op)
    {
        var result = op.Result.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        var handler = op.Streams ? $"ISubscriptionHandler<{op.Type.Name}, {result}>" : $"IOperationHandler<{op.Type.Name}, {result}>";
        return Diagnostic.Create(Descriptors.MissingHandler, op.Location, op.Name, op.Type.ToDisplayString(), op.Type.Name, handler);
    }

    private sealed record OperationModel(INamedTypeSymbol Type, ITypeSymbol Result, string Name, string Access, string Summary, int Effects,
        int Idempotency, bool Platform, bool Internal, bool Streams, List<string> Metadata, List<string> Errors, bool CallerScoped, bool Unscoped,
        Location Location);

    /// <summary>An attribute as the expression that makes it again: its constructor arguments, then its named ones.</summary>
    private static string Construct(AttributeData attribute)
    {
        var arguments = string.Join(", ", attribute.ConstructorArguments.Select(Value));
        var named = attribute.NamedArguments.Select(a => $"{a.Key} = {Value(a.Value)}").ToList();
        return $"new {attribute.AttributeClass!.ToDisplayString(Global)}({arguments})" + (named.Count == 0 ? "" : $" {{ {string.Join(", ", named)} }}");
    }

    private static string Value(TypedConstant constant) => constant switch
    {
        { IsNull: true } => "null",
        { Kind: TypedConstantKind.Enum } => $"({constant.Type!.ToDisplayString(Global)}){Convert.ToInt64(constant.Value, System.Globalization.CultureInfo.InvariantCulture)}",
        { Kind: TypedConstantKind.Type } => $"typeof({((ITypeSymbol)constant.Value!).ToDisplayString(Global)})",
        { Kind: TypedConstantKind.Array } => $"new {((IArrayTypeSymbol)constant.Type!).ElementType.ToDisplayString(Global)}[] {{ {string.Join(", ", constant.Values.Select(Value))} }}",
        _ => constant.ToCSharpString(),
    };

    private sealed record HandlerModel(INamedTypeSymbol Handler, INamedTypeSymbol Operation, ITypeSymbol Result, bool Streams);

    private sealed record AdapterModel(INamedTypeSymbol Adapter, INamedTypeSymbol Port, string? Name, int Lifetime);
}
