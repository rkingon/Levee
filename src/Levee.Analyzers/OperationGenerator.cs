using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Levee.Analyzers;

/// <summary>
/// In every roled project: the assembly's role attribute, and its handlers' registration. In a Host or test project, the
/// composition root: the catalog of every operation it can see, and <c>AddLeveeOperations</c> registering the pipeline
/// and every handler. Missing, duplicate and malformed operations fail the build here.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed partial class OperationGenerator : IIncrementalGenerator
{
    private static readonly SymbolDisplayFormat Global = SymbolDisplayFormat.FullyQualifiedFormat;

    /// <summary>What this generator publishes on an assembly beyond its role (<c>LeveeRole</c>'s <c>Metadata</c>): 1, <c>LeveeHeldSecret</c>.</summary>
    private const int HeldSecretsMetadata = 1;

    /// <summary>2, <c>LeveeMaps</c> too: an assembly built before says nothing of the statuses its vendor actions read, which isn't none.</summary>
    private const int MapsMetadata = 2;

    /// <summary>For type arguments: keeps a result's <c>?</c>, which <c>typeof</c> can't take but a generic argument must.</summary>
    private static readonly SymbolDisplayFormat Argument =
        SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);
    private static readonly Regex OperationName = new("^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)*$", RegexOptions.CultureInvariant);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var role = context.AnalyzerConfigOptionsProvider.Select((o, _) => (Role: Roles.Parse(Roles.Declared(o.GlobalOptions)),
            Secondary: o.GlobalOptions.TryGetValue(SecondaryTestsProperty, out var secondary) && string.Equals(secondary.Trim(), "true", StringComparison.OrdinalIgnoreCase)));
        context.RegisterSourceOutput(context.CompilationProvider.Combine(role), (spc, pair) => Generate(spc, pair.Left, pair.Right.Role, pair.Right.Secondary));
    }

    private static void Generate(SourceProductionContext context, Compilation compilation, Role role, bool secondary)
    {
        if (role == Role.None || !Roles.UsesLevee(compilation))
        {
            return;
        }

        var own = AllTypes(compilation.Assembly.GlobalNamespace).ToList();
        var operations = own.Select(t => Operation(t, context, compilation)).Where(o => o is not null).Select(o => o!).ToList();
        var handlers = own.SelectMany(Handled).ToList();
        var processes = role == Role.Application || Roles.ComposesTests(role) ? own.SelectMany(Processed).ToList() : [];
        var helpers = role == Role.Application || Roles.ComposesTests(role)
            ? Helpers(handlers.Select(h => h.Handler).Concat(processes.Select(p => p.Process)), compilation.Assembly)
            : [];
        // A contract is Contracts'; the platform's own (internal) operations may sit with the application; a test declares its own.
        if (!(role is Role.Contracts or Role.Application || Roles.IsTest(role)))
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
            _ when Roles.IsTest(role) => own.Where(Known.IsNamedAdapter).SelectMany(t => Adapted(t, context)).ToList(),
            _ => [],
        };
        var setups = Setups(own, role, context);
        var meters = Meters(own, role);
        // What the pipeline asks of a module, composed with it as its handlers are: its grants beside the handlers they answer
        // for, its start checks beside what they check.
        var grants = role == Role.Application ? own.Where(t => Asked(t, "Levee.IAccessGrants")).ToList() : [];
        var checks = role is Role.Application or Role.Adapter ? own.Where(t => Asked(t, "Levee.IStartCheck")).ToList() : [];
        foreach (var unnamed in grants.Concat(checks).Where(t => Uncomposable(t) is not null).Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default).ToList())
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.UnnamedPart, unnamed.Locations.FirstOrDefault() ?? Location.None, unnamed.ToDisplayString(),
                Uncomposable(unnamed), unnamed.Name));
            grants.Remove(unnamed);
            checks.Remove(unnamed);
        }
        // The composition root is the Composition project when there is one, which every Host shares; else the Host (or a test) itself.
        var referencedRoles = compilation.SourceModule.ReferencedAssemblySymbols.Select(Roles.Of).ToList();
        var composed = referencedRoles.Contains(Role.Composition);
        // A process that sees no application (it only calls one, through an SDK) has nothing to compose.
        var application = referencedRoles.Contains(Role.Application) || handlers.Count > 0 || operations.Count > 0 || LeveeModules.Contribute(compilation);
        var settings = SettingsOf(own, role, composed, application, adapters, context);
        var credentials = CredentialsOf(own, context);
        var registration = "LeveeRegistration_" + Identifier(compilation.AssemblyName ?? "App");
        var standIns = StandIns(context, compilation, role, own);
        var registers = handlers.Count > 0 || adapters.Count > 0 || processes.Count > 0 || helpers.Count > 0 || setups.Count > 0 || settings.Count > 0
            || grants.Count > 0 || checks.Count > 0 || standIns.Count > 0 || meters.Count > 0;
        var refusals = Refusals(own, context);
        var words = OwnWords(context, compilation, operations);
        var events = ProductEvents(own, role, compilation, context);
        var shared = SharedRecords(own, role, compilation, context);
        Vocabulary.Check(context, compilation, operations.SelectMany(o => new ITypeSymbol[] { o.Type, o.Result }).Concat(events).Concat(shared));

        var source = new StringBuilder()
            .AppendLine("// <auto-generated/>")
            .AppendLine("#nullable enable")
            .AppendLine($"[assembly: global::Levee.LeveeRole({Literal(role.ToString())}, Metadata = {MapsMetadata})]");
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
        PublishCredentials(source, credentials);
        foreach (var (provider, action, status) in Roles.IsTest(role) ? [] : VendorMaps(compilation, own))
        {
            source.AppendLine($"[assembly: global::Levee.LeveeMaps({Literal(provider)}, {Literal(action)}, {status})]");
        }
        if (Roles.RunsTests(role))
        {
            Outcomes(context, compilation, held: role == Role.PipelineTest && !secondary, source);
        }
        foreach (var declared in events)
        {
            source.AppendLine($"[assembly: global::Levee.LeveeEvent(typeof({declared.ToDisplayString(Global)}), {Literal(ContractShape.OfEvent(declared))})]");
        }
        PublishProcesses(source, processes, own, compilation);
        PublishDeclarers(source, compilation, role);
        // What the generator registers whatever the settings say: an adapter a setting chooses needn't resolve where it isn't
        // chosen, and its port's stand-in names the package if it's chosen without it.
        var taken = Roles.IsTest(role) ? [] : LeveeModules.Taken(handlers.Select(h => h.Handler).Concat(processes.Select(p => p.Process)).Concat(helpers)
            .Concat(grants).Concat(checks).Concat(adapters.GroupBy(a => a.Adapter, SymbolEqualityComparer.Default).Where(g => g.Any(a => Chosen(a) is null)).Select(g => g.First().Adapter)));
        foreach (var (port, type) in taken)
        {
            source.AppendLine($"[assembly: global::Levee.LeveeTakes(typeof({port.ToDisplayString(Global)}), {Literal(type)})]");
        }
        // A process's discard, declared on its input as a job's is on its operation: what its run is.
        foreach (var input in processes.Select(p => p.Input).OfType<INamedTypeSymbol>().Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default)
            .Where(i => SymbolEqualityComparer.Default.Equals(i.ContainingAssembly, compilation.Assembly)))
        {
            Discarded(input, input.Name, effects: 2, kind: null, input.Locations.FirstOrDefault() ?? Location.None, context);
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
                .AppendLine("    " + Known.GeneratedCode)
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
                var contract = h.Resumes ? "IResumableSubscriptionHandler" : h.Streams ? "ISubscriptionHandler" : "IOperationHandler";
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
            // Once per type, however many roots run this: a grant registered twice is refused at start as two answering its words.
            foreach (var grant in grants)
            {
                source.AppendLine("            global::Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddEnumerable(services, "
                    + $"global::Microsoft.Extensions.DependencyInjection.ServiceDescriptor.Singleton<global::Levee.IAccessGrants, {grant.ToDisplayString(Global)}>());");
            }
            foreach (var check in checks)
            {
                source.AppendLine("            global::Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddEnumerable(services, "
                    + $"global::Microsoft.Extensions.DependencyInjection.ServiceDescriptor.Scoped<global::Levee.IStartCheck, {check.ToDisplayString(Global)}>());");
            }
            // Each provider's stand-ins, inert but where a Host runs as Development (ProviderDev).
            foreach (var line in standIns)
            {
                source.AppendLine(line);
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
            foreach (var (name, unit, recorded, declarer) in meters)
            {
                source.AppendLine($"            global::Levee.LeveeMeters.Declare(services, {Literal(name)}, {Literal(unit)}, {(recorded ? "true" : "false")}, {Literal(declarer)});");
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
        Modules(context, compilation, role, own, root: role == Role.Composition || (role is Role.Host or Role.Tool && !composed && application));
        PrintSettings(context, settings);
        PrintCredentials(context, credentials);

        if (role == Role.Composition || ((role is Role.Host or Role.Tool || Roles.ComposesTests(role)) && !composed && application))
        {
            Compose(context, compilation, role, operations, handlers, adapters, registers ? registration : null, refusals, words, taken);
            DuplicateProcesses(context, compilation, processes, ownOnly: false);
            DuplicateSections(context, compilation, settings);
            PortsOnSecrets(context, compilation, settings);
        }
        else if (role is Role.Host or Role.Tool && !composed)
        {
            // A host that only calls an application (through an SDK) serves nothing, whatever Contracts it references.
            context.AddSource("Levee.Serves.g.cs", "// <auto-generated/>\n" + Serves([]) + "\n");
        }
        else if (Roles.ComposesTests(role) && composed && (registers || words.Count > 0))
        {
            ComposeTestPart(context, compilation, role, operations, handlers, registers ? registration : null, words);
            DuplicateProcesses(context, compilation, processes, ownOnly: true);
        }
        SignIn(context, compilation, role, own);
        if (role == Role.Contracts && operations.Any(o => !o.Internal))
        {
            DuplicateNames(context, operations);
            CatalogContracts(context, compilation, operations, words);
        }
        CatalogWeb(context, compilation, role);
        HostActivation(context, compilation, role);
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
            if (!(role == Role.Contracts || Roles.IsTest(role)))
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
    private static void CatalogContracts(SourceProductionContext context, Compilation compilation, List<OperationModel> operations, List<WordLine> words)
    {
        // Its own lines alone: a referenced project's line, copied in as text, would leave this assembly's metadata no trace of its owner.
        var publics = new HashSet<string>(operations.Where(o => !o.Internal).Select(o => o.Access), StringComparer.Ordinal);
        var lines = words.Where(w => publics.Contains(w.Word)).OrderBy(w => w.Word, StringComparer.Ordinal).ToList();
        var ns = ContractsNamespace(compilation.AssemblyName ?? "App");
        var source = new StringBuilder()
            .AppendLine("// <auto-generated/>")
            .AppendLine("#nullable enable")
            .AppendLine($"namespace {ns}")
            .AppendLine("{")
            .AppendLine("    /// <summary>The contract this project declares, for clients: no handlers, nothing internal.</summary>")
            .AppendLine("    " + Known.GeneratedCode)
            .AppendLine("    public static class LeveeCatalog")
            .AppendLine("    {")
            .AppendLine("        /// <summary>Every operation this project declares that a client may call: internal ones aren't.</summary>")
            .AppendLine("        public static global::Levee.OperationCatalog Catalog { get; } = new global::Levee.OperationCatalog(new global::Levee.OperationDescriptor[]")
            .AppendLine("        {");
        foreach (var op in operations.Where(o => !o.Internal).OrderBy(o => o.Name, StringComparer.Ordinal))
        {
            source.AppendLine($"            {DescriptorOf(op)},");
        }
        source.AppendLine(lines.Count == 0 ? "        });" : $"        }}, words: {WordsArgument(lines)});").AppendLine("    }").AppendLine("}");
        context.AddSource("Levee.Contracts.g.cs", source.ToString());
    }

    /// <summary>Where a Contracts project's generated <c>LeveeCatalog</c> is: its assembly's name, made a namespace.</summary>
    private static string ContractsNamespace(string assembly) =>
        string.Join(".", assembly.Split('.').Select(p => Identifier(p)).Select(p => char.IsDigit(p[0]) ? "_" + p : p));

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
        var parentLevel = named.TryGetValue("Level", out var lv) && lv is int level && level == 1;
        var joins = named.TryGetValue("Joins", out var jn) && jn is int join ? join : 0;
        var everyHolder = named.TryGetValue("Holders", out var hd) && hd is 1;
        var consenting = hd is 2;
        var destructive = named.TryGetValue("Destructive", out var de) && de is true;
        var ends = named.TryGetValue("EndsPartition", out var ep) && ep is true;
        var module = type.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == Known.ModuleOperationAttribute)
            ?.ConstructorArguments.FirstOrDefault().Value as string;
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
                SecretIn(type, Walked(), ""), cached.NamedArguments.FirstOrDefault(a => a.Key == "AcrossScopes").Value.Value is true, unscoped,
                cached.NamedArguments.FirstOrDefault(a => a.Key == "Shared").Value.Value is true) is { } uncacheable)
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
        if ((effects & 2) == 0 && type.AllInterfaces.Any(i => Known.Is(i, "IReadVersionedOperation", 1)))
        {
            context?.ReportDiagnostic(Diagnostic.Create(Descriptors.ReadVersionedWrites, location, name));
        }
        var scoped = type.AllInterfaces.Any(i => Known.Is(i, "IScopedOperation", 0));
        Discarded(type, name, effects, DiscardFit.ScopeKind(platform, callerScoped, unscoped), location, context);
        var scopes = (scoped ? 1 : 0) + (platform ? 1 : 0) + (callerScoped ? 1 : 0) + (unscoped ? 1 : 0) + (parentLevel ? 1 : 0);
        if (scopes != 1)
        {
            context?.ReportDiagnostic(Diagnostic.Create(Descriptors.ScopeUndeclared, location, name,
                scopes == 0 ? "doesn't say whose rows it may see" : "declares more than one scope"));
        }
        var namesParent = type.AllInterfaces.Any(i => Known.Is(i, "IParentScopedOperation", 0));
        if (parentLevel && ParentLevel.Refusal(streams, (effects & ~1) != 0,
                type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "Levee.CachedAttribute"), namesParent, (effects & 4) != 0) is { } acts)
        {
            context?.ReportDiagnostic(Diagnostic.Create(Descriptors.ParentLevelActs, location, name, acts.Why, acts.Fix));
        }
        if (namesParent && !parentLevel)
        {
            context?.ReportDiagnostic(Diagnostic.Create(Descriptors.ParentNamedElsewhere, location, type.Name,
                scoped ? "in the partition its input names" : callerScoped ? "in its caller's scope" : unscoped ? "in no one's scope"
                : platform ? "across every scope" : "with no scope declared"));
        }

        // A HolderKey that's always null or empty names no holder, as the dispatcher reads it.
        var namesHolder = type.AllInterfaces.FirstOrDefault(i => Known.Is(i, "IHeldOperation", 0)) is { } held && !NamesNoHolder(type, held);
        // A person's consent for a holder names the holder it acts for, which its caller doesn't hold: a client's to call.
        if (!@internal && namesHolder && !consenting)
        {
            context?.ReportDiagnostic(Diagnostic.Create(Descriptors.HolderFromInput, location, name, type.Name));
        }
        if (consenting && streams)
        {
            context?.ReportDiagnostic(Diagnostic.Create(Descriptors.ConsentStreamed, location, name, type.Name));
        }
        else if (consenting && (!namesHolder || !scoped || scopes != 1))
        {
            context?.ReportDiagnostic(Diagnostic.Create(Descriptors.ConsentHolderUnnamed, location, name, type.Name));
        }

        if (joins != 0 && JoinFit.Refusal(streams, (effects & 2) != 0, scoped && scopes == 1, namesParent && parentLevel && scopes == 1, joins == 1) is { } unfit)
        {
            context?.ReportDiagnostic(Diagnostic.Create(Descriptors.JoinUnfit, location, name, joins == 1 ? "Found" : "Invited", unfit.Why, unfit.Fix));
        }

        if (ends && EndFit.Refusal(streams, (effects & 2) != 0, (scoped || callerScoped) && scopes == 1, joins != 0) is { } unending)
        {
            context?.ReportDiagnostic(Diagnostic.Create(Descriptors.EndUnfit, location, name, unending.Why, unending.Fix));
        }

        if (destructive && (streams ? ("is a subscription, which no approval holds as it streams", "take Destructive off")
                : (effects & ~1) == 0 ? ("only reads, so nothing it does needs taking back", "take Destructive off")
                : idempotency is not (1 or 2) ? ($"declares Idempotency.{IdempotencyText(idempotency)}, and a call whose answer was lost is approved again and runs again",
                    "declare Idempotency.Idempotent or Idempotency.Conflicts, so running it again does it once")
                : SecretIn(type, Walked(), "") is { } carried ? ($"its input's {carried} is a [Secret], which the approval a person reads would show",
                    "take the secret out of its input (a reference to it, read by the handler); a person approves what they can read")
                : ((string, string)?)null) is { } unapproved)
        {
            context?.ReportDiagnostic(Diagnostic.Create(Descriptors.DestructiveUnfit, location, name, unapproved.Item1, unapproved.Item2));
        }
        if (compilation is not null)
        {
            Reserved(type, name, access, module, location, context);
        }
        return new OperationModel(type, contract.TypeArguments[0], name, access, summary, effects, idempotency, platform, @internal, streams, metadata,
            errors, callerScoped, unscoped, parentLevel, location) { Joins = joins, EveryHolder = everyHolder, Consenting = consenting, Destructive = destructive, EndsPartition = ends, Module = module };
    }

    /// <summary>Whether <paramref name="type"/>'s <c>HolderKey</c> is always a literal <c>null</c>, <c>""</c> or <c>default</c>.</summary>
    private static bool NamesNoHolder(INamedTypeSymbol type, INamedTypeSymbol held)
    {
        if (held.GetMembers("HolderKey").FirstOrDefault() is not IPropertySymbol key
            || type.FindImplementationForInterfaceMember(key) is not IPropertySymbol { GetMethod: { } getter })
        {
            return false;
        }
        var bodies = getter.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).SelectMany<SyntaxNode, SyntaxNode?>(node => node switch
        {
            Microsoft.CodeAnalysis.CSharp.Syntax.ArrowExpressionClauseSyntax arrow => [arrow.Expression],
            Microsoft.CodeAnalysis.CSharp.Syntax.AccessorDeclarationSyntax accessor => accessor.ExpressionBody is { } body ? [body.Expression]
                : accessor.Body is { Statements.Count: 1 } block && block.Statements[0] is Microsoft.CodeAnalysis.CSharp.Syntax.ReturnStatementSyntax { Expression: var returned } ? [returned]
                : [null],
            _ => [null],
        }).ToList();
        return bodies.Count > 0 && bodies.All(Empty);

        static bool Empty(SyntaxNode? expression) => expression switch
        {
            Microsoft.CodeAnalysis.CSharp.Syntax.LiteralExpressionSyntax literal => literal.Kind() is SyntaxKind.NullLiteralExpression or SyntaxKind.DefaultLiteralExpression
                || (literal.Kind() == SyntaxKind.StringLiteralExpression && literal.Token.ValueText.Length == 0),
            _ => false,
        };
    }

    /// <summary>
    /// LEVEE123: a job's discard (<c>IDiscardedAs&lt;TDiscard&gt;</c>) is declared on a write, and is an internal write of the
    /// same scope kind that may run again and declares no discard of its own.
    /// </summary>
    /// <param name="kind">The job's scope kind, which its discard's must be; null for a process's input, which runs where it was started, so any.</param>
    private static void Discarded(INamedTypeSymbol type, string name, int effects, string? kind, Location location, SourceProductionContext? context)
    {
        foreach (var declared in type.AllInterfaces.Where(i => Known.Is(i, "IDiscardedAs", 1)))
        {
            if (declared.TypeArguments[0] is not INamedTypeSymbol discard)
            {
                continue;
            }
            var at = type.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).OfType<Microsoft.CodeAnalysis.CSharp.Syntax.TypeDeclarationSyntax>()
                .SelectMany(d => d.BaseList?.Types ?? default).FirstOrDefault(b => b.Type.ToString().Contains("IDiscardedAs", StringComparison.Ordinal))?.GetLocation() ?? location;
            if ((effects & 2) == 0)
            {
                context?.ReportDiagnostic(Diagnostic.Create(Descriptors.DiscardOnRead, at, name, discard.Name));
            }
            var attribute = discard.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == Known.OperationAttribute);
            var named = attribute?.NamedArguments.Where(a => a.Value.Kind != TypedConstantKind.Array).ToDictionary(a => a.Key, a => a.Value.Value);
            var own = named is null ? null : DiscardFit.ScopeKind(named.TryGetValue("Platform", out var p) && p is true, named.TryGetValue("CallerScoped", out var c) && c is true,
                named.TryGetValue("Unscoped", out var u) && u is true);
            kind ??= own ?? "IScopedOperation";
            var why = DiscardFit.Unfit(name, kind, named is null ? null
                : (named.TryGetValue("Internal", out var it) && it is true,
                    named.TryGetValue("Effects", out var e) && e is int ei ? ei : 1,
                    named.TryGetValue("Idempotency", out var i) && i is 3,
                    own!),
                discard.AllInterfaces.Any(d => Known.Is(d, "IDiscardedAs", 1)));
            if (why is not null)
            {
                context?.ReportDiagnostic(Diagnostic.Create(Descriptors.DiscardUnfit, at, name, discard.Name, why,
                    kind switch { "Platform" => ", Platform = true", "CallerScoped" => ", CallerScoped = true", "Unscoped" => ", Unscoped = true", _ => "" },
                    kind == "IScopedOperation" ? " implementing IScopedOperation" : ""));
            }
        }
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

    /// <summary>A port's name as its setting's key says it: IShippingRates is chosen by Providers:ShippingRates.</summary>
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
        bool ParentLevel, Location Location)
    {
        public int Joins { get; init; }

        /// <summary>It declares <c>Holders = Holders.Any</c>.</summary>
        public bool EveryHolder { get; init; }

        public bool Consenting { get; init; }

        /// <summary>It declares <c>Destructive = true</c>.</summary>
        public bool Destructive { get; init; }

        /// <summary>It declares <c>EndsPartition = true</c>.</summary>
        public bool EndsPartition { get; init; }

        /// <summary>The module of Levee's own contributing it (<c>[LeveeModuleOperation]</c>), or null for the app's own.</summary>
        public string? Module { get; init; }

        /// <summary>Its MCP tool's name: each dot an underscore.</summary>
        public string Tool => Name.Replace('.', '_');

        /// <summary>Where it's declared, as a refusal names it.</summary>
        public string Origin => $"{Type.ToDisplayString()} in {Type.ContainingAssembly?.Name}" + (Module is null ? "" : $" (Levee's module {Module})");
    }

    /// <summary>
    /// LEVEE261: an operation or word beginning <c>levee.</c> (an operation's <c>levee_</c>, its MCP tool's) is a module of Levee's
    /// own's, and a module's is named so, its tool name in MCP's 64 characters.
    /// </summary>
    private static void Reserved(INamedTypeSymbol type, string name, string access, string? module, Location location, SourceProductionContext? context)
    {
        static bool Levees(string text, bool tool) => text.StartsWith("levee.", StringComparison.Ordinal) || text == "levee" || (tool && text.StartsWith("levee_", StringComparison.Ordinal));
        if (module is null)
        {
            var what = Levees(name, tool: true) ? $"named {name}" : Levees(access, tool: false) ? $"declared with the access word '{access}'" : null;
            if (what is not null)
            {
                context?.ReportDiagnostic(Diagnostic.Create(Descriptors.ReservedName, location, type.ToDisplayString(), what));
            }
            return;
        }
        var unnamed = !name.StartsWith("levee.", StringComparison.Ordinal) ? $"named {name}, outside levee."
            : !access.StartsWith("levee.", StringComparison.Ordinal) ? $"declared with the access word '{access}', outside levee."
            : name.Length > 64 ? $"its MCP tool {name.Replace('.', '_')} longer than 64 characters"
            : null;
        if (unnamed is not null)
        {
            context?.ReportDiagnostic(Diagnostic.Create(Descriptors.ModuleOperationUnnamed, location, type.ToDisplayString(), module, unnamed));
        }
    }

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

    private sealed record HandlerModel(INamedTypeSymbol Handler, INamedTypeSymbol Operation, ITypeSymbol Result, bool Streams)
    {
        /// <summary>It's an <c>IResumableSubscriptionHandler</c>, registered as one.</summary>
        public bool Resumes { get; init; }
    }

    private sealed record AdapterModel(INamedTypeSymbol Adapter, INamedTypeSymbol Port, string? Name, int Lifetime);
}
